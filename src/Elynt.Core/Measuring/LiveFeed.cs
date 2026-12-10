using System.Threading.Channels;

namespace Elynt.Core.Measuring;

/// <summary>
/// A running game's numbers as the live readout shows them, sent as each second of play completes. Each part comes
/// from its own source through <see cref="LiveGame.Update"/>, and stays empty until that source has something: the
/// frame capture's FPS and frame time, the connection check, and the big transfers.
/// </summary>
/// <param name="GameId">The game, as Results knows it: its .exe, or its folder.</param>
/// <param name="Game">Its name.</param>
public sealed record LiveReadout(string GameId, string Game)
{
    /// <summary>FPS and frame time over the last second of play, or null before the first second has passed.</summary>
    public LiveFrames? Frames { get; init; }

    /// <summary>The connection check so far, or null until the game's server is found.</summary>
    public Connection.ConnectionCheck? Connection { get; init; }

    /// <summary>
    /// The other programs moving a lot over the connection now (big transfers), the busiest first; empty while none is.
    /// </summary>
    public IReadOnlyList<Connection.ProgramRate> Transfers { get; init; } = [];
}

/// <summary>
/// FPS and frame time over about the last second of play. Unlike a play session's numbers, nothing is left out: the
/// first two minutes and loading screens show as they happen.
/// </summary>
/// <param name="Fps">Frames over the second.</param>
/// <param name="FrameTimeMs">The average frame time over the second.</param>
/// <param name="SlowestMs">The slowest frame of the second, so a hitch shows though the average hides it.</param>
public sealed record LiveFrames(double Fps, double FrameTimeMs, double SlowestMs);

/// <summary>
/// The game being measured right now and its live readout. One game at a time, PC-wide, as the session recorder
/// measures. The service shares one feed between the recorder, which begins each game and passes it the frames, and
/// every account's Engine, which reads it for Results' "Playing now" and streams the readout to the window.
/// </summary>
public sealed class LiveFeed
{
    private readonly Lock _gate = new();
    private LiveGame? _game;

    /// <summary>Starts the live readout of a game an account has just started. Disposing what it returns ends it.</summary>
    public LiveGame Begin(string user, MeasuredGame game)
    {
        LiveGame? before;
        LiveGame begun;
        lock (_gate)
        {
            before = _game;
            _game = begun = new LiveGame(this, user, game);
        }
        before?.Dispose();
        return begun;
    }

    /// <summary>The game this account is playing now, while it is measured; null when there is none.</summary>
    public MeasuredGame? Playing(string user)
    {
        lock (_gate)
            return _game is { } game && game.User == user ? game.Game : null;
    }

    /// <summary>
    /// The game measured now on this PC, whoever plays it; null when there is none. What must never run during a measured
    /// play session (the driver latency test) asks this.
    /// </summary>
    public MeasuredGame? Playing()
    {
        lock (_gate)
            return _game?.Game;
    }

    /// <summary>Follows the live readout of a game this account is playing, from its newest readout on; null when it isn't.</summary>
    internal LiveWatch? Watch(string user, string gameId)
    {
        lock (_gate)
        {
            return _game is { } game && game.User == user && string.Equals(game.Game.GameId, gameId, StringComparison.OrdinalIgnoreCase)
                ? game.Watch()
                : null;
        }
    }

    /// <summary>
    /// Passes each frame of a game this account is playing to <paramref name="frame"/>, on the capture's thread, until
    /// what it returns is disposed; <paramref name="ended"/> is told if the game closes first. Null when it isn't
    /// playing. A spot test run reads the frames this way, so the game is never captured twice.
    /// </summary>
    internal IDisposable? Tap(string user, string gameId, Action<FrameRow> frame, Action ended)
    {
        lock (_gate)
        {
            return _game is { } game && game.User == user && string.Equals(game.Game.GameId, gameId, StringComparison.OrdinalIgnoreCase)
                ? game.Tap(frame, ended)
                : null;
        }
    }

    internal void Ended(LiveGame game)
    {
        lock (_gate)
        {
            if (_game == game)
                _game = null;
        }
    }
}

/// <summary>
/// One game's live readout while it runs. The session recorder passes it every frame; disposing it ends the readout,
/// as the game has closed, and every window following it is told.
/// </summary>
public sealed class LiveGame : IDisposable
{
    /// <summary>
    /// The readouts kept for a window that reads them slower than they come. Only the newest matter, so older ones go
    /// first; a window that has gone away never holds up the game's capture.
    /// </summary>
    private const int Backlog = 4;

