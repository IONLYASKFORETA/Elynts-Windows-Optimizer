namespace Elynt.Core.Games;

/// <summary>
/// A game's id is its .exe, or its folder when its launcher gives no .exe. Ids are compared the way Windows compares
/// paths, as the launchers' paths are: case aside, with / and \ alike and no trailing \.
/// </summary>
public static class GameIds
{
    /// <summary>Whether two ids name the same game. Two missing ids are the same; one missing id matches none.</summary>
    public static bool Same(string? a, string? b) => a is null || b is null ? a == b : WinPath.Same(a, b);

    /// <summary>Compares ids as <see cref="Same"/> does, for grouping and looking up by game.</summary>
    public static IEqualityComparer<string> Comparer { get; } = new IdComparer();

    private sealed class IdComparer : IEqualityComparer<string>
    {
        public bool Equals(string? x, string? y) => Same(x, y);

        public int GetHashCode(string id) => StringComparer.OrdinalIgnoreCase.GetHashCode(id.Replace('/', '\\').TrimEnd('\\'));
    }
}
