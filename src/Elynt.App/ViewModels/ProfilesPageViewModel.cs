using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using Elynt.Core.Games;
using Elynt.Core.Ipc;
using Elynt.Core.Measuring;
using Elynt.Core.Profiles;
using Elynt.Core.Tuning.Cpu;
using Elynt.Core.Tweaks;
using Serilog;

namespace Elynt.App.ViewModels;

/// <summary>
/// The Per-game profiles page, games first: the games found on this PC, each marked when it has a profile, and the
/// profile editor for the selected game, which the detail pane shows. The editor holds instant changes (the power plan,
/// Game Mode and the like), background apps to close or lower, the game's priority, Efficiency mode and cores (where the
/// processor offers a choice), the timer resolution, one app's upload cap and GPU/CPU tuning; the service applies them
/// when the game starts. A game's on-off test shows there too, with how far along it is and Stop.
/// Anti-cheat warnings for the game show while editing.
/// </summary>
/// <param name="client">The current connection to the service, or null while disconnected.</param>
public sealed class ProfilesPageViewModel(Func<EnginePipeClient?> client) : ObservableObject
{
    private IReadOnlyList<GameProfile> _saved = [];
    private IReadOnlyList<OnOffTestView> _onOffTests = [];
    private OnOffTestLine? _onOffTest;
    private string _filter = "";
    private GameRow? _selectedGame;
    private string? _chosenExe;
    private PriorityChoice _priority = PriorityChoice.All[0];
    private bool _raiseTimerResolution;
    private bool _lowerBackgroundPriority;
    private bool _keepOutOfEfficiencyMode;
    private bool _keepOnCores;
    private CoreChoice _coreChoice;
    private string? _message;
    private string? _gamesMessage;
    private IReadOnlyList<GpuProfileTuning> _gpuTuning = [];
    private CpuProfileTuning? _cpuTuning;
    private string? _uploadCapApp;
    private UploadRateChoice _uploadRate = UploadRateChoice.Default;
    private string? _warnings;

    /// <summary>How many loads have started, so only the newest shows when two overlap.</summary>
    private int _loads;

    /// <summary>
    /// Every game found on this PC, by name, marked when it has a profile; then any profile whose game is no longer
    /// found, so it can still be edited or deleted.
    /// </summary>
    public ObservableCollection<GameRow> Games { get; } = [];

    /// <summary>The games "Find a game" matches, in the same order: the rows the page draws.</summary>
    public ObservableCollection<GameRow> Shown { get; } = [];

    /// <summary>Part of a game's name, launcher or anti-cheat, typed into "Find a game" over the list.</summary>
    public string Filter
    {
        get => _filter;
        set
        {
            if (Set(ref _filter, value))
                ShowMatches();
        }
    }

    /// <summary>How many games the list shows, under "Find a game": "4 games", or why there are none.</summary>
    public string ResultCount => Shown.Count switch
    {
        0 when Filter.Trim().Length > 0 => $"No games match \"{Filter.Trim()}\".",
        0 => "No games found yet. Add one by its .exe.",
        1 => "1 game",
        var count => $"{count} games",
    };

    /// <summary>
    /// Profile-eligible tweaks that fight each other (the power plans), each set as one pick-one choice, as on their
    /// own page, so a profile can't hold two.
    /// </summary>
    public ObservableCollection<ProfileChoice> Choices { get; } = [];

    /// <summary>Every other profile-eligible tweak, as a tick box.</summary>
    public ObservableCollection<ProfileTweakChoice> Tweaks { get; } = [];

    /// <summary>Background programs closed when the game starts and opened again after it closes.</summary>
    public ObservableCollection<AppToClose> AppsToClose { get; } = [];

    public IReadOnlyList<PriorityChoice> Priorities => PriorityChoice.All;

    /// <summary>Picks a program's .exe for the apps-to-close list. Set by the window.</summary>
    public Func<string?> PickApp { get; set; } = () => null;

    /// <summary>Picks a game's .exe, opening in the game's folder. Set by the window.</summary>
    public Func<string, string?> PickGameExe { get; set; } = _ => null;

    /// <summary>Picks the .exe of the app whose uploads the profile caps. Set by the window.</summary>
    public Func<string?> PickUploadApp { get; set; } = () => null;