    private static readonly double SecondMs = TimeSpan.FromSeconds(1).TotalMilliseconds;

    private readonly LiveFeed _feed;
    private readonly Lock _gate = new();
    private readonly List<Channel<LiveReadout>> _watchers = [];
    // Replaced whole when one is added or removed, so the capture's thread reads them without waiting.
    private FrameTap[] _taps = [];
    private LiveReadout _readout;
    private bool _anything;
    private bool _ended;

    // The second being measured, on the capture's thread.
    private int _frames;
    private double _ms;
    private double _slowestMs;

    internal LiveGame(LiveFeed feed, string user, MeasuredGame game)
    {
        _feed = feed;
        User = user;
        Game = game;
        _readout = new LiveReadout(game.GameId, game.Name);
    }

    internal string User { get; }

    internal MeasuredGame Game { get; }

    /// <summary>One frame from the capture, in order, on the capture's thread. Each second of play makes a readout.</summary>
    public void Add(FrameRow frame)
    {
        foreach (var tap in Volatile.Read(ref _taps))
            tap.Frame(frame);
        _frames++;
        _ms += frame.FrameTimeMs;
        _slowestMs = Math.Max(_slowestMs, frame.FrameTimeMs);
        if (_ms < SecondMs)
            return;
        var second = new LiveFrames(_frames * SecondMs / _ms, _ms / _frames, _slowestMs);
        (_frames, _ms, _slowestMs) = (0, 0, 0);
        Update(readout => readout with { Frames = second });
    }

    /// <summary>
    /// Changes the readout and sends it to every window following it. Each live source changes only its own part, and
    /// may call this from its own thread.
    /// </summary>
    public void Update(Func<LiveReadout, LiveReadout> change)
    {
        lock (_gate)
        {
            if (_ended)
                return;
            _readout = change(_readout);
            _anything = true;
            foreach (var watcher in _watchers)
                watcher.Writer.TryWrite(_readout);
        }
    }

    /// <summary>A window following the readout: it gets the newest readout at once, then each one as it comes.</summary>
    internal LiveWatch Watch()
    {
        var channel = Channel.CreateBounded<LiveReadout>(
            new BoundedChannelOptions(Backlog) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        lock (_gate)
        {
            if (_ended)
                channel.Writer.TryComplete();
            else
            {
                if (_anything)
                    channel.Writer.TryWrite(_readout);
                _watchers.Add(channel);
            }
        }
        return new LiveWatch(Game.Name, channel.Reader, () =>
        {
            lock (_gate)
                _watchers.Remove(channel);
        });
    }

    /// <summary>Passes each frame on to <paramref name="frame"/> until disposed; <paramref name="ended"/> is told if the game closes first.</summary>
    internal IDisposable Tap(Action<FrameRow> frame, Action ended)
    {
        var tap = new FrameTap(frame, ended);
        lock (_gate)
        {
            if (_ended)
            {
                ended();
                return tap;
            }
            Volatile.Write(ref _taps, [.. _taps, tap]);
        }
        tap.Untap = () =>
        {
            lock (_gate)
                Volatile.Write(ref _taps, [.. _taps.Where(t => t != tap)]);
        };
        return tap;
    }

    /// <summary>Ends the readout: the game has closed (or the service is stopping), and each window following it is told.</summary>
    public void Dispose()
    {
        FrameTap[] taps;
        lock (_gate)
        {
            if (_ended)
                return;
            _ended = true;
            foreach (var watcher in _watchers)
                watcher.Writer.TryComplete();
            _watchers.Clear();
            taps = _taps;
            Volatile.Write(ref _taps, []);
        }
        foreach (var tap in taps)
            tap.Ended();
        _feed.Ended(this);
    }

    /// <summary>Something reading the game's frames as they come; disposing it stops them.</summary>
    private sealed class FrameTap(Action<FrameRow> frame, Action ended) : IDisposable
    {
        public Action<FrameRow> Frame { get; } = frame;

        public Action Ended { get; } = ended;

        public Action? Untap { get; set; }

        public void Dispose() => Untap?.Invoke();
    }
}

/// <summary>A window following a game's live readout. The readouts end when the game closes; disposing this stops following.</summary>
internal sealed class LiveWatch(string game, ChannelReader<LiveReadout> readouts, Action stop) : IDisposable
{
    /// <summary>The game's name.</summary>
    public string Game { get; } = game;

    public ChannelReader<LiveReadout> Readouts { get; } = readouts;

    public void Dispose() => stop();
}
