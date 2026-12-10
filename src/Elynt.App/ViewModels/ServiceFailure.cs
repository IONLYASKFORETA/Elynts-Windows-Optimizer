using Elynt.Core.Ipc;

namespace Elynt.App.ViewModels;

/// <summary>
/// What a page says when a command to the service fails instead of answering: what didn't happen, and whether anything
/// was changed. The error's own text is written for programmers, so it goes to the log and never to the page.
/// </summary>
public static class ServiceFailure
{
    /// <summary>
    /// The words for a failed command. A lost connection's own words already say whether anything was changed and what
    /// to do next. Otherwise the service took the command and ran into a problem in it.
    /// </summary>
    /// <param name="couldnt">What didn't happen, with no full stop: "Couldn't end the spot test".</param>
    /// <param name="changed">
    /// Whole sentences saying whether anything was changed, as far as the window can tell, and what to do next:
    /// "Measuring wasn't changed. Try again, and restart the PC if it keeps failing."
    /// </param>
    public static string Words(Exception ex, string couldnt, string changed) => ex is ServiceConnectionLostException
        ? ex.Message
        : $"{couldnt}: the service ran into a problem. {changed}";
}