    /// <summary>The app whose uploads are capped while the game runs, by its .exe; null when the profile caps none.</summary>
    public string? UploadCapApp
    {
        get => _uploadCapApp;
        private set
        {
            if (Set(ref _uploadCapApp, value))
                ShowUploadCap();
        }
    }

    public bool HasUploadCap => UploadCapApp is not null;

    /// <summary>The capped app's own description ("Microsoft OneDrive"), else its file name.</summary>
    public string UploadCapName => UploadCapApp is { } app ? AppName(app) : "";

    /// <summary>Under the capped app's name: "Uploads capped to 1 Mbit/s while Fortnite runs".</summary>
    public string UploadCapSummary =>
        HasUploadCap ? $"Uploads capped to {UploadRate.Label} while {SelectedGame?.Name ?? "the game"} runs" : "";

    /// <summary>The button under the cap: it picks the app, or another one in its place.</summary>
    public string UploadCapButton => HasUploadCap ? "Cap another app instead…" : "Cap an app's uploads…";

    /// <summary>The caps offered, slowest first, plus a saved one that isn't among them.</summary>
    public ObservableCollection<UploadRateChoice> UploadRates { get; } = [.. UploadRateChoice.All];

    /// <summary>The most the capped app may send while the game runs.</summary>
    public UploadRateChoice UploadRate
    {
        get => _uploadRate;
        // A list that loses its selection sets null; the cap stays as it was.
        set
        {
            if (value is not null && Set(ref _uploadRate, value))
                OnPropertyChanged(nameof(UploadCapSummary));
        }
    }

    /// <summary>The game whose profile the detail pane shows.</summary>
    public GameRow? SelectedGame
    {
        get => _selectedGame;
        set
        {
            if (Set(ref _selectedGame, value))
            {
                ShowProfile();
                OnPropertyChanged(nameof(HasGame));
            }
        }
    }

    public bool HasGame => SelectedGame is not null;

    /// <summary>
    /// The .exe the profile is for: the selected game's, or for a game its launcher gave no .exe for, the one chosen
    /// for it. Null until that is chosen.
    /// </summary>
    public string? ExePath => SelectedGame?.ExePath ?? _chosenExe;

    /// <summary>
    /// The selected game's launcher gave only its folder (Steam, Battle.net), so the editor asks for its .exe before it
    /// can make a profile: profiles start when that .exe does.
    /// </summary>
    public bool NeedsExe => HasGame && ExePath is null;

    /// <summary>The editor's changes show once the profile's .exe is known.</summary>
    public bool CanEdit => ExePath is not null;

    /// <summary>Why the editor asks for the .exe.</summary>
    public string ExeNote => SelectedGame is { } game
        ? $"{game.Launcher} gives only {game.Name}'s folder, not the .exe that starts it. Choose that .exe to make a profile."
        : "";

    public PriorityChoice Priority
    {
        get => _priority;
        set => Set(ref _priority, value);
    }

    public bool RaiseTimerResolution
    {
        get => _raiseTimerResolution;
        set => Set(ref _raiseTimerResolution, value);
    }

    /// <summary>Apps running beside the game go to Below normal priority while it runs: gentler than closing them.</summary>
    public bool LowerBackgroundPriority
    {
        get => _lowerBackgroundPriority;
        set => Set(ref _lowerBackgroundPriority, value);
    }

    public bool KeepOutOfEfficiencyMode
    {
        get => _keepOutOfEfficiencyMode;
        set => Set(ref _keepOutOfEfficiencyMode, value);
    }

    /// <summary>Whether this PC's processor offers a choice of cores (V-Cache or P-cores), so the editor shows its tick box.</summary>
    public bool HasCoreOption => _coreChoice != CoreChoice.AllCores;

    /// <summary>The core choice's tick box words; P-cores say they are possible placebo.</summary>
    public string CoreOptionLabel => _coreChoice switch
    {
        CoreChoice.VCache => "Keep the game on the V-Cache cores",
        CoreChoice.PCores => "Keep the game on the P-cores (possible placebo)",
        _ => "",
    };

