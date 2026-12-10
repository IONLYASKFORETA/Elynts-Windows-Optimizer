using Elynt.Core.Checks;
using Elynt.Core.Sensors;
using Microsoft.Extensions.Logging;

namespace Elynt.Core.Measuring;

/// <summary>
/// Samples the PC every few seconds while one game runs, beside its play session: v1's sensors (temperatures, clocks,
/// loads), each graphics card's speed and slowdown reasons, which graphics chip the game runs on, the power source,
/// memory, and the other programs' processor use. It only reads, keeps what it read for the checks that run during a
/// game, and shows nothing until the game has closed. A source that fails is left out of that sample.
/// </summary>
public sealed class PlaySampler : IDisposable
{
    /// <summary>A sample is taken this often.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromSeconds(5);

    private readonly PlayAdapters _adapters;
    private readonly int _gameProcessId;
    private readonly ILogger _log;
    private readonly Lock _gate = new();
    private readonly List<PlaySample> _samples = [];
    private readonly HashSet<string> _failed = [];
    private ITimer? _timer;
    private long _ticks;
    private bool _stopped;

    private PlaySampler(PlayAdapters adapters, int gameProcessId, ILogger log)
    {
        _adapters = adapters;
        _gameProcessId = gameProcessId;
        _log = log;
    }

    /// <summary>
    /// How long the sampler has run, counted in samples, so a sample's time and a frame's line up however the timer's
    /// callbacks are delayed.
    /// </summary>
    public TimeSpan Elapsed => Every * Interlocked.Read(ref _ticks);

    /// <summary>Starts sampling now, once every <see cref="Every"/>, the game running as <paramref name="gameProcessId"/>.</summary>
    public static PlaySampler Start(PlayAdapters adapters, int gameProcessId, TimeProvider clock, ILogger log)
    {
        var sampler = new PlaySampler(adapters, gameProcessId, log);
        sampler._timer = clock.CreateTimer(_ => sampler.Tick(), null, Every, Every);
        return sampler;
    }

    /// <summary>Stops sampling and gives what was read while <paramref name="game"/> ran, with what Windows logged meanwhile.</summary>
    public PlayReadings Stop(string game, DateTimeOffset startedAt, DateTimeOffset endedAt)
    {
        Dispose();
        int? limits = null;
        string? unread = null;
        if (_adapters.CpuLimits is { } cpu)
        {
            try
            {
                limits = cpu.FirmwareLimitsBetween(startedAt, endedAt);
            }
            catch (Exception ex)
            {
                _log.LogWarning(ex, "Couldn't read Windows' log of firmware limiting the processor");
                unread = ex.Message;
            }
        }
        lock (_gate)
            return new PlayReadings(game, startedAt, endedAt, Every, [.. _samples])
            {
                FirmwareLimits = limits,
                FirmwareLimitsUnread = unread,
            };
    }

    public void Dispose()
    {
        lock (_gate)
            _stopped = true;
        _timer?.Dispose();
    }

    private void Tick()
    {
        var at = Every * Interlocked.Increment(ref _ticks);
        lock (_gate)
        {
            if (_stopped)
                return;
        }
        var sensors = new List<SensorReading>();
        foreach (var source in _adapters.Sensors)
            sensors.AddRange(Read(source.Name, source.Read).Where(r => sensors.All(known => known.Id != r.Id)));
        var gpus = _adapters.Gpus.SelectMany(gpu => Read(gpu.GetType().Name, gpu.Read)).ToList();
        var sample = new PlaySample(at, sensors, gpus)
        {
            GameGpus = _adapters.GpuUse is { } use ? ReadOne("GPU Engine counters", () => use.Read(_gameProcessId)) : null,
            Power = _adapters.Power is { } power ? ReadOne("Power state", power.Read) : null,
            Memory = _adapters.Memory is { } memory ? ReadOne("Memory counters", memory.Read) : null,
            Programs = _adapters.Programs is { } programs ? ReadOne("Programs' processor use", () => OtherPrograms(programs.Read())) : null,
        };
        lock (_gate)
        {
            if (!_stopped)
                _samples.Add(sample);
        }
    }

    /// <summary>
    /// The programs other than the game and those it started (and those they started), down to the floor a sample keeps.
    /// </summary>
    private IReadOnlyList<ProgramCpu> OtherPrograms(IReadOnlyList<ProgramCpu> running)
    {
        var game = new HashSet<int> { _gameProcessId };
        // A child can be listed before its parent, so go over the list until no more join.
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var program in running)
                grew |= program.ProcessId != program.ParentId && game.Contains(program.ParentId) && game.Add(program.ProcessId);
        }
        return [.. running.Where(program => !game.Contains(program.ProcessId) && program.Percent >= PlaySample.ProgramFloorPercent)];
    }

    /// <summary>One reader's value, or null when it fails, logged once a game.</summary>
    private T? ReadOne<T>(string source, Func<T> read) where T : class =>
        Read(source, () => (IReadOnlyList<T>)[read()]).FirstOrDefault();

    /// <summary>One source's values, or none when it fails: a failure is logged once a game, not every few seconds.</summary>
    private IReadOnlyList<T> Read<T>(string source, Func<IReadOnlyList<T>> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex)
        {
            bool first;
            lock (_gate)
                first = _failed.Add(source);
            if (first)
                _log.LogWarning(ex, "{Source} couldn't be read during the game", source);
            return [];
        }
    }
}
