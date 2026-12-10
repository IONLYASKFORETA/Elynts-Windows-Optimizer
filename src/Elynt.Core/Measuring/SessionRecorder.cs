using Elynt.Core.Checks;
using Elynt.Core.Connection;
using Elynt.Core.Profiles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Elynt.Core.Measuring;

/// <summary>The Engine commands the session recorder drives, one Engine per account. Not on the pipe.</summary>
public interface IRecordingEngine
{
    /// <summary>The game an .exe starts, when the account measures it; null for any other program or when measuring is off for it.</summary>
    MeasuredGame? MeasuredGameFor(string exePath);

    /// <summary>
    /// Keeps a finished play session, and its frame times while it is among its game's last 10 sessions. With
    /// <paramref name="play"/>, what the service read while the game ran, the checks that run during a game judge it
    /// first: a finding marks the session, so before-and-after leaves it out, and an urgent one gets a tray note.
    /// </summary>
    void SavePlaySession(PlaySession session, IReadOnlyList<float> frameTimesMs, Checks.PlayReadings? play = null);
}

/// <summary>
/// Records a play session for every detected game the account measures, from its .exe starting to it closing, with
/// no setup: it follows the same process events as per-game profiles, but runs for games with no profile too. The
/// capture (PresentMon) reads Windows' own graphics events and never touches the game. It has one session name, so one
/// game is measured at a time, PC-wide: a game that starts while another is measured isn't recorded. A capture that
/// can't start or stops early is kept as "couldn't measure this session" with the reason, and nothing works around it.
/// Beside the capture runs the session's connection check, which reads Windows' kernel network events and only pings,
/// and the sampler for the checks that run during a game and the session's temperatures and clocks, which only reads.
/// </summary>
public sealed class SessionRecorder : IDisposable
{
    /// <summary>How long a closed game's capture gets to pass on its last frames before it is stopped.</summary>
    public static readonly TimeSpan FinishWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// How long an account's Engine is reused for: telling which game an .exe starts reads every launcher's records,
    /// and processes start all the time.
    /// </summary>
    public static readonly TimeSpan EngineReuse = TimeSpan.FromMinutes(10);

    private readonly IProcessEvents _events;
    private readonly IFrameCapture _capture;
    private readonly Func<string, IRecordingEngine> _engineFor;
    private readonly TimeProvider _clock;
    private readonly ILogger _log;
    private readonly CommandLane _lane;
    private readonly LiveFeed? _live;
    private readonly NetworkAdapters? _network;
    private readonly PlayAdapters? _play;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (IRecordingEngine Engine, DateTimeOffset Made)> _engines = [];
    private Recording? _active;

    /// <param name="lane">The lane pipe commands take turns in, so saving a session never interleaves with clearing one.</param>
    /// <param name="live">Where the game being measured shows live, for Results' "Playing now" and the live readout.</param>
    /// <param name="network">What the connection check reads and pings. Without it, sessions have no connection check.</param>
    /// <param name="play">
    /// What is sampled while a game runs, for the checks that run during a game and each minute's temperatures and
    /// clocks. Without it, nothing is sampled.
    /// </param>
    public SessionRecorder(
        IProcessEvents events, IFrameCapture capture, Func<string, IRecordingEngine> engineFor, TimeProvider? clock = null,
        ILogger? logger = null, CommandLane? lane = null, LiveFeed? live = null, NetworkAdapters? network = null,
        PlayAdapters? play = null)
    {
        _events = events;
        _capture = capture;
        _engineFor = engineFor;
        _clock = clock ?? TimeProvider.System;
        _log = logger ?? NullLogger.Instance;
        _lane = lane ?? new CommandLane();
        _live = live;
        _network = network;
        _play = play;
        _events.Started += OnStarted;
        _events.Exited += OnExited;
    }

    private void OnStarted(object? sender, ProcessStarted process)
    {
        lock (_gate)
        {
            if (_active is not null)
                return;
            try
            {
                var engine = EngineFor(process.User);
                if (engine.MeasuredGameFor(process.ExePath) is not { } game)
                    return;

                var recording = new Recording(process, engine, game, _clock.GetUtcNow());
                _active = recording;
                // Before the capture, so the first frame knows how long into the game it came.
                recording.Sampler = _play is null ? null : PlaySampler.Start(_play, process.ProcessId, _clock, _log);
                // Before the capture starts, so its first frames already reach the live readout.
                recording.Live = _live?.Begin(process.User, game);
                try
                {
                    recording.Capture = _capture.Start(process.ProcessId, game.TrackPcLatency, recording.Add);
                }
                catch (Exception ex)
                {
                    _log.LogWarning(ex, "Couldn't start measuring {Game}", process.ExePath);
                    recording.CantStart = $"The frame capture couldn't start: {ex.Message}";
                    // With no frames there is nothing live to show, so the game isn't "Playing now".
                    recording.Live?.Dispose();
                    recording.Live = null;
                }
                recording.Connection = CheckConnection(recording);
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Couldn't tell whether to measure {Game}", process.ExePath);
            }
        }
    }

