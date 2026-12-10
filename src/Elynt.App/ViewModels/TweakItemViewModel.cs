using Elynt.Core;
using Elynt.Core.Games;
using Elynt.Core.Tweaks;

namespace Elynt.App.ViewModels;

/// <summary>
/// One row in the tweak list. Flipping <see cref="IsOn"/> applies or undoes the tweak straight away. A pick-one row
/// (<see cref="IsChoice"/>) has no switch: it sets its choice from <see cref="Choices"/> instead.
/// </summary>
public sealed class TweakItemViewModel(TweakView view, Func<TweakItemViewModel, bool, Task> flip) : ObservableObject
{
    private TweakView _view = view;
    private bool _isBusy;
    private string? _message;
    // A pick-one row's options as the service last sent them; empty for a row with a switch.
    private IReadOnlyList<TweakView> _options = [];
    private Func<TweakItemViewModel, string?, Task>? _choose;

    public TweakView View
    {
        get => _view;
        set
        {
            if (Set(ref _view, value))
            {
                // Every label is derived from the view, so refresh them all.
                OnPropertyChanged(string.Empty);
            }
        }
    }

    public string Name => Choice?.Name ?? View.Name;

    /// <summary>One plain sentence under the name, so the row says what it does without being selected.</summary>
    public string? Summary => Choice?.Summary ?? View.Summary;

    public string TierText => View.Tier switch
    {
        EvidenceTier.Proven => "Proven",
        EvidenceTier.Situational => "Situational",
        _ => "Possible placebo",
    };

    /// <summary>
    /// A label for a tweak that isn't about speed: "Picture setting" (Auto HDR), "Fix" (multiplane overlay), "Battery
    /// setting" (Endurance Gaming) or "Power and heat setting" (Radeon Chill). Null for a speed tweak, which most are.
    /// </summary>
    public string? PurposeText => View.Purpose switch
    {
        TweakPurpose.Picture => "Picture setting",
        TweakPurpose.Fix => "Fix",
        TweakPurpose.Battery => "Battery setting",
        TweakPurpose.PowerAndHeat => "Power and heat setting",
        _ => null,
    };

    public bool HasPurpose => PurposeText is not null;

    /// <summary>
    /// When the change takes effect, where that isn't straight away: "Next time the game starts" for a driver setting,
    /// "When OneDrive restarts" for OneDrive's caps.
    /// </summary>
    public string? TakesEffectText => View.TakesEffect switch
    {
        TakesEffect.NextGameStart => "Next time the game starts",
        TakesEffect.OneDriveRestart => "When OneDrive restarts",
        _ => null,
    };

    public bool HasTakesEffect => TakesEffectText is not null;

    /// <summary>"All games" on a driver setting for every game, set apart from its per-game rows.</summary>
    public string? GamesText => View.AllGames ? "All games" : null;

    public bool HasGamesText => GamesText is not null;

    /// <summary>The page's rows with no header of their own, listed first.</summary>
    public const string MainGroup = "Tweaks";
    public const string PlaceboGroup = "Possible placebo";

    /// <summary>Possible-placebo tweaks are listed in their own group, folded at the bottom of the page.</summary>
    public bool IsPlacebo => View.Tier == EvidenceTier.PossiblePlacebo;

    /// <summary>
    /// The group the list puts the row in: the placebo fold, else the header the catalogue gives the tweak (such as
    /// "Telemetry"), else the page's plain rows.
    /// </summary>
    public string Group => IsPlacebo ? PlaceboGroup : View.Group ?? MainGroup;

    /// <summary>
    /// A page's rows in the order the list shows them: the plain rows, then each header's rows in the order the
    /// catalogue first lists that header, then the placebo fold. A grouped list shows its groups in the order of their
    /// first row, so this is what puts the headers in order. Within each group, rows that fit this PC come first, and
    /// each game's own row sits right under the per-game tweak it was set with.
    /// </summary>
    public static IReadOnlyList<TweakItemViewModel> InPageOrder(IEnumerable<TweakItemViewModel> rows)
    {
        var listed = rows.ToList();
        var groups = listed.Select(row => row.Group).Distinct().ToList();
        return UnderTheirTweak(listed
            .OrderBy(row => row.IsPlacebo)
            .ThenBy(row => row.Group == MainGroup ? -1 : groups.IndexOf(row.Group))
            .ThenBy(row => row.IsNotApplicable)
            .ToList());
    }