    /// <summary>When the core choice helps, shown as its tick box's tooltip.</summary>
    public string CoreOptionNote => _coreChoice switch
    {
        CoreChoice.VCache =>
            "Keeps the game on the half of the processor with the 3D V-Cache while it runs. Only for a game AMD's own " +
            "steering misses: with its chipset driver, Game Bar and the Balanced plan, Windows usually does this already.",
        CoreChoice.PCores =>
            "Keeps the game on the P-cores while it runs. Windows already favours them for the game in front, so this may " +
            "change nothing; Intel's free Application Optimization app is Intel's own fix for the games it lists.",
        _ => "",
    };

    /// <summary>The game is kept on the offered cores while it runs.</summary>
    public bool KeepOnCores
    {
        get => _keepOnCores;
        set => Set(ref _keepOnCores, value);
    }

    /// <summary>GPU settings while the game runs, taken from the Overclocking page.</summary>
    public string GpuTuningSummary => _gpuTuning.Count == 0
        ? "None: the GPU stays as it is."
        : string.Join("; ", _gpuTuning.Select(g => $"{g.DeviceId}: {string.Join(", ", g.Values.Select(v => $"{v.Key} {v.Value}"))}"));

    /// <summary>The CPU tune while the game runs, taken from the Overclocking page.</summary>
    public string CpuTuningSummary => _cpuTuning?.Tune is not { } tune
        ? "None: the CPU stays as it is."
        : string.Join(", ", new (string Name, int? Value, string Unit)[]
            {
                ("Curve Optimizer", tune.CurveOptimizer, ""), ("PPT", tune.PptWatts, " W"), ("TDC", tune.TdcAmps, " A"),
                ("EDC", tune.EdcAmps, " A"), ("PL1", tune.Pl1Watts, " W"), ("PL2", tune.Pl2Watts, " W"),
            }.Where(p => p.Value is not null).Select(p => $"{p.Name} {p.Value}{p.Unit}"));

    /// <summary>
    /// The game's running on-off test: the change its profile switches on in a random half of the play sessions, and how
    /// far along it is. Null while it has none.
    /// </summary>
    public OnOffTestLine? OnOffTest
    {
        get => _onOffTest;
        private set
        {
            if (Set(ref _onOffTest, value))
                OnPropertyChanged(nameof(HasOnOffTest));
        }
    }

    public bool HasOnOffTest => OnOffTest is not null;

    /// <summary>Anti-cheat warnings for this game and the profile as edited so far. They warn; saving still works.</summary>
    public string? Warnings
    {
        get => _warnings;
        private set => Set(ref _warnings, value);
    }

    /// <summary>The service's answer to the last save or delete, with any anti-cheat warnings.</summary>
    public string? Message
    {
        get => _message;
        private set => Set(ref _message, value);
    }

    /// <summary>The service's answer to the last game added or removed, under "Find a game".</summary>
    public string? GamesMessage
    {
        get => _gamesMessage;
        set => Set(ref _gamesMessage, value);
    }

    /// <summary>Reads the games, the profiles and the tweaks a profile can hold, keeping the selected game.</summary>
    /// <param name="select">A game to select instead, such as one just added.</param>
    public async Task LoadAsync(InstalledGame? select = null)
    {
        if (client() is not { } engine)
            return;
        var load = Interlocked.Increment(ref _loads);
        try
        {
            var tweaks = await engine.ListTweaksAsync();
            var cores = await engine.ProfileCoreChoiceAsync();
            var saved = await engine.ListProfilesAsync();
            var games = await engine.ListGamesAsync();
            var tests = await engine.ListOnOffTestsAsync();
            // A load started since (a PC checks fix's, while the page's own was under way) shows in its place.
            if (load != Volatile.Read(ref _loads))
                return;

            var eligible = tweaks.Where(t => t.ProfileEligible && !t.PerGame && t.Applicable).ToList();
            Choices.Clear();
            foreach (var group in eligible.Where(t => t.Choice is not null).GroupBy(t => t.Choice!.Id))
                Choices.Add(new ProfileChoice(group.First().Choice!, group.Select(t => t.Id).ToList()));
            Tweaks.Clear();
            foreach (var tweak in eligible.Where(t => t.Choice is null))
                Tweaks.Add(new ProfileTweakChoice(tweak.Id, tweak.Name, tweak.WhatItDoes));
            _coreChoice = cores;
            OnPropertyChanged(nameof(HasCoreOption));
            OnPropertyChanged(nameof(CoreOptionLabel));
            OnPropertyChanged(nameof(CoreOptionNote));

            _saved = saved;
            _onOffTests = tests;
            var selected = SelectedGame;
            Games.Clear();
            foreach (var row in GameRow.All(games, _saved))
                Games.Add(row);
            Shown.Clear();
            ShowMatches();

            _selectedGame = Games.FirstOrDefault(g => select is not null && select.Equals(g.Game))
                ?? Games.FirstOrDefault(g => selected is not null && g.IsSameGame(selected))
                ?? Games.FirstOrDefault();
            OnPropertyChanged(nameof(SelectedGame));
            OnPropertyChanged(nameof(HasGame));
            ShowProfile();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Loading per-game profiles failed");
            Message = $"Couldn't read the profiles: {ex.Message}";
        }
    }

