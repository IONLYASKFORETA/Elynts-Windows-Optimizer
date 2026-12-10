namespace Elynt.App.Tests;

/// <summary>
/// The window's hotkey and sounds for the spot test, scripted: a test presses the hotkey while it is listened for, or
/// finds it taken by another program, and hears each sound the panel plays.
/// </summary>
public sealed class FakeSpotTestHotkey : ISpotTestHotkey
{
    private readonly Lock _gate = new();
    private readonly List<SpotSound> _sounds = [];
    private readonly List<(SpotSound Sound, int Count, TaskCompletionSource Heard)> _waiting = [];
    private Action? _pressed;

    public string Keys => "Ctrl+Shift+F9";

    /// <summary>Another program has the keys, so listening fails.</summary>
    public bool Taken { get; set; }

    /// <summary>A spot test is listening for the hotkey now.</summary>
    public bool Listening => _pressed is not null;

    /// <summary>Every sound played, in order.</summary>
    public IReadOnlyList<SpotSound> Sounds
    {
        get
        {
            lock (_gate)
                return [.. _sounds];
        }
    }

    public bool Listen(Action pressed)
    {
        if (Taken)
            return false;
        _pressed = pressed;
        return true;
    }

    public void StopListening() => _pressed = null;

    public void Play(SpotSound sound)
    {
        List<TaskCompletionSource> heard;
        lock (_gate)
        {
            _sounds.Add(sound);
            var played = _sounds.Count(s => s == sound);
            heard = [.. _waiting.Where(w => w.Sound == sound && w.Count <= played).Select(w => w.Heard)];
            _waiting.RemoveAll(w => heard.Contains(w.Heard));
        }
        foreach (var done in heard)
            done.TrySetResult();
    }

    /// <summary>Presses the hotkey in the game. Nothing happens while nothing listens, as with the real keys.</summary>
    public void Press() => _pressed?.Invoke();

    /// <summary>Completes once <paramref name="sound"/> has played <paramref name="count"/> times in all.</summary>
    public Task Heard(SpotSound sound, int count = 1)
    {
        var heard = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_sounds.Count(s => s == sound) >= count)
                return Task.CompletedTask;
            _waiting.Add((sound, count, heard));
        }
        return heard.Task;
    }
}