    /// <summary>Moves each game's own row (<c>template-id|game.exe</c>) to just after its per-game tweak's row, in the order they came.</summary>
    private static List<TweakItemViewModel> UnderTheirTweak(List<TweakItemViewModel> rows)
    {
        var perGame = rows.Where(row => row.IsPerGame).Select(row => row.View.Id).ToHashSet(StringComparer.Ordinal);
        var games = rows.Where(row => SetWith(row) is { } id && perGame.Contains(id)).ToLookup(row => SetWith(row)!);
        var ordered = new List<TweakItemViewModel>(rows.Count);
        foreach (var row in rows)
        {
            if (SetWith(row) is { } id && perGame.Contains(id))
                continue;
            ordered.Add(row);
            if (row.IsPerGame)
                ordered.AddRange(games[row.View.Id]);
        }
        return ordered;
    }

    /// <summary>The per-game tweak a game's own row was set with, or null for any other row.</summary>
    private static string? SetWith(TweakItemViewModel row) =>
        row.View.Id.IndexOf(PerGameTweak.Separator) is > 0 and var at ? row.View.Id[..at] : null;

    /// <summary>
    /// A tweak list's rows, in the order the service lists the tweaks: one per tweak, except that a pick-one choice's
    /// options (the power plans) share one row, where the first of them is listed.
    /// </summary>
    /// <param name="choose">Sends a pick-one row's choice: an option's tweak id, or null for the default.</param>
    public static IReadOnlyList<TweakItemViewModel> Rows(
        IEnumerable<TweakView> views, Func<TweakItemViewModel, bool, Task> flip, Func<TweakItemViewModel, string?, Task> choose)
    {
        var listed = views.ToList();
        var choices = listed.Where(v => v.Choice is not null).GroupBy(v => v.Choice!.Id).ToDictionary(g => g.Key, g => g.ToList());
        var rows = new List<TweakItemViewModel>();
        foreach (var view in listed)
        {
            if (view.Choice is null)
                rows.Add(new(view, flip));
            else if (choices.Remove(view.Choice.Id, out var options))
                rows.Add(new(Shown(options), flip) { _options = options, _choose = choose });
        }
        return rows;
    }

    /// <summary>The option a pick-one row shows the details of: the one that is on, else the first that fits this PC.</summary>
    private static TweakView Shown(IReadOnlyList<TweakView> options) =>
        options.FirstOrDefault(o => o.State == TweakState.On) ?? options.FirstOrDefault(o => o.Applicable) ?? options[0];

    public string ReversibilityText => View.Reversibility switch
    {
        Reversibility.Reversible => "Reversible",
        Reversibility.NeedsDownload => "Undo needs a download",
        _ => "Destructive",
    };

    /// <summary>Every risk flag, plus one badge per anti-cheat that objects.</summary>
    public IReadOnlyList<string> RiskBadges
    {
        get
        {
            var badges = new List<string>();
            if (View.Risks.HasFlag(RiskFlags.SecurityRisk)) badges.Add("Security risk");
            if (View.Risks.HasFlag(RiskFlags.NeedsReboot)) badges.Add("Needs reboot");
            if (View.Risks.HasFlag(RiskFlags.CanStopBoot)) badges.Add("Can stop boot");
            badges.AddRange(View.AntiCheat.Select(c => $"Anti-cheat: {AntiCheatName(c.AntiCheat)}"));
            return badges;
        }
    }

    /// <summary>One line per objecting anti-cheat for the detail pane. Warns; never blocks.</summary>
    public IReadOnlyList<string> AntiCheatWarnings => View.AntiCheat
        .Select(c => $"{AntiCheatName(c.AntiCheat)}: {SeverityText(c.Severity)} ({c.Detail})")
        .ToList();

    public bool HasAntiCheatWarnings => View.AntiCheat.Count > 0;

    /// <summary>Names the installed games this tweak would affect, e.g. "... may stop VALORANT (Riot Vanguard) from launching."</summary>
    public string? GamesWarning => View.AntiCheatWarning;

    public bool HasGamesWarning => View.AntiCheatWarning is not null;

    public bool IsDestructive => View.Reversibility == Reversibility.Destructive;

    public bool HasApplyWarning => View.ApplyWarning is not null;

    /// <summary>Warnings for this PC's hardware, such as the X3D core-parking and Frame Generation notes.</summary>
    public IReadOnlyList<string> Warnings => View.Warnings;

    public bool HasWarnings => View.Warnings.Count > 0;

    /// <summary>A per-game choice: instead of a switch it offers "Choose a game…".</summary>
    public bool IsPerGame => View.PerGame;

    public bool HasSwitch => !View.PerGame && !IsChoice;

    /// <summary>
    /// The state beside the detail pane's switch: "On", "Off", "Per game", "Not applicable". A pick-one row's choice
    /// already shows which option is on, so it only says what that can't.
    /// </summary>
    public string StateText => View.PerGame ? "Per game" : !View.Applicable && View.State == TweakState.Off
        ? "Not applicable"
        : IsChoice ? (View.PendingReboot ? "Pending reboot" : "")
        : (View.State == TweakState.On ? "On" : "Off") + (View.PendingReboot ? " · pending reboot" : "");