    /// <summary>
    /// A PC checks fix for a big transfer: opens the game's profile with the program on its list of apps to close, or
    /// with its uploads capped, for the user to look over and save. Nothing is saved until they press Save.
    /// </summary>
    /// <param name="gameExe">The game's .exe, as it ran.</param>
    /// <param name="app">The program's .exe.</param>
    public async Task ShowFixAsync(string gameExe, string app, bool capUploads)
    {
        await LoadAsync();
        // A game its launcher gave no .exe for (Steam, Battle.net) is found by its folder, and takes the .exe that ran.
        var row = Games.FirstOrDefault(g => g.ExePath is { } exe && WinPathSame(exe, gameExe))
            ?? Games.FirstOrDefault(g => g.Game is { } game && IsInside(gameExe, game.InstallPath));
        if (row is null)
        {
            Message = $"{FileName(gameExe)} isn't among your games any more, so it has no profile to change. Nothing was changed.";
            return;
        }
        SelectedGame = row;
        if (ExePath is null)
        {
            _chosenExe = gameExe;
            ExeChanged();
        }
        var name = AppName(app);
        if (capUploads)
        {
            UploadCapApp = app;
            _ = RefreshWarningsAsync();
            Message = $"{name}'s uploads are capped while {row.Name} runs. Pick the speed, then press Save to keep it.";
            return;
        }
        if (!AppsToClose.Any(a => WinPathSame(a.Path, app)))
            AppsToClose.Add(new AppToClose(app));
        Message = $"{name} is on the list of apps to close while {row.Name} runs. Press Save to keep it.";
    }

    /// <summary>
    /// Brings <see cref="Shown"/> to the games that match, taking out and putting in rows rather than refilling it, so
    /// the list keeps its selection while the selected game still matches.
    /// </summary>
    private void ShowMatches()
    {
        var search = Filter.Trim();
        var matches = Games.Where(g => Matches(g.Name) || Matches(g.Detail)).ToList();
        for (var i = Shown.Count - 1; i >= 0; i--)
        {
            if (!matches.Contains(Shown[i]))
                Shown.RemoveAt(i);
        }
        for (var i = 0; i < matches.Count; i++)
        {
            if (i >= Shown.Count || Shown[i] != matches[i])
                Shown.Insert(i, matches[i]);
        }
        OnPropertyChanged(nameof(ResultCount));

        bool Matches(string text) => text.Contains(search, StringComparison.CurrentCultureIgnoreCase);
    }

    /// <summary>
    /// Asks for the .exe of a game its launcher gave no .exe for, from the game's folder. One from elsewhere is refused:
    /// the profile would then be for another program.
    /// </summary>
    public void ChooseExe()
    {
        if (SelectedGame is not { Game: { } game } || PickGameExe(game.InstallPath) is not { } exe)
            return;
        if (!IsInside(exe, game.InstallPath))
        {
            Message = $"{FileName(exe)} isn't in {game.Name}'s folder ({game.InstallPath}). Choose the .exe inside it that starts the game.";
            return;
        }
        _chosenExe = exe;
        ExeChanged();
        Message = "This game has no profile yet.";
        _ = RefreshWarningsAsync();
    }

