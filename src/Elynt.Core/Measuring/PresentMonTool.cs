using System.Security.Cryptography;

namespace Elynt.Core.Measuring;

/// <summary>
/// The copy of PresentMon the service runs. The app installs per user, so the service never runs the file it was
/// installed with: it copies it to a folder only SYSTEM and administrators can write, and checks the copy against the
/// pinned SHA-256 before every start.
/// </summary>
/// <param name="bundledFolder">Where the app's files put PresentMon (the service's own tools\presentmon).</param>
/// <param name="protectedFolder">The folder users can't write, where the checked copy lives.</param>
public sealed class PresentMonTool(string bundledFolder, string protectedFolder)
{
    private const string Licence = "LICENSE.txt";

    /// <summary>
    /// The path of a copy that matches the pinned release, copying it afresh when it is missing or doesn't match.
    /// Throws <see cref="InvalidOperationException"/>, saying why in plain words, when no matching copy can be made.
    /// </summary>
    public string Prepare()
    {
        var copy = Path.Combine(protectedFolder, PresentMonRelease.FileName);
        if (File.Exists(copy) && Matches(copy))
            return copy;

        var bundled = Path.Combine(bundledFolder, PresentMonRelease.FileName);
        if (!File.Exists(bundled))
            throw new InvalidOperationException("PresentMon is missing from the app's files. Reinstalling the app puts it back.");
        if (!Matches(bundled))
            throw new InvalidOperationException(
                "the PresentMon that came with the app doesn't match the release it was built with, so it wasn't run. Reinstalling the app replaces it.");

        Directory.CreateDirectory(protectedFolder);
        File.Copy(bundled, copy, overwrite: true);
        if (File.Exists(Path.Combine(bundledFolder, Licence)))
            File.Copy(Path.Combine(bundledFolder, Licence), Path.Combine(protectedFolder, Licence), overwrite: true);
        if (!Matches(copy))
            throw new InvalidOperationException("PresentMon's copy doesn't match the release it was built with, so it wasn't run.");
        return copy;
    }

    private static bool Matches(string path)
    {
        using var file = File.OpenRead(path);
        return string.Equals(Convert.ToHexString(SHA256.HashData(file)), PresentMonRelease.Sha256, StringComparison.OrdinalIgnoreCase);
    }
}