    /// <summary>
    /// What the row says beside its labels, or null for nothing. Its switch already shows on or off, so only what the
    /// switch can't say.
    /// </summary>
    public string? RowStateText => View.PerGame ? "Per game"
        : !View.Applicable && View.State == TweakState.Off ? "Not applicable"
        : View.PendingReboot ? "Pending reboot"
        : null;

    public bool HasRowStateText => RowStateText is not null;

    public bool PendingReboot => View.PendingReboot;

    public bool IsNotApplicable => !View.Applicable;

    public string? NotApplicableReason => View.NotApplicableReason;

    /// <summary>A transient block the user clears by hand (e.g. Defender's Tamper Protection), with a how-to guide.</summary>
    public bool IsBlocked => View.Blocked;

    /// <summary>Why the tweak is blocked, ending with what the steps below are for; the whole reason when it has no steps.</summary>
    public string? BlockIntro => View.BlockGuide?.Reason ?? View.BlockedReason;

    /// <summary>How to clear the block, as the detail pane's numbered list.</summary>
    public IReadOnlyList<GuideStepRow> BlockSteps =>
        View.BlockGuide?.Steps.Select((step, i) => new GuideStepRow($"{i + 1}.", step)).ToList() ?? [];

    public bool HasBlockSteps => View.BlockGuide is { Steps.Count: > 0 };

    /// <summary>What to do once the steps are done, under them.</summary>
    public string? BlockAfter => View.BlockGuide?.After;

    /// <summary>
    /// Why the switch is locked, as the label on the row and in the detail pane reads, or null when it isn't. Every
    /// lock's words live here and nowhere in the XAML, so another lock adds its own case to this one switch.
    /// </summary>
    public string? LockText => View switch
    {
        // On because something other than the app set it: the app has nothing of its own to undo.
        { AlreadySet: true } => "Already set on this PC",
        // On by the app's own destructive change, which has nothing to put back, so it stays on (ADR 0002).
        { Reversibility: Reversibility.Destructive, State: TweakState.On } => CantBeUndoneText,
        _ => null,
    };

    /// <summary>The words for a destructive change that is in place, on its switch and on its Undo history row alike.</summary>
    public const string CantBeUndoneText = "Can't be undone";

    /// <summary>The switch can't be flipped either way; <see cref="LockText"/> says why.</summary>
    public bool IsLocked => LockText is not null;

    /// <summary>
    /// The lock is the app's own destructive change, so its label is the red danger pill, like "Destructive". A tweak
    /// already set on this PC is locked too, but plainly: nothing the app did is beyond undoing.
    /// </summary>
    public bool CantBeUndone => LockText == CantBeUndoneText;

    private static string AntiCheatName(AntiCheat antiCheat) => antiCheat switch
    {
        AntiCheat.Vanguard => "Riot Vanguard",
        AntiCheat.FaceIt => "FACEIT",
        AntiCheat.EasyAntiCheat => "Easy Anti-Cheat",
        AntiCheat.BattlEye => "BattlEye",
        AntiCheat.Ricochet => "Ricochet",
        AntiCheat.Javelin => "EA Javelin",
        _ => antiCheat.ToString(),
    };

    private static string SeverityText(AntiCheatSeverity severity) => severity switch
    {
        AntiCheatSeverity.WontLaunch => "games won't launch",
        AntiCheatSeverity.Restricted => "games run with restrictions",
        AntiCheatSeverity.Kick => "may kick you from a match",
        _ => "blocks the tool, the game still runs",
    };