    private void ExeChanged()
    {
        OnPropertyChanged(nameof(ExePath));
        OnPropertyChanged(nameof(NeedsExe));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(ExeNote));
    }

    public void AddApp()
    {
        if (PickApp() is { } exe && !AppsToClose.Any(a => WinPathSame(a.Path, exe)))
            AppsToClose.Add(new AppToClose(exe));
    }

    /// <summary>Takes one app off the list, from the "×" on its row.</summary>
    public void RemoveApp(AppToClose app) => AppsToClose.Remove(app);

    /// <summary>Picks the app whose uploads to cap, in place of any picked before; the cap stays as chosen.</summary>
    public void CapUploads()
    {
        if (PickUploadApp() is not { } exe)
            return;
        UploadCapApp = exe;
        // The service says straight away when it would refuse the app (anti-cheat, Windows itself, the game).
        _ = RefreshWarningsAsync();
    }

    /// <summary>Takes the cap off, from the "×" on its row.</summary>
    public void RemoveUploadCap()
    {
        UploadCapApp = null;
        _ = RefreshWarningsAsync();
    }

    private void ShowUploadCap()
    {
        OnPropertyChanged(nameof(HasUploadCap));
        OnPropertyChanged(nameof(UploadCapName));
        OnPropertyChanged(nameof(UploadCapSummary));
        OnPropertyChanged(nameof(UploadCapButton));
    }

    /// <summary>Takes the settings of every GPU that isn't on factory settings, as the Overclocking page set them.</summary>
    public async Task UseCurrentGpuAsync()
    {
        if (client() is not { } engine)
            return;
        try
        {
            var report = await engine.GetGpuTuningAsync();
            var tuned = report.Gpus.Where(g => !g.AtDefaults)
                .Select(g => new GpuProfileTuning(g.DeviceId, g.Controls.ToDictionary(c => c.Id, c => c.Current)))
                .ToList();
            if (tuned.Count == 0)
            {
                Message = "Every GPU is on factory settings. Tune it on the Overclocking page first, then take its settings here.";
                return;
            }
            SetGpuTuning(tuned);
            Message = "The GPU settings will be applied while this game runs, once you save.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Reading the GPU tuning failed");
            Message = $"Couldn't read the GPU settings: {ex.Message}";
        }
    }

    /// <summary>Takes the CPU tune on now (or the kept one) from the Overclocking page.</summary>
    public async Task UseCurrentCpuAsync()
    {
        if (client() is not { } engine)
            return;
        try
        {
            var report = await engine.GetCpuTuningAsync(advanced: true);
            if ((report.Active ?? report.Kept) is not { } tune)
            {
                Message = "The CPU is on its BIOS settings. Tune it on the Overclocking page first, then take the tune here.";
                return;
            }
            SetCpuTuning(new CpuProfileTuning(tune, Advanced: tune.CurveOptimizer < CpuTuning.CurveOptimizerCap, Unofficial: report.CurveOptimizerUnofficial));
            Message = "The CPU tune will be applied while this game runs, once you save.";
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Reading the CPU tuning failed");
            Message = $"Couldn't read the CPU settings: {ex.Message}";
        }
    }

    public void ClearGpu() => SetGpuTuning([]);

    public void ClearCpu() => SetCpuTuning(null);

    private void SetGpuTuning(IReadOnlyList<GpuProfileTuning> tuning)
    {
        _gpuTuning = tuning;
        OnPropertyChanged(nameof(GpuTuningSummary));
        _ = RefreshWarningsAsync();
    }

    private void SetCpuTuning(CpuProfileTuning? tuning)
    {
        _cpuTuning = tuning;
        OnPropertyChanged(nameof(CpuTuningSummary));
        _ = RefreshWarningsAsync();
    }

    /// <summary>Asks the service for the game's anti-cheat warnings on the profile as edited. Saves nothing.</summary>
    public async Task RefreshWarningsAsync()
    {
        if (client() is not { } engine || Edited() is not { } profile)
        {
            Warnings = null;
            return;
        }
        try
        {
            var check = await engine.CheckProfileAsync(profile);
            Warnings = !check.Succeeded ? check.Message
                : check.Warnings.Count == 0 ? null
                : $"Anti-cheat warnings: {string.Join(" ", check.Warnings)}";
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Checking the profile failed");
            Warnings = null;
        }
    }

    public async Task SaveAsync()
    {
        if (client() is not { } engine || Edited() is not { } profile)
            return;
        await RunAsync(() => engine.SaveProfileAsync(profile));
    }

    /// <summary>The profile as the editor shows it now, or null when no game with a known .exe is picked.</summary>
    private GameProfile? Edited() => ExePath is not { } exe ? null : new GameProfile(exe)
    {
        TweakIds = [.. Choices.Select(c => c.ChosenTweakId).OfType<string>(), .. Tweaks.Where(t => t.IsChecked).Select(t => t.Id)],
        AppsToClose = [.. AppsToClose.Select(a => a.Path)],
        Priority = Priority.Value,
        RaiseTimerResolution = RaiseTimerResolution,
        GpuTuning = _gpuTuning,
        CpuTuning = _cpuTuning,
        LowerBackgroundPriority = LowerBackgroundPriority,
        KeepOutOfEfficiencyMode = KeepOutOfEfficiencyMode,
        Cores = KeepOnCores ? _coreChoice : CoreChoice.AllCores,
        UploadCap = UploadCapApp is { } app ? new UploadCap(app, UploadRate.BitsPerSecond) : null,
    };

    /// <summary>Stop: ends the game's on-off test now and puts the change back as the user had it.</summary>
    public async Task StopOnOffTestAsync()
    {
        if (client() is not { } engine || ExePath is not { } exe || !HasOnOffTest)
            return;
        await RunAsync(() => engine.StopOnOffTestAsync(exe));
    }

    public async Task DeleteAsync()
    {
        if (client() is not { } engine || ExePath is not { } exe)
            return;
        await RunAsync(() => engine.DeleteProfileAsync(exe));
    }

    private async Task RunAsync(Func<Task<ProfileResult>> command)
    {
        try
        {
            var result = await command();
            Log.Information("Profile command: {Succeeded} {Message}", result.Succeeded, result.Message);
            var message = result.Warnings.Count == 0 ? result.Message : $"{result.Message} Anti-cheat warnings: {string.Join(" ", result.Warnings)}";
            await LoadAsync();
            Message = message;
        }
        catch (Exception ex)
        {
            Log.Error(ex, "A profile command failed");
            Message = $"The service couldn't do this: {ex.Message}";
        }
    }

    private void ShowProfile()
    {
        _chosenExe = null;
        ExeChanged();
        var profile = ExePath is { } exe ? _saved.FirstOrDefault(p => WinPathSame(p.ExePath, exe)) : null;
        foreach (var choice in Choices)
            choice.Show(profile?.TweakIds ?? []);
        foreach (var tweak in Tweaks)
            tweak.IsChecked = profile?.TweakIds.Contains(tweak.Id) == true;
        AppsToClose.Clear();
        foreach (var app in profile?.AppsToClose ?? [])
            AppsToClose.Add(new AppToClose(app));
        Priority = PriorityChoice.All.First(p => p.Value == profile?.Priority);
        RaiseTimerResolution = profile?.RaiseTimerResolution == true;
        LowerBackgroundPriority = profile?.LowerBackgroundPriority == true;
        KeepOutOfEfficiencyMode = profile?.KeepOutOfEfficiencyMode == true;
        KeepOnCores = profile is { Cores: not CoreChoice.AllCores } && profile.Cores == _coreChoice;
        if (profile?.UploadCap is { } cap && !UploadRates.Any(r => r.BitsPerSecond == cap.BitsPerSecond))
            UploadRates.Insert(UploadRates.Count(r => r.BitsPerSecond < cap.BitsPerSecond), new UploadRateChoice(cap.BitsPerSecond));
        UploadRate = profile?.UploadCap is { } saved ? UploadRates.First(r => r.BitsPerSecond == saved.BitsPerSecond) : UploadRateChoice.Default;
        UploadCapApp = profile?.UploadCap?.App;
        // Another game's profile may cap the same app: its summary names this game.
        ShowUploadCap();
        _gpuTuning = profile?.GpuTuning ?? [];
        _cpuTuning = profile?.CpuTuning;
        OnPropertyChanged(nameof(GpuTuningSummary));
        OnPropertyChanged(nameof(CpuTuningSummary));
        OnOffTest = ExePath is { } path && _onOffTests.FirstOrDefault(t => WinPathSame(t.ExePath, path)) is { } test ? OnOffTestLine.Of(test) : null;
        _ = RefreshWarningsAsync();
        // A game that needs its .exe first says so in its own note.
        Message = !CanEdit ? null : profile is null ? "This game has no profile yet." : null;
    }

    /// <summary>Whether two Windows paths name the same file, on any OS the tests run on.</summary>
    private static bool WinPathSame(string a, string b) =>
        string.Equals(a.Replace('/', '\\').TrimEnd('\\'), b.Replace('/', '\\').TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a Windows path is somewhere under a folder, on any OS the tests run on.</summary>
    private static bool IsInside(string path, string folder) =>
        path.Replace('/', '\\').StartsWith(folder.Replace('/', '\\').TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

    /// <summary>A Windows path's file name, on any OS the tests run on.</summary>
    private static string FileName(string path) => path.Replace('/', '\\').TrimEnd('\\').Split('\\')[^1];

    /// <summary>A program's own description ("Discord"), else its file name without ".exe".</summary>
    internal static string AppName(string path)
    {
        try
        {
            if (FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 } description)
                return description.Trim();
        }
        catch (Exception ex) when (ex is FileNotFoundException or ArgumentException or IOException)
        {
            // Gone or unreadable: the file name still says which program it is.
        }
        return FileTitle(path);
    }

    /// <summary>A Windows path's file name without its extension, on any OS the tests run on.</summary>
    internal static string FileTitle(string path)
    {
        var name = FileName(path);
        return name.LastIndexOf('.') is > 0 and var dot ? name[..dot] : name;
    }

    /// <summary>One game on the list: a game found on this PC, or a profile whose game is no longer found.</summary>
    public sealed class GameRow
    {
        private GameRow(InstalledGame? game, string? exePath, bool hasProfile)
        {
            Game = game;
            ExePath = exePath;
            HasProfile = hasProfile;
            Name = game?.Name ?? FileTitle(exePath!);
            Launcher = game is null ? "" : LauncherName(game.Launcher);
            Detail = game is null
                ? "Not in your games any more"
                : string.Join(" · ", game.AntiCheats.Select(AntiCheatWarning.Name).Prepend(Launcher));
        }

        /// <summary>The game as the service found it, or null for a profile whose game is no longer found.</summary>
        public InstalledGame? Game { get; }

        public string Name { get; }

        /// <summary>Where it was found: "Steam", or "Added by you". Empty for a profile whose game is no longer found.</summary>
        public string Launcher { get; }

        /// <summary>Where it was found and its anti-cheats: "Epic Games · Easy Anti-Cheat".</summary>
        public string Detail { get; }

        /// <summary>
        /// The .exe its profile is for: the one its launcher gave, else the one its saved profile was made for. Null
        /// while neither is known (Steam and Battle.net give only a game's folder).
        /// </summary>
        public string? ExePath { get; }

        public bool HasProfile { get; }

        /// <summary>Only games added by hand can be removed; launcher games go when the launcher uninstalls them.</summary>
        public bool CanRemove => Game?.Launcher == GameLauncher.Manual;

        /// <summary>Whether this is the same game as a row of a list loaded earlier.</summary>
        public bool IsSameGame(GameRow other) =>
            Game is { } game ? game.Equals(other.Game) : other.Game is null && WinPathSame(ExePath!, other.ExePath!);

        /// <summary>
        /// The list: each game with its profile, which is the one for its .exe or, for a game its launcher gave no .exe
        /// for, the one for an .exe in its folder (as the service matches them); then each profile no game has. By name.
        /// </summary>
        public static IReadOnlyList<GameRow> All(IReadOnlyList<InstalledGame> games, IReadOnlyList<GameProfile> profiles)
        {
            var rows = games
                .Select(game => (Game: game, Profile: profiles.FirstOrDefault(p => game.ExePath is { } exe
                    ? WinPathSame(p.ExePath, exe)
                    : IsInside(p.ExePath, game.InstallPath))))
                .Select(g => new GameRow(g.Game, g.Game.ExePath ?? g.Profile?.ExePath, g.Profile is not null))
                .ToList();
            var orphans = profiles
                .Where(p => !rows.Any(r => r.HasProfile && WinPathSame(r.ExePath!, p.ExePath)))
                .Select(p => new GameRow(null, p.ExePath, hasProfile: true));
            return [.. rows.Concat(orphans).OrderBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)];
        }

        private static string LauncherName(GameLauncher launcher) => launcher switch
        {
            GameLauncher.Steam => "Steam",
            GameLauncher.Epic => "Epic Games",
            GameLauncher.Gog => "GOG",
            GameLauncher.BattleNet => "Battle.net",
            GameLauncher.Ea => "EA app",
            GameLauncher.Ubisoft => "Ubisoft Connect",
            GameLauncher.Xbox => "Xbox app",
            _ => "Added by you",
        };
    }

    public sealed record PriorityChoice(string Label, GamePriority? Value)
    {
        public static IReadOnlyList<PriorityChoice> All { get; } =
        [
            new("Leave as Windows sets it", null),
            new("Normal", GamePriority.Normal),
            new("Above normal", GamePriority.AboveNormal),
            new("High", GamePriority.High),
        ];
    }
}

