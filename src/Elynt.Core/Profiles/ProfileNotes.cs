namespace Elynt.Core.Profiles;

public enum ProfileNoteKind
{
    Applied,
    Reverted,
    /// <summary>Another game's profile was already in charge.</summary>
    Skipped,
    /// <summary>Some change couldn't be made or undone.</summary>
    Problem,
    /// <summary>
    /// A game's verdict arrived or changed, as its play session was kept. Not about a profile, but it reaches the tray the
    /// same way, behind its own switch; clicking it opens the game on Results.
    /// </summary>
    Verdict,
    /// <summary>
    /// An urgent finding of a check that runs during a game (a missing power cable, heavy heat throttling), after the
    /// game closed. It reaches the tray behind its own switch; clicking it opens the finding on PC checks.
    /// </summary>
    Finding,
    /// <summary>
    /// A measured game closed and the checks that run during a game judged it. Nothing is shown: the window runs its PC
    /// checks again, so a window left open or in the tray lists what they found.
    /// </summary>
    PlayChecked,
}

/// <summary>A quiet tray note about a per-game profile or a game's result, for one user.</summary>
public sealed record ProfileNote(string User, ProfileNoteKind Kind, string Title, string Message)
{
    /// <summary>The game a result note is about, which clicking it opens on Results; null for a profile note.</summary>
    public string? GameId { get; init; }

    /// <summary>The PC checks row a finding's note is about, which clicking it opens; null for every other note.</summary>
    public string? CheckKey { get; init; }

    /// <summary>
    /// A tweak a problem note offers instead of what failed (setting the game's priority from its next launch), which
    /// clicking it opens on the Gaming page; null when it offers none.
    /// </summary>
    public string? TweakId { get; init; }
}

/// <summary>
/// Notes waiting for each user's app window. The service posts them as profiles run and as play sessions are kept; the
/// app takes them for its tray, where the user can turn them off. Only the newest few are kept, so an app that never
/// asks can't fill memory.
/// </summary>
public sealed class ProfileNotes
{
    private const int MaxPerUser = 20;
    private readonly Dictionary<string, Queue<ProfileNote>> _byUser = [];
    private readonly Lock _gate = new();

    public void Post(ProfileNote note)
    {
        lock (_gate)
        {
            if (!_byUser.TryGetValue(note.User, out var queue))
                _byUser[note.User] = queue = new();
            queue.Enqueue(note);
            while (queue.Count > MaxPerUser)
                queue.Dequeue();
        }
    }

    /// <summary>The user's waiting notes, oldest first. Each note is returned once.</summary>
    public IReadOnlyList<ProfileNote> Take(string user)
    {
        lock (_gate)
        {
            if (!_byUser.Remove(user, out var queue))
                return [];
            return [.. queue];
        }
    }
}