    /// <summary>The detected state. Setting it sends the command; the switch then shows what the service detects.</summary>
    public bool IsOn
    {
        get => View.State == TweakState.On;
        set
        {
            if (value != IsOn && !IsBusy)
                _ = flip(this, value);
        }
    }

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (Set(ref _isBusy, value))
                OnPropertyChanged(nameof(IsEnabled));
        }
    }

    /// <summary>
    /// A locked switch (see <see cref="LockText"/>) can't be flipped at all, whether or not the tweak fits this PC or is
    /// blocked. A not-applicable tweak can only be switched off, and only when it has something to undo. A blocked tweak
    /// (e.g. Defender off while Tamper Protection is on) can't be turned on until the user clears the block by hand, but
    /// can still be turned back off when it is on. A pick-one row can be set whenever it isn't busy: each of its
    /// <see cref="Choices"/> says whether it can be chosen.
    /// </summary>
    public bool IsEnabled => !IsBusy && (IsChoice || (!IsLocked && (View.Applicable || View.CanUndo) &&
        (!IsBlocked || View.CanUndo || View.State == TweakState.On)));

    /// <summary>The service's answer to the last flip, shown in the detail pane.</summary>
    public string? Message
    {
        get => _message;
        set => Set(ref _message, value);
    }

    /// <summary>Makes the switch re-read <see cref="IsOn"/>, e.g. after a refused flip.</summary>
    public void RefreshSwitch() => OnPropertyChanged(nameof(IsOn));

    /// <summary>
    /// A pick-one row: the options of a choice such as the power plan, of which at most one is on. Its name, summary
    /// and segmented choice are the choice's; its labels and the detail pane are those of the option it shows.
    /// </summary>
    public bool IsChoice => _options.Count > 0;

    private ChoiceGroup? Choice => IsChoice ? View.Choice : null;

    /// <summary>A pick-one row's segmented choice: the default, then each option; the one in place is selected.</summary>
    public IReadOnlyList<ChoiceOptionViewModel> Choices
    {
        get
        {
            if (Choice is not { } choice)
                return [];
            var on = _options.FirstOrDefault(o => o.State == TweakState.On);
            // The default undoes the app's change, so an option set by Windows or another tool leaves it nothing to do.
            List<ChoiceOptionViewModel> choices = [new(this, null, choice.DefaultLabel, on is null, on is null || on.CanUndo)];
            foreach (var option in choice.Options)
            {
                if (Option(option.TweakId) is not { } view)
                    continue;
                var selected = view.Id == on?.Id;
                choices.Add(new(this, view.Id, option.Label, selected, selected || (view.Applicable && !view.Blocked)));
            }
            return choices;
        }
    }

    /// <summary>One of a pick-one row's options, as the service last sent it, or null when the row has no such option.</summary>
    public TweakView? Option(string tweakId) => _options.FirstOrDefault(o => o.Id == tweakId);

    /// <summary>
    /// Whether this is the tweak's row: its own, or the pick-one row it is an option of. The sidebar's search opens a
    /// tweak by finding it.
    /// </summary>
    public bool Lists(string tweakId) => View.Id == tweakId || Option(tweakId) is not null;

    /// <summary>Sends a choice, unless it is already the one in place, can't be chosen, or another is on its way.</summary>
    public Task ChooseAsync(ChoiceOptionViewModel choice) =>
        _choose is null || IsBusy || choice.IsSelected || !choice.IsEnabled ? Task.CompletedTask : _choose(this, choice.TweakId);

    /// <summary>Shows a pick-one row's options as the service now reports them, after a choice.</summary>
    public void ShowChoice(IReadOnlyList<TweakView> options)
    {
        if (!IsChoice || options.Count == 0)
            return;
        _options = options;
        _view = Shown(options);
        // Every label and the segmented choice are derived from the options, so refresh them all.
        OnPropertyChanged(string.Empty);
    }

    /// <summary>
    /// "On this PC" in the detail pane: each game's verdict on the newest change to this tweak (or to one of a pick-one
    /// row's options) that a before-and-after compared. Empty while there is none, and the block hides.
    /// </summary>
    public IReadOnlyList<ChangeVerdictView> OnThisPc { get; private set; } = [];

    public bool HasResults => OnThisPc.Count > 0;

    /// <summary>Takes this row's results from Results by change, whose changes come newest first.</summary>
    public void ShowResults(IEnumerable<ResultsPageViewModel.ChangeRow> changes)
    {
        OnThisPc = [.. changes.Where(c => Lists(c.TweakId)).SelectMany(c => c.Games).DistinctBy(g => g.GameId, GameIds.Comparer)];
        OnPropertyChanged(nameof(OnThisPc));
        OnPropertyChanged(nameof(HasResults));
    }

    /// <summary>Shows the row's tweak, or each of a pick-one row's options, as the service now reports it.</summary>
    public void ShowLatest(IReadOnlyDictionary<string, TweakView> views)
    {
        if (IsChoice)
            ShowChoice(_options.Select(o => views.GetValueOrDefault(o.Id, o)).ToList());
        else if (views.TryGetValue(View.Id, out var view))
            View = view;
    }
}

/// <summary>
/// One numbered step of a blocked tweak's guide in the detail pane, with a link to the repair tool that helps with it
/// when it has one.
/// </summary>
/// <param name="Number">Its number in the list: "1.".</param>
public sealed record GuideStepRow(string Number, GuideStep Step)
{
    public string Text => Step.Text;

    public bool HasFix => Step.Fix is not null;

    /// <summary>When the repair tool is needed, leading into the link: "If it opens as a blank white window, fix that first:".</summary>
    public string? FixWhen => Step.Fix is { } fix ? $"{fix.When}:" : null;

    /// <summary>The link's text: the tool's name as the Repair page shows it.</summary>
    public string? FixName => Step.Fix?.ToolName;

    /// <summary>What the link opens: the Repair page with the tool selected.</summary>
    public PageTarget? Opens => Step.Fix is { } fix ? new PageTarget(Sections.Repair, fix.ToolId) : null;
}
