using System.Windows.Threading;
using Elynt.App.ViewModels;
using Elynt.Core.Drift;
using Elynt.Core.Ipc;
using Elynt.Core.Profiles;
using Elynt.Core.Startup;
using Serilog;
using Forms = System.Windows.Forms;

namespace Elynt.App;

/// <summary>
/// The tray icon and its notes. Every minute it asks the service which startup items were added since the last look
/// and, when there are any, shows a note; clicking the note turns them off (reversibly, like Task Manager). Every few
/// seconds it collects the service's notes about per-game profiles, games' results and urgent findings from the last
/// game; clicking a result's note opens the game on Results, a finding's opens it on PC checks, and a profile problem
/// that offers a tweak instead (a game's priority from its next launch) opens that tweak on Gaming. Word that a measured
/// game closed shows nothing: the PC checks run again, so they list its in-game findings.
/// </summary>
public sealed class TrayNotes : IDisposable
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(1);

    // Profile notes are made by the service as games start and close; the app collects them from the pipe often
    // enough that a note still matches what just happened. Game detection itself is event-driven in the service.
    private static readonly TimeSpan ProfileNotesEvery = TimeSpan.FromSeconds(10);

    private readonly Forms.NotifyIcon _icon;
    private readonly DispatcherTimer _timer;
    private readonly StartupPageViewModel _startup;
    private readonly DispatcherTimer _profileTimer;
    private readonly Func<EnginePipeClient?> _client;
    private readonly Action<PageTarget> _open;
    private readonly Func<Task> _gameClosed;
    private IReadOnlyList<StartupItemView> _shown = [];
    // What clicking the note last shown opens (the Undo history's drift, a game on Results), or null for nothing.
    private Action? _clicked;

    /// <param name="open">Shows the window with a page open and its row selected.</param>
    /// <param name="gameClosed">Runs the PC checks again after a measured game closed.</param>
    public TrayNotes(StartupPageViewModel startup, Action showWindow, Func<EnginePipeClient?> client, Action<PageTarget> open, Func<Task> gameClosed)
    {
        _startup = startup;
        _client = client;
        _open = open;
        _gameClosed = gameClosed;
        _icon = new Forms.NotifyIcon
        {
            Icon = AppIcon(),
            Text = "Elynt's Windows Optimizer",
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => showWindow();
        _icon.BalloonTipClicked += async (_, _) =>
        {
            // A click acts on the note last shown.
            if (_clicked is { } clicked)
            {
                _clicked = null;
                clicked();
                return;
            }
            if (_shown.Count > 0)
                await TurnOffShownAsync();
        };
        _timer = new DispatcherTimer { Interval = CheckEvery };
        _timer.Tick += async (_, _) => await CheckAsync();
        _timer.Start();
        _profileTimer = new DispatcherTimer { Interval = ProfileNotesEvery };
        _profileTimer.Tick += async (_, _) => await CheckProfileNotesAsync();
        _profileTimer.Start();
    }

    /// <summary>
    /// Shows the service's per-game profile notes (with profile notes turned off, only problems), then a game's new or
    /// changed result, which clicking opens on Results (unless result notes are turned off).
    /// </summary>
    private async Task CheckProfileNotesAsync()
    {
        if (_client() is not { } client)
            return;
        IReadOnlyList<ProfileNote> notes;
        try
        {
            notes = await client.TakeProfileNotesAsync();
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Couldn't collect profile notes");
            return;
        }

        var results = notes.Where(n => n.Kind == ProfileNoteKind.Verdict).ToList();
        var findings = notes.Where(n => n.Kind == ProfileNoteKind.Finding).ToList();
        var closed = notes.Where(n => n.Kind == ProfileNoteKind.PlayChecked).ToList();
        if (closed.Count > 0)
            _ = _gameClosed();
        var shown = notes.Except(results).Except(findings).Except(closed)
            .Where(n => TrayNoteSettings.Current.Profiles.IsOn || n.Kind == ProfileNoteKind.Problem).ToList();
        if (shown.Count > 0)
        {
            // A profile note has nothing to click, so an earlier note's click action mustn't fire on it, unless it offers
            // a tweak instead of what failed (a game's priority from its next launch), which clicking opens on Gaming.
            _shown = [];
            _clicked = shown.LastOrDefault(n => n.TweakId is not null) is { TweakId: { } offered }
                ? () => _open(new PageTarget(Core.Tweaks.Sections.Gaming, offered))
                : null;
            var last = shown[^1];
            var text = string.Join(" ", shown.Select(n => n.Message)) + (_clicked is null ? "" : " Click here to open it.");
            _icon.ShowBalloonTip(5_000, last.Title, text,
                shown.Any(n => n.Kind == ProfileNoteKind.Problem) ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.None);
        }

        // One game is measured at a time, so there is rarely more than one; the newest is the one to show.
        if (results.LastOrDefault() is { } result && TrayNoteSettings.Current.Verdicts.IsOn)
        {
            _shown = [];
            _clicked = () => _open(new PageTarget(MainViewModel.ResultsPage, result.GameId));
            _icon.ShowBalloonTip(10_000, result.Title, result.Message, Forms.ToolTipIcon.Info);
        }

        // An urgent finding from the game that just closed shows last, so it is the note left on screen.
        if (findings.LastOrDefault() is { } finding && TrayNoteSettings.Current.UrgentFindings.IsOn)
        {
            _shown = [];
            _clicked = () => _open(new PageTarget(PcChecksPageViewModel.Page, finding.CheckKey));
            _icon.ShowBalloonTip(15_000, finding.Title, finding.Message, Forms.ToolTipIcon.Warning);
        }
    }

    /// <summary>Asks once now (the first look after connecting only takes note of what is there).</summary>
    public async Task CheckAsync()
    {
        var added = await _startup.CheckNewAsync();
        if (added.Count == 0 || !TrayNoteSettings.Current.NewStartupItems.IsOn)
            return;

        _shown = added;
        _clicked = null;
        var names = string.Join(", ", added.Select(i => i.Name));
        var text = added.Count == 1
            ? $"{names} added itself to startup. Click here to turn it off."
            : $"{added.Count} apps added themselves to startup: {names}. Click here to turn them off.";
        _icon.ShowBalloonTip(15_000, "New startup item", text, Forms.ToolTipIcon.Info);
    }

    /// <summary>
    /// A note listing what something else undid (a Windows update, or an app's own update switching its startup item
    /// back on), counting both, or what was put back automatically. Clicking it opens the list, where the user
    /// re-applies all or picks.
    /// </summary>
    public void ShowDrift(DriftReport report, Action openDrift)
    {
        if (!TrayNoteSettings.Current.Drift.IsOn)
            return;
        if (report.Drifted.Count > 0)
        {
            _clicked = openDrift;
            _icon.ShowBalloonTip(15_000, "Some changes were undone", $"{report.Message} Click here to choose.", Forms.ToolTipIcon.Info);
        }
        else if (report.Reapplied.Count > 0 || report.NewlyUnsupported.Count > 0)
        {
            _clicked = openDrift;
            _icon.ShowBalloonTip(10_000, "After an update", report.Message, Forms.ToolTipIcon.Info);
        }
    }

    private async Task TurnOffShownAsync()
    {
        var shown = _shown;
        _shown = [];
        var failed = new List<string>();
        foreach (var item in shown)
        {
            try
            {
                var result = await _startup.SetEnabledAsync(item.Id, enabled: false);
                if (result is not { Succeeded: true })
                    failed.Add(item.Name);
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Turning off new startup item {Item} failed", item.Id);
                failed.Add(item.Name);
            }
        }

        var message = failed.Count == 0
            ? "Turned off. Switch it back on any time on the Startup & Services page."
            : $"Couldn't turn off {string.Join(", ", failed)}. See the Startup & Services page.";
        _icon.ShowBalloonTip(5_000, "Startup", message, failed.Count == 0 ? Forms.ToolTipIcon.Info : Forms.ToolTipIcon.Warning);
    }

    /// <summary>The app's red "E" at the tray's size, from the same icon file as the window's.</summary>
    private static System.Drawing.Icon AppIcon()
    {
        using var file = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/ElyntOptimizer;component/Assets/elynt.ico")).Stream;
        return new System.Drawing.Icon(file, Forms.SystemInformation.SmallIconSize);
    }

    public void Dispose()
    {
        _timer.Stop();
        _profileTimer.Stop();
        _icon.Visible = false;
        _icon.Icon?.Dispose();
        _icon.Dispose();
    }
}
