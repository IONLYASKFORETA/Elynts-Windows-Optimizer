using System.IO.Pipes;
using Elynt.App.ViewModels;
using Elynt.Core;
using Elynt.Core.Ipc;
using Elynt.Core.Journal;
using Elynt.Core.Profiles;
using Elynt.Core.Tests;
using Elynt.Core.Tests.Profiles;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>
/// The Per-game profiles page against the screenshot tour's made-up PC, served over a real pipe as the app sees it: the
/// games found, the "Find a game" box, and the profile editor the detail pane shows for the selected game.
/// </summary>
public sealed class ProfilesPageTests : IAsyncLifetime
{
    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly DirectoryInfo _scratch = Directory.CreateTempSubdirectory("elynt-profiles-page-");
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _servers = [];
    private Task _server = Task.CompletedTask;
    private EnginePipeClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        var engine = SamplePc.NewEngine(_scratch.FullName);
        var server = new EnginePipeServer(
            () => new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous),
            _ => engine,
            new FakeAdministratorCheck());
        _server = server.RunAsync(_stop.Token);
        _client = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _stop.CancelAsync();
        await _server;
        await Task.WhenAll(_servers);
        _scratch.Delete(recursive: true);
    }

    /// <summary>The page as the window opens it.</summary>
    private async Task<ProfilesPageViewModel> OpenAsync(CancellationToken cancellation)
    {
        var page = new ProfilesPageViewModel(() => _client);
        await page.LoadAsync().WaitAsync(cancellation);
        return page;
    }

    [Fact(Timeout = 10_000)]
    public async Task The_page_lists_every_game_found_with_its_launcher_its_anti_cheat_and_whether_it_has_a_profile()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [
                ("Counter-Strike 2", "Steam · FACEIT", false),
                ("Fortnite", "Epic Games · Easy Anti-Cheat", true),
                ("The Witcher 3: Wild Hunt", "GOG", true),
                ("VALORANT", "Added by you · Riot Vanguard", false),
            ],
            page.Games.Select(g => (g.Name, g.Detail, g.HasProfile)));
    }

    [Fact(Timeout = 10_000)]
    public async Task Find_a_game_shows_only_the_games_that_match_what_was_typed_and_says_how_many()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);
        var everything = (page.Shown.Count, page.ResultCount);

        page.Filter = "WIT";
        var witcher = string.Join(", ", page.Shown.Select(g => g.Name));
        var one = page.ResultCount;
        page.Filter = "steam";
        var steam = page.Shown.Select(g => g.Name).ToList();
        page.Filter = "halo ";

        Assert.Equal((4, "4 games"), everything);
        Assert.Equal(("The Witcher 3: Wild Hunt", "1 game"), (witcher, one));
        Assert.Equal(["Counter-Strike 2"], steam);
        Assert.Equal((0, "No games match \"halo\"."), (page.Shown.Count, page.ResultCount));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_power_plan_is_one_pick_one_choice_and_the_profile_keeps_only_the_plan_chosen()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);
        page.SelectedGame = page.Games.Single(g => g.Name == "Fortnite");
        var plan = Assert.Single(page.Choices);
        var shown = (plan.Name, Labels: string.Join(" / ", plan.Options.Select(o => o.Label)), Selected: Selected(plan));

        plan.Options.Single(o => o.Label == "No change").Choose();
        plan.Options.Single(o => o.Label == "Ultimate").Choose();
        var chosen = Selected(plan);
        await page.SaveAsync().WaitAsync(TestContext.Current.CancellationToken);

        // The sample PC's Fortnite profile holds High performance and Game Mode.
        Assert.Equal(("Power plan", "No change / High performance / Ultimate", "High performance"), shown);
        Assert.Equal("Ultimate", chosen);
        Assert.Equal(["Keep Game Mode on", "Wi-Fi power saving: Maximum Performance"], page.Tweaks.Select(t => t.Name));
        var saved = await FortniteProfileAsync();
        Assert.Equal(["gaming.ultimate-performance-plan", "gaming.game-mode-on"], saved.TweakIds);

        static string Selected(ProfileChoice choice) => string.Join(", ", choice.Options.Where(o => o.IsSelected).Select(o => o.Label));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_gentler_options_show_as_the_profile_holds_them_and_save_as_ticked()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);
        page.SelectedGame = page.Games.Single(g => g.Name == "Fortnite");
        // The sample PC's Fortnite profile lowers background apps and keeps the game out of Efficiency mode.
        var shown = (page.LowerBackgroundPriority, page.KeepOutOfEfficiencyMode);

        page.KeepOutOfEfficiencyMode = false;
        await page.SaveAsync().WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal((true, true), shown);
        var saved = await FortniteProfileAsync();
        Assert.Equal((true, false), (saved.LowerBackgroundPriority, saved.KeepOutOfEfficiencyMode));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_sample_PC_s_single_CCD_7800X3D_offers_no_core_choice()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);
        page.SelectedGame = page.Games.Single(g => g.Name == "Fortnite");

        Assert.False(page.HasCoreOption);
    }

    [Theory(Timeout = 10_000)]
    [InlineData(HardwareTraits.AmdCpu | HardwareTraits.DualCcdX3dCpu, 96, 32, 0, 0, CoreChoice.VCache,
        "Keep the game on the V-Cache cores")]
    [InlineData(HardwareTraits.IntelCpu, 30, 30, 1, 0, CoreChoice.PCores,
        "Keep the game on the P-cores (possible placebo)")]
    public async Task A_processor_with_a_core_choice_offers_it_with_its_own_words_and_the_profile_keeps_it(
        HardwareTraits cpu, int firstL3, int secondL3, int firstClass, int secondClass, CoreChoice choice, string label)
    {
        var cancellation = TestContext.Current.CancellationToken;
        const string Game = @"C:\Games\Valorant\VALORANT.exe";
        var engine = new Engine(
            Catalogue.Default,
            new SystemAdapters(new FakeRegistry(), new FakeSystemInfo { Hardware = cpu | HardwareTraits.NvidiaGpu }, Games: new FakeGameSources().File(Game))
            {
                CpuSets = new FakeCpuSets
                {
                    Sets = [.. Enumerable.Range(0, 8).Select(i => i < 4 ? new CpuSet(256 + i, firstClass, firstL3 << 20) : new CpuSet(256 + i, secondClass, secondL3 << 20))],
                },
            },
            new ChangeJournal(new InMemoryJournalStore()),
            "S-1-5-21-test");
        Assert.True(engine.AddGame(Game).Succeeded);
        await using var client = await ServeAsync(engine, cancellation);
        var page = new ProfilesPageViewModel(() => client);
        await page.LoadAsync().WaitAsync(cancellation);

        var shown = (page.HasCoreOption, page.CoreOptionLabel);
        page.KeepOnCores = true;
        await page.SaveAsync().WaitAsync(cancellation);

        Assert.Equal((true, label), shown);
        Assert.Equal(choice, Assert.Single(await client.ListProfilesAsync(cancellation)).Cores);
    }

    /// <summary>The sample PC's Fortnite profile as saved; The Witcher 3 has one too, made for its on-off test.</summary>
    private async Task<GameProfile> FortniteProfileAsync() =>
        Assert.Single(await _client.ListProfilesAsync(TestContext.Current.CancellationToken), p => p.ExePath.EndsWith("FortniteLauncher.exe", StringComparison.Ordinal));

    /// <summary>Serves another made-up PC's Engine over its own pipe, until the test ends.</summary>
    private async Task<EnginePipeClient> ServeAsync(Engine engine, CancellationToken cancellation)
    {
        var name = $"elynt-test-{Guid.NewGuid():N}";
        var server = new EnginePipeServer(
            () => new NamedPipeServerStream(name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous),
            _ => engine,
            new FakeAdministratorCheck());
        _servers.Add(server.RunAsync(_stop.Token));
        return await EnginePipeClient.ConnectAsync(name, cancellation: cancellation);
    }

    [Fact(Timeout = 10_000)]
    public async Task Background_apps_to_close_show_by_name_with_their_path_and_each_comes_off_on_its_own()
    {
        const string Discord = @"C:\Users\aden\AppData\Local\Discord\app-1.0.9170\Discord.exe";
        const string Steam = @"C:\Program Files (x86)\Steam\steam.exe";
        var page = await OpenAsync(TestContext.Current.CancellationToken);
        page.SelectedGame = page.Games.Single(g => g.Name == "Fortnite");
        // The made-up PC has no such files, so no file description either: each shows by its file name.
        var shown = string.Join(" | ", page.AppsToClose.Select(a => $"{a.Name}: {a.Path}"));

        page.RemoveApp(page.AppsToClose.Single(a => a.Name == "Discord"));
        await page.SaveAsync().WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal($"Discord: {Discord} | steam: {Steam}", shown);
        var saved = await FortniteProfileAsync();
        Assert.Equal([Steam], saved.AppsToClose);
    }

    private const string OneDrive = @"C:\Users\aden\AppData\Local\Microsoft\OneDrive\OneDrive.exe";

    [Fact(Timeout = 10_000)]
    public async Task The_upload_cap_shows_the_app_by_name_with_its_cap_and_a_new_cap_saves()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);
        page.SelectedGame = page.Games.Single(g => g.Name == "Fortnite");
        // The sample PC's Fortnite profile caps OneDrive at 1 Mbit/s. The made-up PC has no such file, so it shows by its file name.
        var shown = (page.HasUploadCap, page.UploadCapName, page.UploadCapSummary, page.UploadRate.Label);

        page.UploadRate = page.UploadRates.Single(r => r.Label == "5 Mbit/s");
        var summary = page.UploadCapSummary;
        await page.SaveAsync().WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal((true, "OneDrive", "Uploads capped to 1 Mbit/s while Fortnite runs", "1 Mbit/s"), shown);
        Assert.Equal("Uploads capped to 5 Mbit/s while Fortnite runs", summary);
        var saved = await FortniteProfileAsync();
        Assert.Equal(new UploadCap(OneDrive, 5_000_000), saved.UploadCap);
    }

    [Fact(Timeout = 10_000)]
    public async Task An_app_picked_for_the_upload_cap_takes_the_old_one_s_place_at_1_Mbit_s()
    {
        const string Dropbox = @"C:\Program Files (x86)\Dropbox\Client\Dropbox.exe";
        var page = await OpenAsync(TestContext.Current.CancellationToken);
        page.SelectedGame = page.Games.Single(g => g.Name == "VALORANT");
        page.PickUploadApp = () => Dropbox;
        var before = (page.HasUploadCap, page.UploadCapButton);

        page.CapUploads();
        await page.SaveAsync().WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal((false, "Cap an app's uploads…"), before);
        Assert.Equal(
            (true, "Dropbox", "Uploads capped to 1 Mbit/s while VALORANT runs", "Cap another app instead…"),
            (page.HasUploadCap, page.UploadCapName, page.UploadCapSummary, page.UploadCapButton));
        var saved = (await _client.ListProfilesAsync(TestContext.Current.CancellationToken)).Single(p => p.ExePath.EndsWith("VALORANT.exe"));
        Assert.Equal(new UploadCap(Dropbox, 1_000_000), saved.UploadCap);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_cross_on_the_upload_cap_takes_it_off_the_profile()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);
        page.SelectedGame = page.Games.Single(g => g.Name == "Fortnite");

        page.RemoveUploadCap();
        await page.SaveAsync().WaitAsync(TestContext.Current.CancellationToken);

        Assert.False(page.HasUploadCap);
        var saved = await FortniteProfileAsync();
        Assert.Null(saved.UploadCap);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_game_its_launcher_gave_no_exe_for_gets_a_profile_once_its_exe_is_chosen_from_its_folder()
    {
        const string Folder = @"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive";
        const string Cs2 = $@"{Folder}\game\bin\win64\cs2.exe";
        var page = await OpenAsync(TestContext.Current.CancellationToken);
        string? openedIn = null;
        page.PickGameExe = folder => (openedIn = folder) is not null ? Cs2 : null;
        page.SelectedGame = page.Games.Single(g => g.Name == "Counter-Strike 2");
        var before = (page.NeedsExe, page.CanEdit);

        page.ChooseExe();
        var after = (page.NeedsExe, page.CanEdit, page.ExePath);
        await page.SaveAsync().WaitAsync(TestContext.Current.CancellationToken);

        Assert.Equal((true, false), before);
        Assert.Equal(Folder, openedIn);
        Assert.Equal((false, true, Cs2), after);
        Assert.Equal("Saved the profile for Counter-Strike 2.", page.Message);
        // The profile is the game's, on its row, not a row of its own.
        Assert.Equal(
            [("Counter-Strike 2", true), ("Fortnite", true), ("The Witcher 3: Wild Hunt", true), ("VALORANT", false)],
            page.Games.Select(g => (g.Name, g.HasProfile)));
        Assert.Equal(Cs2, page.Games[0].ExePath);
    }

    [Fact(Timeout = 10_000)]
    public async Task The_editor_shows_the_games_on_off_test_and_how_far_along_it_is()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);

        page.SelectedGame = page.Games.Single(g => g.Name == "The Witcher 3: Wild Hunt");

        // The sample PC's test is part-way: 2 sessions on and 3 off, 3 minutes each, so each side needs 20 minutes.
        var test = page.OnOffTest;
        Assert.NotNull(test);
        Assert.Equal(
            ("Testing: Use the Ultimate Performance power plan", "5 of about 15 play sessions so far", "On in 2, off in 3", 1 / 3.0),
            (test.Title, test.Progress, test.Sides, test.Fraction));
        page.SelectedGame = page.Games.Single(g => g.Name == "Fortnite");
        Assert.Null(page.OnOffTest);
    }

    [Fact(Timeout = 10_000)]
    public async Task Stop_ends_the_test_and_says_the_change_is_back_as_the_user_had_it()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);
        page.SelectedGame = page.Games.Single(g => g.Name == "The Witcher 3: Wild Hunt");

        await page.StopOnOffTestAsync().WaitAsync(TestContext.Current.CancellationToken);

        Assert.Null(page.OnOffTest);
        Assert.Equal(
            "Stopped the on-off test of Use the Ultimate Performance power plan in The Witcher 3: Wild Hunt. It's off again, as you had it.",
            page.Message);
        Assert.Equal("The Witcher 3: Wild Hunt", page.SelectedGame?.Name);
    }

    [Fact(Timeout = 10_000)]
    public async Task An_exe_from_outside_the_games_folder_is_refused_and_still_asked_for()
    {
        var page = await OpenAsync(TestContext.Current.CancellationToken);
        page.PickGameExe = _ => @"C:\Riot Games\VALORANT\live\VALORANT.exe";
        page.SelectedGame = page.Games.Single(g => g.Name == "Counter-Strike 2");

        page.ChooseExe();

        Assert.True(page.NeedsExe);
        Assert.Equal(
            @"VALORANT.exe isn't in Counter-Strike 2's folder (C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive). Choose the .exe inside it that starts the game.",
            page.Message);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_profile_whose_game_is_no_longer_found_is_still_listed_so_it_can_be_edited_or_deleted()
    {
        const string Gone = @"D:\Games\Old Game\oldgame.exe";
        Assert.True((await _client.SaveProfileAsync(new(Gone), TestContext.Current.CancellationToken)).Succeeded);

        var page = await OpenAsync(TestContext.Current.CancellationToken);
        var row = page.Games.Single(g => g.ExePath == Gone);

        Assert.Equal(("oldgame", "Not in your games any more", true), (row.Name, row.Detail, row.HasProfile));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_PC_checks_fix_opens_the_games_profile_with_the_program_to_close_or_cap_and_saves_nothing_itself()
    {
        const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";
        const string OneDrive = @"C:\Users\aden\AppData\Local\Microsoft\OneDrive\OneDrive.exe";
        var ct = TestContext.Current.CancellationToken;
        var page = new ProfilesPageViewModel(() => _client);
        // Opening the page starts loading it; the fix's own load, started after, is the one that shows.
        var opening = page.LoadAsync();

        await page.ShowFixAsync(Valorant, OneDrive, capUploads: false).WaitAsync(ct);
        await opening.WaitAsync(ct);
        var closing = (page.SelectedGame?.Name, string.Join("; ", page.AppsToClose.Select(a => a.Path)), page.HasUploadCap, page.Message);
        await page.ShowFixAsync(Valorant, OneDrive, capUploads: true).WaitAsync(ct);
        var capping = (page.SelectedGame?.Name, page.AppsToClose.Count, page.UploadCapApp, page.Message);

        Assert.Equal(
            ("VALORANT", OneDrive, false, "OneDrive is on the list of apps to close while VALORANT runs. Press Save to keep it."),
            closing);
        Assert.Equal(
            ("VALORANT", 0, OneDrive, "OneDrive's uploads are capped while VALORANT runs. Pick the speed, then press Save to keep it."),
            capping);
        Assert.DoesNotContain(await _client.ListProfilesAsync(ct), p => p.ExePath == Valorant);
    }
}