    /// <summary>Starts the session's connection check, whether or not the frame capture started; null when it can't.</summary>
    private ConnectionWatch? CheckConnection(Recording recording)
    {
        if (_network is null)
            return null;
        try
        {
            return ConnectionWatch.Start(recording.Process.ProcessId, recording.Process.ExePath, _network, _clock, _log,
                check => recording.Live?.Update(readout => readout with { Connection = check }),
                transfers => recording.Live?.Update(readout => readout with { Transfers = transfers }));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Couldn't start the connection check of {Game}", recording.Process.ExePath);
            return null;
        }
    }

    private void OnExited(object? sender, int processId)
    {
        Recording recording;
        lock (_gate)
        {
            if (_active is not { } active || active.Process.ProcessId != processId)
                return;
            recording = active;
            _active = null;
        }
        try
        {
            Finish(recording);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Saving the play session of {Game} failed", recording.Process.ExePath);
        }
        finally
        {
            // Once the session is kept, so a window that reloads Results when the readout ends finds it there.
            recording.Live?.Dispose();
        }
    }

    private void Finish(Recording recording)
    {
        var endedAt = _clock.GetUtcNow();
        var connection = recording.Connection?.Stop();
        // What used the connection is judged with the rest of what was read while the game ran.
        var play = recording.Sampler?.Stop(recording.Game.Name, recording.StartedAt, endedAt) is { } sampled
            ? sampled with { GameExePath = recording.Process.ExePath, Transfers = connection?.Transfers }
            : null;
        var failure = recording.CantStart;
        if (recording.Capture is { } capture)
        {
            using (capture)
            {
                // The capture ends by itself once the game has closed; one that doesn't is stopped, its frames kept.
                if (capture.Ended.Wait(FinishWait))
                    failure = capture.Ended.Result;
            }
        }

        if (failure is null && recording.Cutter.Frames == 0)
        {
            // A launcher or crash reporter that shares the game's .exe and closed before play could begin.
            if (endedAt - recording.StartedAt < SessionCutter.WarmUp)
                return;
            failure = $"The capture saw no frames from {recording.Game.Name}, so something may have blocked it.";
        }

        var (blocks, totals, frameTimes) = recording.Cutter.Finish();
        if (play is not null)
        {
            // The cutter counts frame time from the first frame, the sampler from the game's start.
            var spans = recording.Cutter.Spans;
            var first = recording.FirstFrameAt ?? TimeSpan.Zero;
            blocks = [.. blocks.Select((block, i) => block with { Sensors = play.TemperaturesAndClocks(first + spans[i].From, first + spans[i].To) })];
        }
        var session = new PlaySession(
            Guid.NewGuid(), recording.Game.GameId, recording.Game.Name, recording.Process.ExePath, recording.StartedAt, endedAt)
        {
            Failure = failure,
            Blocks = failure is null ? blocks : [],
            Totals = failure is null ? totals : null,
            Connection = connection?.Check,
            Transfers = connection?.Transfers,
        };
        _lane.Run(() =>
        {
            recording.Engine.SavePlaySession(session, failure is null ? frameTimes : [], play);
            return true;
        });
    }

    private IRecordingEngine EngineFor(string user)
    {
        var now = _clock.GetUtcNow();
        if (_engines.TryGetValue(user, out var made) && now - made.Made < EngineReuse)
            return made.Engine;
        var engine = _engineFor(user);
        _engines[user] = (engine, now);
        return engine;
    }

    public void Dispose()
    {
        _events.Started -= OnStarted;
        _events.Exited -= OnExited;
        lock (_gate)
        {
            // The service is stopping mid-game: the session ends unrecorded.
            _active?.Capture?.Dispose();
            _active?.Connection?.Dispose();
            _active?.Sampler?.Dispose();
            _active?.Live?.Dispose();
            _active = null;
        }
    }

    private sealed class Recording(ProcessStarted process, IRecordingEngine engine, MeasuredGame game, DateTimeOffset startedAt)
    {
        public ProcessStarted Process { get; } = process;
        public IRecordingEngine Engine { get; } = engine;
        public MeasuredGame Game { get; } = game;
        public DateTimeOffset StartedAt { get; } = startedAt;
        public SessionCutter Cutter { get; } = new();
        public IFrameRecording? Capture { get; set; }
        public string? CantStart { get; set; }
        public LiveGame? Live { get; set; }

        public ConnectionWatch? Connection { get; set; }

        public PlaySampler? Sampler { get; set; }

        /// <summary>How long into the game the first frame came, by the sampler's count; null before it has.</summary>
        public TimeSpan? FirstFrameAt { get; private set; }

        /// <summary>One frame from the capture, for the session and the live readout.</summary>
        public void Add(FrameRow frame)
        {
            FirstFrameAt ??= Sampler?.Elapsed ?? TimeSpan.Zero;
            Cutter.Add(frame);
            Live?.Add(frame);
        }
    }
}