/// <summary>
/// A pick-one choice in a profile (the power plan): "No change", which leaves it as it is while the game runs, or one
/// of its options. Shown as a segmented choice, like its row on its own page.
/// </summary>
public sealed class ProfileChoice : ObservableObject
{
    /// <param name="optionIds">The options a profile can hold on this PC, in any order.</param>
    public ProfileChoice(ChoiceGroup choice, IReadOnlyList<string> optionIds)
    {
        Name = choice.Name;
        Options =
        [
            new(this, null, "No change"),
            .. choice.Options.Where(o => optionIds.Contains(o.TweakId)).Select(o => new ProfileChoiceOption(this, o.TweakId, o.Label)),
        ];
        Options[0].IsSelected = true;
    }

    /// <summary>The choice's name, e.g. "Power plan".</summary>
    public string Name { get; }

    /// <summary>"No change", then each option, as the segments show them.</summary>
    public IReadOnlyList<ProfileChoiceOption> Options { get; }

    /// <summary>The option the profile holds, or null for "No change".</summary>
    public string? ChosenTweakId => Options.Single(o => o.IsSelected).TweakId;

    public void Choose(ProfileChoiceOption chosen)
    {
        foreach (var option in Options)
            option.IsSelected = option == chosen;
    }

    /// <summary>Selects the option a saved profile holds, or "No change" when it holds none.</summary>
    public void Show(IReadOnlyList<string> tweakIds) =>
        Choose(Options.Skip(1).FirstOrDefault(o => tweakIds.Contains(o.TweakId!)) ?? Options[0]);
}

