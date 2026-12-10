namespace Elynt.App;

/// <summary>
/// What a spot test needs of the window beyond the service: the hotkey that starts each run from inside the game, and a
/// sound as a run starts and ends, since nothing is drawn over the game. The window registers the hotkey with Windows
/// (RegisterHotKey), never with a keyboard hook, and only while a spot test is running.
/// </summary>
public interface ISpotTestHotkey
{
    /// <summary>The keys, as the panel names them: "Ctrl+Shift+F9".</summary>
    string Keys { get; }

    /// <summary>
    /// Starts listening for the hotkey: <paramref name="pressed"/> is called on the window's thread at each press. False
    /// when Windows won't give the keys to the app, most likely because another program has them.
    /// </summary>
    bool Listen(Action pressed);

    /// <summary>Stops listening, so the keys go back to the game and other programs.</summary>
    void StopListening();

    /// <summary>Plays a sound, without waiting for it to finish.</summary>
    void Play(SpotSound sound);
}

/// <summary>The spot test's sounds, which tell the player in the game what the window can't show them there.</summary>
public enum SpotSound
{
    /// <summary>A run's minute has started: stay in the spot.</summary>
    RunStarted,

    /// <summary>The minute is over.</summary>
    RunEnded,

    /// <summary>The press started no run, or the run wasn't counted: the window says why.</summary>
    NotCounted,
}

/// <summary>No hotkey and no sound, for a page built without a window: nothing can press it.</summary>
public sealed class NoSpotTestHotkey : ISpotTestHotkey
{
    public static NoSpotTestHotkey Instance { get; } = new();

    public string Keys => "the hotkey";

    public bool Listen(Action pressed) => true;

    public void StopListening()
    {
    }

    public void Play(SpotSound sound)
    {
    }
}
