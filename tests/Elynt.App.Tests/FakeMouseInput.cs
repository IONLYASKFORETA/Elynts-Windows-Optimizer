namespace Elynt.App.Tests;

/// <summary>Every mouse's reports, scripted: what the window reads while a test listens, or a refusal to listen.</summary>
public sealed class FakeMouseInput : IMouseInput
{
    /// <summary>The performance counter's ticks a second, as Windows' usually is.</summary>
    public const long TicksPerSecond = 10_000_000;

    private readonly List<MouseReport> _reports = [];
    private readonly Dictionary<nint, string> _names = [];

    /// <summary>Listening fails, for this reason.</summary>
    public string? Refuses { get; set; }

    /// <summary>A test is listening now.</summary>
    public bool Listening { get; private set; }

    /// <summary>A mouse, named <paramref name="name"/>, moved for <paramref name="count"/> reports at <paramref name="hz"/>.</summary>
    public FakeMouseInput Moves(nint device, string name, double hz, int count)
    {
        _names[device] = name;
        _reports.AddRange(Enumerable.Range(0, count).Select(i => new MouseReport(device, (long)(i * TicksPerSecond / hz))));
        return this;
    }

    public IMouseListening Listen()
    {
        if (Refuses is { } reason)
            throw new InvalidOperationException(reason);
        Listening = true;
        return new Listener(this);
    }

    private sealed class Listener(FakeMouseInput mice) : IMouseListening
    {
        public MouseRecording Stop()
        {
            mice.Listening = false;
            return new MouseRecording([.. mice._reports.OrderBy(r => r.Ticks)], mice._names, TicksPerSecond);
        }

        public void Dispose() => mice.Listening = false;
    }
}