/// <summary>One segment of a <see cref="ProfileChoice"/>.</summary>
public sealed class ProfileChoiceOption(ProfileChoice choice, string? tweakId, string label) : ObservableObject
{
    private bool _isSelected;

    /// <summary>The option's tweak, or null for "No change".</summary>
    public string? TweakId { get; } = tweakId;

    public string Label { get; } = label;

    /// <summary>The one the profile holds; the segment shows it in the button wave.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        internal set => Set(ref _isSelected, value);
    }

    public void Choose() => choice.Choose(this);
}

/// <summary>A background program the profile closes while the game runs, shown by name with its path under it.</summary>
public sealed class AppToClose(string path)
{
    /// <summary>The program's .exe, as the profile stores it.</summary>
    public string Path { get; } = path;

    /// <summary>The program's own description ("Discord"), else its file name.</summary>
    public string Name { get; } = ProfilesPageViewModel.AppName(path);
}

/// <summary>One upload cap the editor offers, such as 1 Mbit/s, the most the capped app may send while the game runs.</summary>
public sealed record UploadRateChoice(ulong BitsPerSecond)
{
    /// <summary>The caps offered: enough to keep a backup trickling, without filling a typical home upload.</summary>
    public static IReadOnlyList<UploadRateChoice> All { get; } =
        [.. new ulong[] { 500_000, 1_000_000, 2_000_000, 5_000_000, 10_000_000, 20_000_000 }.Select(bits => new UploadRateChoice(bits))];

    /// <summary>1 Mbit/s, the cap a new one starts at.</summary>
    public static UploadRateChoice Default { get; } = All[1];

    /// <summary>"1 Mbit/s", as the list shows it.</summary>
    public string Label => UploadCap.Describe(BitsPerSecond);
}

/// <summary>One instant tweak the profile can include.</summary>
public sealed class ProfileTweakChoice(string id, string name, string whatItDoes) : ObservableObject
{
    private bool _isChecked;

    public string Id { get; } = id;
    public string Name { get; } = name;
    public string WhatItDoes { get; } = whatItDoes;

    public bool IsChecked
    {
        get => _isChecked;
        set => Set(ref _isChecked, value);
    }
}
