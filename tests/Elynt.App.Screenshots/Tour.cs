using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Elynt.App.Tests;
using Elynt.App.Theme;
using Elynt.App.ViewModels;
using Elynt.Core.Checks;
using Elynt.Core.Cleanup;
using Elynt.Core.Repair;
using Elynt.Core.Search;
using Elynt.Core.Setup;
using Elynt.Core.Tests;
using Elynt.Core.Tuning;
using Elynt.Core.Tweaks;

namespace Elynt.App.Screenshots;

/// <summary>Walks every page of the window at a few sizes, saving what each one looks like.</summary>
internal static partial class Tour
{
    private static readonly (string Name, double Width, double Height)[] Sizes =
    [
        ("default", 1600, 1000), // the size the window opens at, where the screen has room
        ("smallest", 900, 520), // its minimum size
        ("wide", 2560, 1400), // a 1440p screen, maximised (larger than CI's screen: see AllowLargerThanScreen)
    ];

    /// <param name="administrators">The sample service's answer about whoever connects, switched for the refused shots.</param>
    /// <param name="service">The sample service, stopped for the shots of a service the window can't reach.</param>
    /// <param name="setup">What the window finds when it checks the service, switched to not installed for the first-run shots.</param>
    /// <param name="repair">The sample PC's repair tools, one of which the tour holds part-way for the mid-job shots.</param>
    public static async Task RunAsync(
        Application app, string output, FakeAdministratorCheck administrators, SampleService service, FakeServiceSetup setup,
        FakeRepairSystem repair)
    {
        await WaitUntilAsync(() => app.MainWindow is MainWindow { IsLoaded: true }, TimeSpan.FromSeconds(30), () => "the window to open");
        var window = (MainWindow)app.MainWindow;
        (window.Left, window.Top) = (0, 0);
        AllowLargerThanScreen(window);
        var model = (MainViewModel)window.DataContext;
        await WaitUntilAsync(() => model.IsConnected, TimeSpan.FromSeconds(30), () => $"the window to connect (status: {model.Status})");
        await FillListsAsync(model);

        Console.WriteLine($"Opened at {window.Width}x{window.Height} on a {SystemParameters.WorkArea.Width}x{SystemParameters.WorkArea.Height} work area, theme {Application.Current.ThemeMode.Value}");

        // There is one theme, so one pass per size.
        foreach (var size in Sizes)
        {
            window.Width = size.Width;
            window.Height = size.Height;
            await SettleAsync();
            Console.WriteLine($"{size.Name}: {window.ActualWidth}x{window.ActualHeight}, sidebar {(window.IsCompact ? "folded to icons" : "full")}");
            if (window.ActualWidth < size.Width || window.ActualHeight < size.Height)
                throw new InvalidOperationException($"The window didn't reach {size.Width}x{size.Height}, so these wouldn't be {size.Name} shots.");
            var folder = Path.Combine(output, size.Name);
            Directory.CreateDirectory(folder);
            // Real screen pixels too (title bar, backdrop, leftover drawing), once per page.
            await ShootPagesAsync(window, model, folder, screen: size.Name == "default");
            await ShootSearchAsync(window, model, folder);
        }

        await CheckWorthALookOpensItsRowAsync(window, model, Path.Combine(output, Sizes[0].Name));
        await CheckBiosGuideFixOpensItsGuideAsync(window, model, Path.Combine(output, Sizes[0].Name));
        await CheckCloseInProfileFixOpensTheProfileAsync(window, model, Path.Combine(output, Sizes[0].Name));
        await ShootDriversCheckedAsync(window, model, output);
        await ShootConfirmationAsync(window, model, output);
        await CheckWaveHoldsStillAsync(window, model);
        await ShootMidJobAsync(window, model, repair, output);
        // The window without its service. Each leaves the service set up and running for the refused step to reconnect to.
        await ShootFirstRunAsync(window, model, setup, output);
        await ShootUnreachableAsync(window, model, service, output);
        // Last: the window has nothing else to show once refused.
        await ShootRefusedAsync(window, model, administrators, output);
        window.Close();
    }

    /// <summary>
    /// The first run: the service isn't installed yet, so the status page offers "Set up the service" in place of every
    /// page, here Home, where the app opens. Windows isn't asked anything until the button is pressed. Shot at every size.
    /// </summary>
    private static async Task ShootFirstRunAsync(MainWindow window, MainViewModel model, FakeServiceSetup setup, string output)
    {
        model.SelectedPage = MainViewModel.Home;
        setup.State = ServiceSetupState.NotInstalled;
        await model.ConnectAsync();
        if (model.Connection.Status != ConnectionStatus.FirstRun || !model.ShowsConnectionStatus || setup.Asked > 0)
            throw new InvalidOperationException($"The first run didn't offer to set up the service (status: {model.Status}).");
        await ShootEverySizeAsync(window, output, "service-first-run");
        setup.State = ServiceSetupState.Ready;
    }

    /// <summary>
    /// The service stopped: the window tries to connect, as Retry does, and the status page says it can't reach the
    /// service, with Retry, in place of every page, here Gaming, a tweak page. Shot at every size.
    /// </summary>
    private static async Task ShootUnreachableAsync(MainWindow window, MainViewModel model, SampleService service, string output)
    {
        model.SelectedPage = Sections.Gaming;
        await service.StopAsync(TimeSpan.FromSeconds(10));
        await model.ConnectAsync();
        if (model.Connection.Status != ConnectionStatus.Unreachable || !model.ShowsConnectionStatus || model.HasDetail)
            throw new InvalidOperationException($"The window didn't say it can't reach the stopped service (status: {model.Status}).");
        await ShootEverySizeAsync(window, output, "service-unreachable");
        service.Start();
    }

    /// <summary>The window as it is now at every size, under one name in each size's folder.</summary>
    private static async Task ShootEverySizeAsync(MainWindow window, string output, string name)
    {
        foreach (var size in Sizes)
        {
            (window.Width, window.Height) = (size.Width, size.Height);
            await SettleAsync();
            Shoot(window, Path.Combine(output, size.Name), name, screen: size.Name == "default");
        }
    }

    /// <summary>
    /// A long job part-way, at every size: system file repair held half way through SFC, really running over the
    /// long-job connection, so Repair draws its step and bar and the sidebar its orange dot; then Home, with the dot on
    /// Repair. Released and finished straight after, since a held job keeps every later long job waiting.
    /// </summary>
    private static async Task ShootMidJobAsync(MainWindow window, MainViewModel model, FakeRepairSystem repair, string output)
    {
        repair.Hold("sfc.exe", "Verification 45% complete.");
        model.SelectedPage = Sections.Repair;
        var tool = model.RepairTools.Single(t => t.View.Id == RepairToolIds.SystemFiles);
        model.SelectedRepairTool = tool;
        var running = model.RunRepairAsync(tool, tool.View.Id, confirmed: false);
        await WaitUntilAsync(() => model.Jobs.TaskbarState == TaskbarState.Normal, TimeSpan.FromSeconds(30),
            () => $"system file repair to get part-way ({tool.StepText})");
        foreach (var size in Sizes)
        {
            (window.Width, window.Height) = (size.Width, size.Height);
            foreach (var page in new[] { Sections.Repair, MainViewModel.Home })
            {
                model.SelectedPage = page;
                await SettleAsync();
                Shoot(window, Path.Combine(output, size.Name), $"mid-job-{Slug(page)}", screen: size.Name == "default");
            }
        }
        repair.Release();
        await running;
        if (model.Jobs.Running.Count > 0 || tool.Result is not { Succeeded: true })
            throw new InvalidOperationException($"System file repair didn't finish, or its dot stayed ({tool.Result?.Summary}).");
        tool.Result = null;
        tool.Output.Clear();
    }

    /// <summary>
    /// The window as a standard account sees it: it reconnects, as Retry does, the service refuses the account, and
    /// the window shows why in place of the sections. Shot at every size.
    /// </summary>
    private static async Task ShootRefusedAsync(MainWindow window, MainViewModel model, FakeAdministratorCheck administrators, string output)
    {
        administrators.ConnectingAccountIsAdministrator = false;
        await model.ConnectAsync();
        if (!model.IsRefused)
            throw new InvalidOperationException($"The service didn't refuse a standard account (status: {model.Status}).");
        foreach (var size in Sizes)
        {
            (window.Width, window.Height) = (size.Width, size.Height);
            await SettleAsync();
            Shoot(window, Path.Combine(output, size.Name), "refused-standard-account", screen: size.Name == "default");
        }
    }

    private static async Task ShootPagesAsync(MainWindow window, MainViewModel model, string folder, bool screen)
    {
        for (var i = 0; i < model.Pages.Count; i++)
        {
            var page = model.Pages[i];
            model.SelectedPage = page;
            await SettleAsync();
            await ShowEveryStateAsync(model, page);
            var name = $"{i + 1:00}-{Slug(page)}";
            Shoot(window, folder, name, screen);
            await ShootTabsAndFoldsAsync(window, folder, name);

            // The detail pane at its fullest: the tweak, then the repair tool, with the most to say.
            if (model.HasSelection && model.Tweaks.Count > 1)
            {
                model.SelectedTweak = model.Tweaks.MaxBy(DetailLength);
                await SettleAsync();
                Shoot(window, folder, $"{name}-fullest-tweak", screen);
            }
            // A tweak for each reason a switch is locked (already set on this PC, can't be undone), so the detail pane
            // draws each label too.
            foreach (var locked in model.IsTweakPage ? model.Tweaks.Where(t => t.IsLocked).DistinctBy(t => t.LockText).ToList() : [])
            {
                model.SelectedTweak = locked;
                await SettleAsync();
                Shoot(window, folder, $"{name}-locked-{Slug(locked.LockText!)}", screen);
            }
            // A pick-one row (the power plan, the update delay), so the detail pane draws its segmented choice too.
            if (model.IsTweakPage && model.Tweaks.FirstOrDefault(t => t.IsChoice) is { } choice)
            {
                model.SelectedTweak = choice;
                await SettleAsync();
                Shoot(window, folder, $"{name}-pick-one", screen);
            }
            // A tweak blocked until the user does something by hand (Defender while Tamper Protection is on), so the
            // detail pane draws the numbered steps and the link to a repair tool.
            if (model.IsTweakPage && model.Tweaks.FirstOrDefault(t => t.HasBlockSteps) is { } blocked)
            {
                model.SelectedTweak = blocked;
                await SettleAsync();
                Shoot(window, folder, $"{name}-blocked", screen);
            }
            // A graphics driver setting set for one game, under its per-game tweak in the driver's group, so the list and
            // the detail pane draw the driver labels ("Next time the game starts") too.
            if (model.IsTweakPage && model.Tweaks.FirstOrDefault(t => t.Lists(SamplePc.NvidiaForFortnite)) is { } driverSetting)
            {
                model.SelectedTweak = driverSetting;
                await SettleAsync();
                Shoot(window, folder, $"{name}-graphics-driver-for-a-game", screen);
            }
            // A tweak measured before and after in the sample PC's games, so the detail pane draws "On this PC" too.
            if (page == Sections.Gaming)
            {
                model.SelectedTweak = model.Tweaks.FirstOrDefault(t => t.HasResults)
                    ?? throw new InvalidOperationException("No Gaming tweak has a result on this PC.");
                await SettleAsync();
                Shoot(window, folder, $"{name}-on-this-pc", screen);

                // The OneDrive cap, so the list scrolls to the Network group with its notes, and the row and the detail
                // pane draw "When OneDrive restarts".
                model.SelectedTweak = model.Tweaks.FirstOrDefault(t => t.Lists(NetworkTweaks.OneDriveBandwidthCap.Id))
                    ?? throw new InvalidOperationException("Gaming has no OneDrive cap on the sample PC.");
                await SettleAsync();
                Shoot(window, folder, $"{name}-network", screen);
            }
            // A game its launcher gave no .exe for (Steam), so the editor draws its "Choose its .exe…" state too.
            if (model.HasGameSelection)
            {
                model.Profiles.SelectedGame = model.Profiles.Games.FirstOrDefault(g => g.ExePath is null)
                    ?? throw new InvalidOperationException("The sample PC has no game without an .exe.");
                await SettleAsync();
                Shoot(window, folder, $"{name}-game-without-exe", screen);

                // The game with an on-off test part-way, so the editor draws its progress and Stop.
                foreach (var game in model.Profiles.Games)
                {
                    model.Profiles.SelectedGame = game;
                    if (model.Profiles.HasOnOffTest)
                        break;
                }
                if (!model.Profiles.HasOnOffTest)
                    throw new InvalidOperationException("No game on the sample PC has an on-off test.");
                await SettleAsync();
                Shoot(window, folder, $"{name}-on-off-test", screen);
            }
            // The game being played, so the report draws its live readout at the top, mid-game, with its connection
            // check and the download using the connection now. A game that's played keeps the window out of its way: it
            // must never be set to stay on top.
            if (model.HasResultSelection)
            {
                await model.Results.SelectAsync(model.Results.Games.FirstOrDefault(g => g.Playing)
                    ?? throw new InvalidOperationException("The sample PC has no game being played."));
                await WaitUntilAsync(() => model.Results.Live is { HasFrames: true, HasConnection: true, HasTransfers: true }, TimeSpan.FromSeconds(30),
                    () => "the live readout of the game being played, with its connection check and what is using the connection");
                if (window.Topmost)
                    throw new InvalidOperationException("The window is set to stay on top, so it would sit over the game being played.");
                await SettleAsync();
                Shoot(window, folder, $"{name}-playing-now", screen);
            }
            // A game whose newest session couldn't be measured, so the report draws why under its "Not enough play yet"
            // (and a connection that spikes at the server, and the upload that used it); one a change made worse, played
            // through a Valve relay that doesn't answer ping; and one an update started again, played offline with no
            // connection check, so every verdict pill draws in the report too.
            if (model.HasResultSelection)
            {
                await model.Results.SelectAsync(model.Results.Games.FirstOrDefault(g => g.LastFailed)
                    ?? throw new InvalidOperationException("The sample PC has no game whose newest session failed."));
                if (model.Results.Report is not { HasTransfers: true })
                    throw new InvalidOperationException("The failed game's report names nothing else that used the connection.");
                await SettleAsync();
                Shoot(window, folder, $"{name}-failed-session", screen);
                await model.Results.SelectAsync(model.Results.Games.FirstOrDefault(g => g.Pill?.Look == PillLook.Worse)
                    ?? throw new InvalidOperationException("The sample PC has no game a change made worse."));
                if (model.Results.Report?.Connection?.HasFootnote != true)
                    throw new InvalidOperationException("The worse game's report has no connection fall-back to draw.");
                if (model.Results.Report is not { HasThrottling: true, HasSensors: true })
                    throw new InvalidOperationException("The worse game's report has no throttling note or temperatures and clocks to draw.");
                await SettleAsync();
                Shoot(window, folder, $"{name}-worse", screen);
                await model.Results.SelectAsync(model.Results.Games.FirstOrDefault(g => g.Pill == VerdictPill.StartedAgain)
                    ?? throw new InvalidOperationException("The sample PC has no game an update started again."));
                await SettleAsync();
                Shoot(window, folder, $"{name}-started-again", screen);

                // The game with an on-off test part-way, so the report draws the test's progress.
                foreach (var game in model.Results.Games.ToList())
                {
                    await model.Results.SelectAsync(game);
                    if (model.Results.Report is { HasOnOffTests: true })
                        break;
                }
                if (model.Results.Report is not { HasOnOffTests: true })
                    throw new InvalidOperationException("No game's report on the sample PC has an on-off test.");
                await SettleAsync();
                Shoot(window, folder, $"{name}-on-off-test", screen);
            }
            // The spot tests: the game being played has one part-way, its next step the owner's change and a restart,
            // with a run far off the others to run again; the game a change made worse has a finished one, with its
            // verdict and range bars; and "Start a spot test…" lists the changes to pick from, instant ones and one that
            // needs a restart. The hotkey is never pressed, so no run is timed and nothing is changed.
            if (model.HasResultSelection)
            {
                var spot = model.Results.Spot;
                await model.Results.SelectAsync(model.Results.Games.FirstOrDefault(g => g.Playing)
                    ?? throw new InvalidOperationException("The sample PC has no game being played."));
                if (spot.Test is not { Running: true, MakeTheChange: true } partWay || !partWay.Runs.Any(r => r.CanRunAgain))
                    throw new InvalidOperationException("The game being played has no spot test part-way, waiting for its change, with a run to run again.");
                await ShootSpotTestAsync(window, folder, $"{name}-spot-test-part-way", screen);
                await model.Results.SelectAsync(model.Results.Games.FirstOrDefault(g => g.Pill?.Look == PillLook.Worse)
                    ?? throw new InvalidOperationException("The sample PC has no game a change made worse."));
                if (spot.Test is not { HasResult: true, HasRanges: true })
                    throw new InvalidOperationException("The worse game has no finished spot test with range bars.");
                await ShootSpotTestAsync(window, folder, $"{name}-spot-test-result", screen);
                await model.Results.SelectAsync(model.Results.Games.FirstOrDefault(g => g.Pill?.Look == PillLook.Better)
                    ?? throw new InvalidOperationException("The sample PC has no game a change made better."));
                await spot.PickAsync();
                if (!spot.Picking || !spot.Changes.Any(c => c.NeedsRestart) || !spot.Changes.Any(c => !c.NeedsRestart))
                    throw new InvalidOperationException($"Start a spot test… listed no instant change and one that needs a restart ({spot.Message}).");
                await ShootSpotTestAsync(window, folder, $"{name}-spot-test-pick", screen);
                spot.CancelPick();
            }
            // This PC, the first row on Results, so the pane draws its report: boot time and the background load, each
            // with its verdict, the changes compared, range bars and the last reading, and the starts left out of boot
            // time. Then the game selected before, as Results opens at the next size.
            if (model.HasResultSelection)
            {
                var selected = model.Results.SelectedGame;
                model.Results.SelectedThisPc = model.Results.ThisPcRows.FirstOrDefault()
                    ?? throw new InvalidOperationException("Results has no This PC row.");
                if (!model.HasThisPcSelection || model.Results.ThisPcReport is not
                    { HasLeftOut: true, BootTime: { HasRanges: true, HasLast: true }, BackgroundLoad: { HasRanges: true, HasLast: true } })
                    throw new InvalidOperationException("This PC's report has no range bars, last readings or starts left out to draw.");
                await SettleAsync();
                Shoot(window, folder, $"{name}-this-pc", screen);
                await model.Results.SelectAsync(selected);
            }
            // A dismissed finding and a check that can't tell, so the detail pane draws Show again and the plain state.
            if (model.HasCheckSelection)
            {
                foreach (var section in new[] { PcChecksPageViewModel.DismissedSection, PcChecksPageViewModel.CantTellSection })
                {
                    model.PcChecks.SelectedCheck = model.PcChecks.Checks.FirstOrDefault(c => c.Section == section)
                        ?? throw new InvalidOperationException($"The sample PC's PC checks have nothing under {section}.");
                    await SettleAsync();
                    Shoot(window, folder, $"{name}-{Slug(section)}", screen);
                }
                // The graphics card's finding, so the pane draws a BIOS guide fix, a row with a measured cost
                // (Resizable BAR on NVIDIA), so it draws the measured range and its source, a finding from the last game,
                // the last game's big transfer, so it draws a finding's other fix buttons, and the program that kept the
                // processor busy in it, with what else it read.
                foreach (var (shot, row) in new[]
                         {
                             ("bios-guide-fix", model.PcChecks.Checks.FirstOrDefault(c => c.IsFound && c.View.Fix.Kind == CheckFixKind.BiosGuide)),
                             ("measured-cost", model.PcChecks.Checks.FirstOrDefault(c => c.HasMeasuredCost)),
                             ("in-game-finding", model.PcChecks.Checks.FirstOrDefault(c => c.IsFound && c.View.CheckId == PlayChecks.GpuThrottling.Id)),
                             ("big-transfer", model.PcChecks.Checks.FirstOrDefault(c => c.IsFound && c.View.CheckId == PlayChecks.BigTransfers.Id && c.MoreFixes.Count > 0)),
                             ("background-program", model.PcChecks.Checks.FirstOrDefault(c => c.IsFound && c.View.CheckId == PlayChecks.BackgroundCpu.Id)),
                         })
                {
                    model.PcChecks.SelectedCheck = row ?? throw new InvalidOperationException($"The sample PC's PC checks have no row for {shot}.");
                    await SettleAsync();
                    Shoot(window, folder, $"{name}-{shot}", screen);
                }
                // Each test's card with its last result, so the pane draws its readings, its verdict and, for the bufferbloat
                // test, the router advice; the driver latency test, which the sample PC hasn't run, with "Not run yet".
                // Then tests at a step while they run, from their steps alone: the tour never runs a test (no Raw Input,
                // no kernel trace). Then a row again, so the next size takes the same shots.
                var latency = model.PcChecks.Tests.Single(test => test.Id == TestIds.DriverLatency);
                foreach (var test in model.PcChecks.Tests)
                {
                    if (!test.HasResult && test != latency)
                        throw new InvalidOperationException($"The sample PC hasn't run {test.Name}.");
                    model.PcChecks.SelectedTest = test;
                    await SettleAsync();
                    Shoot(window, folder, $"{name}-test-{test.Id}{(test.HasResult ? "" : "-not-run")}", screen);
                }
                // The driver latency test part-way through its minute, then with the sample PC's trace on its card, so the
                // pane draws the worst driver's times and the advice past 1 ms. Then not run again, as Home lists it.
                if (latency.HasResult)
                    throw new InvalidOperationException("The sample PC has run the driver latency test, so nothing shows it not run.");
                model.PcChecks.SelectedTest = latency;
                latency.Begin();
                latency.Report(new TestProgress(TestIds.DriverLatency, "Timing each driver. Use the PC as usual, but don't start a game", 37, 23 / 60.0));
                await SettleAsync();
                Shoot(window, folder, $"{name}-test-running-{TestIds.DriverLatency}", screen);
                latency.Finish(CheckTestCards.Words(SamplePc.DriverLatencyTested));
                await SettleAsync();
                Shoot(window, folder, $"{name}-test-{TestIds.DriverLatency}", screen);
                latency.Forget();
                // The mouse polling test counting down its circles.
                var mouse = model.PcChecks.Tests.Single(test => test.Id == TestIds.MousePolling);
                var lastMouse = mouse.Result!;
                model.PcChecks.SelectedTest = mouse;
                mouse.Begin();
                mouse.Report(new TestProgress(TestIds.MousePolling, "Move your mouse in circles", 1, 0.5) { UserActs = true });
                await SettleAsync();
                Shoot(window, folder, $"{name}-test-running-{TestIds.MousePolling}", screen);
                mouse.Finish(lastMouse);
                var bufferbloat = model.PcChecks.Tests.Single(test => test.Id == TestIds.Bufferbloat);
                model.PcChecks.SelectedTest = bufferbloat;
                var last = bufferbloat.Result!;
                bufferbloat.Begin();
                bufferbloat.Report(new TestProgress(TestIds.Bufferbloat, "Run a speed test now", 47, 0.3) { UserActs = true });
                await SettleAsync();
                Shoot(window, folder, $"{name}-test-running", screen);
                bufferbloat.Finish(last);
                model.PcChecks.SelectedCheck = model.PcChecks.Checks[0];
            }
            // Sliders moved off their defaults (never applied), so each draws its fill from its default point: the GPU's
            // core clock offset up from 0, a third of the way along; its clock cap down from its maximum; and a CPU limit
            // down from its stock value. Then back, so the next size takes the same shots.
            if (page == Sections.Overclocking)
            {
                var card = model.Gpu?.Gpus.FirstOrDefault() ?? throw new InvalidOperationException("The sample PC's GPU tuning didn't load.");
                var offset = card.Controls.Single(s => s.Id == GpuControls.CoreClockOffset);
                var cap = card.Controls.Single(s => s.Id == GpuControls.MaxClock);
                var moved = new List<(TuningSliderViewModel Slider, int Was)> { (offset, offset.Value), (cap, cap.Value) };
                offset.Value = offset.Default + 150;
                cap.Value = cap.Max - (cap.Max - cap.Min) / 4;
                if (model.Cpu?.Controls.FirstOrDefault(s => s.Default == s.Max && s.Max > s.Min) is { } limit)
                {
                    moved.Add((limit, limit.Value));
                    limit.Value = limit.Max - (limit.Max - limit.Min) / 3;
                }
                await SettleAsync();
                Shoot(window, folder, $"{name}-sliders-moved", screen);
                foreach (var (slider, was) in moved)
                    slider.Value = was;
            }
            // A clean part-way through, so the page draws its bar, from its steps alone: the tour never cleans (it would
            // empty the sample PC's list). Then scanned again, so the next size takes the same shots.
            if (model.IsCleanupPage)
            {
                if (!model.Cleanup.CanClean || model.Cleanup.CleanText == "Clean")
                    throw new InvalidOperationException($"Cleanup's scan ticked nothing to clean ({model.Cleanup.Status}).");
                var ticked = model.Cleanup.Categories.Where(c => c.IsTicked).ToList();
                var under = ticked[ticked.Count / 2];
                model.Cleanup.Begin(CleanupPhase.Cleaning);
                model.Cleanup.Report(new CleanupProgress(CleanupPhase.Cleaning, under.View.Id, under.Name, ticked.Count / 2 + 1, ticked.Count));
                await SettleAsync();
                Shoot(window, folder, $"{name}-cleaning", screen);
                model.Cleanup.End();
                await model.Cleanup.ScanAsync();
            }
            if (model.HasRepairSelection && model.RepairTools.Count > 1)
            {
                model.SelectedRepairTool = model.RepairTools.MaxBy(t => t.View.WhatItDoes.Length + t.View.ExactCommands.Sum(c => c.Length));
                await SettleAsync();
                Shoot(window, folder, $"{name}-fullest-repair-tool", screen);

                // System file repair part-way through SFC, so its row and the pane draw the step and the bar, beside a
                // tool that finished and one that failed, so the rows draw "Done" and "Failed". From their steps alone:
                // the tour never runs a tool. Then none has run again, so the next size takes the same shots.
                var running = model.RepairTools.Single(t => t.View.Id == RepairToolIds.SystemFiles);
                var others = model.RepairTools.Where(t => t != running && t.View.Available).Take(2).ToList();
                if (others.Count < 2)
                    throw new InvalidOperationException("The sample PC has too few repair tools to show one done and one failed.");
                foreach (var (tool, succeeded) in new[] { (others[0], true), (others[1], false) })
                {
                    tool.Start();
                    tool.Finish(new RepairResult(tool.View.Id, succeeded, succeeded ? "Done." : "Didn't finish.", false, null, null, ""));
                }
                model.SelectedRepairTool = running;
                running.Start();
                running.Report(new RepairProgress(running.View.Id, 2, 2, "SFC system file check", null, null));
                running.Report(new RepairProgress(running.View.Id, 2, 2, "SFC system file check", 45, "Verification 45% complete."));
                await SettleAsync();
                Shoot(window, folder, $"{name}-repair-running", screen);
                running.Finish(new RepairResult(running.View.Id, true, "Done.", false, null, null, ""));
                foreach (var tool in others.Append(running))
                {
                    tool.Result = null;
                    tool.Output.Clear();
                }
            }
        }
    }

    /// <summary>
    /// The sidebar's search: the results for a query and a query nothing matches, then a tweak (one in the folded
    /// possible-placebo group), a repair tool and an app, each opened from its result, which must show its page with
    /// that row selected. None of them is its page's first row, which the page selects by itself.
    /// </summary>
    private static async Task ShootSearchAsync(MainWindow window, MainViewModel model, string folder)
    {
        model.SelectedPage = MainViewModel.Home;
        // Tweaks, repair tools and apps all match.
        await SearchForAsync(model, "network");
        if (model.Search.Results.Select(r => r.Kind).Distinct().Count() < 3 || !model.Search.IsOpen)
            throw new InvalidOperationException($"Searching for \"network\" didn't show a tweak, a repair tool and an app ({model.Search.Message}).");
        Shoot(window, folder, "search-results", screen: false);

        await SearchForAsync(model, "zzqx");
        if (model.Search.Message is null)
            throw new InvalidOperationException("A search nothing matches didn't say so.");
        Shoot(window, folder, "search-nothing-matches", screen: false);

        foreach (var (query, kind) in new[]
                 {
                     ("core parking", SearchResultKind.Tweak),
                     ("Windows Security", SearchResultKind.RepairTool),
                     ("steam", SearchResultKind.App),
                 })
        {
            await SearchForAsync(model, query);
            var result = model.Search.Results.FirstOrDefault(r => r.Kind == kind)
                ?? throw new InvalidOperationException($"Searching for \"{query}\" found no {kind}.");
            model.Search.Choose(result);
            await SettleAsync();
            var rowSelected = kind switch
            {
                SearchResultKind.Tweak => model.SelectedTweak?.Lists(result.Id) == true,
                SearchResultKind.RepairTool => model.SelectedRepairTool?.View.Id == result.Id,
                _ => model.Catalogue.Selected?.View.Id == result.Id,
            };
            if (model.SelectedPage != result.Page || !rowSelected || model.Search.IsOpen)
                throw new InvalidOperationException(
                    $"Opening the search result {result.Name} showed {model.SelectedPage} without its row selected.");
            Shoot(window, folder, $"search-opened-{Slug(kind.ToString())}", screen: false);
        }
    }

    /// <summary>
    /// A Worth a look item's button must open its page with its row selected, as the search does. The tweak opened is
    /// one past the page's first row, which the page selects by itself.
    /// </summary>
    private static async Task CheckWorthALookOpensItsRowAsync(MainWindow window, MainViewModel model, string folder)
    {
        var size = Sizes[0];
        (window.Width, window.Height) = (size.Width, size.Height);
        model.SelectedPage = MainViewModel.Home;
        await SettleAsync();
        var items = model.HomePage.Worth.Items.Concat(model.HomePage.Worth.MoreTweaks).Where(i => i.Kind == WorthALookKind.Tweak).ToList();
        WorthALookItem? item = null;
        foreach (var candidate in items)
        {
            model.SelectedPage = candidate.Opens.Page;
            if (model.Tweaks.FirstOrDefault()?.Lists(candidate.Opens.RowId!) == false)
            {
                item = candidate;
                break;
            }
        }
        model.SelectedPage = MainViewModel.Home;
        await SettleAsync();
        if (item is null)
            throw new InvalidOperationException("Home's Worth a look has no tweak that isn't its page's first row.");

        await model.HomePage.OpenAsync(item);
        await SettleAsync();
        if (model.SelectedPage != item.Opens.Page || model.SelectedTweak?.Lists(item.Opens.RowId!) != true)
            throw new InvalidOperationException($"Worth a look's \"{item.Button}\" for {item.Title} showed {model.SelectedPage} without its row selected.");
        Shoot(window, folder, "home-worth-a-look-opened", screen: false);

        // A finding opens PC checks with its row selected: the last one, which the page doesn't select by itself.
        model.SelectedPage = MainViewModel.Home;
        await SettleAsync();
        var finding = model.HomePage.Worth.Items.LastOrDefault(i => i.Kind == WorthALookKind.Finding)
            ?? throw new InvalidOperationException("Home's Worth a look has no finding.");
        await model.HomePage.OpenAsync(finding);
        await SettleAsync();
        if (model.SelectedPage != MainViewModel.PcChecksPage || model.PcChecks.SelectedCheck?.Key != finding.Opens.RowId)
            throw new InvalidOperationException($"Worth a look's \"{finding.Button}\" for {finding.Title} showed {model.SelectedPage} without its row selected.");

        // A test not run yet (the driver latency test) opens PC checks with its card selected, so the pane offers to run it.
        model.SelectedPage = MainViewModel.Home;
        await SettleAsync();
        var notRun = model.HomePage.Worth.Items.FirstOrDefault(i => i.Kind == WorthALookKind.NotRun && i.Opens.Page == MainViewModel.PcChecksPage)
            ?? throw new InvalidOperationException("Home's Worth a look doesn't list a test not run yet.");
        await model.HomePage.OpenAsync(notRun);
        await SettleAsync();
        if (model.SelectedPage != MainViewModel.PcChecksPage || model.PcChecks.SelectedTest?.Key != notRun.Opens.RowId)
            throw new InvalidOperationException($"Worth a look's \"{notRun.Button}\" for {notRun.Title} showed {model.SelectedPage} without its card selected.");
        Shoot(window, folder, "home-test-not-run-opened", screen: false);
        model.PcChecks.SelectedCheck = model.PcChecks.Checks[0];
    }

    /// <summary>
    /// A graphics card finding's "Open the BIOS guide" must open Overclocking with its guide unfolded and in view,
    /// below the tuning panels.
    /// </summary>
    private static async Task CheckBiosGuideFixOpensItsGuideAsync(MainWindow window, MainViewModel model, string folder)
    {
        model.SelectedPage = MainViewModel.PcChecksPage;
        await SettleAsync();
        var finding = model.PcChecks.Checks.FirstOrDefault(c => c.ShowsFixOnRow && c.View.Fix.Kind == CheckFixKind.BiosGuide)
            ?? throw new InvalidOperationException("The sample PC's PC checks have no finding with a BIOS guide.");

        await model.PcChecks.FixAsync(finding);
        await SettleAsync();

        var guide = model.Bios?.Guides.FirstOrDefault(g => g.Id == finding.View.Fix.GuideId);
        if (model.SelectedPage != Sections.Overclocking || guide is not { IsExpanded: true })
            throw new InvalidOperationException($"\"{finding.FixButton}\" for {finding.Title} showed {model.SelectedPage} without its guide unfolded.");
        Shoot(window, folder, "pc-checks-bios-guide-opened", screen: false);
        guide.IsExpanded = false;
        await SettleAsync();
    }

    /// <summary>
    /// A big transfer's "Close it in VALORANT's profile" must open Per-game profiles with the game selected and the
    /// program on its list of apps to close, for the user to save. Nothing is saved, so the pages after stay the same.
    /// </summary>
    private static async Task CheckCloseInProfileFixOpensTheProfileAsync(MainWindow window, MainViewModel model, string folder)
    {
        model.SelectedPage = MainViewModel.PcChecksPage;
        await SettleAsync();
        var finding = model.PcChecks.Checks.FirstOrDefault(c => c.ShowsFixOnRow && c.View.Fix.Kind == CheckFixKind.CloseInProfile)
            ?? throw new InvalidOperationException("The sample PC's PC checks have no finding to close in a game's profile.");

        await model.PcChecks.FixAsync(finding);
        await SettleAsync();

        if (model.SelectedPage != MainViewModel.PerGameProfiles || model.Profiles.ExePath != finding.View.Fix.Game ||
            !model.Profiles.AppsToClose.Any(a => a.Path == finding.View.Fix.App))
            throw new InvalidOperationException($"\"{finding.FixButton}\" for {finding.Title} showed {model.SelectedPage} without the program on the game's list.");
        Shoot(window, folder, "pc-checks-close-in-profile-opened", screen: false);
    }

    /// <summary>
    /// Drivers once checked, at every size: the graphics card has a newer driver, so "Download and install" leads, and
    /// the chipset driver is the newest, so neither button does. After the page shots, which show both unchecked with
    /// Check leading; never installed.
    /// </summary>
    private static async Task ShootDriversCheckedAsync(MainWindow window, MainViewModel model, string output)
    {
        model.SelectedPage = Sections.Drivers;
        var drivers = model.Drivers ?? throw new InvalidOperationException("The Drivers page didn't load.");
        await drivers.CheckAllAsync();
        if (drivers.Gpus is not [{ InstallLeads: true }, { CheckLeads: false, InstallLeads: false }])
            throw new InvalidOperationException(
                $"Checking the sample PC's drivers didn't find a newer graphics driver and the newest chipset driver: {string.Join("; ", drivers.Gpus.Select(g => g.Message))}");
        foreach (var size in Sizes)
        {
            (window.Width, window.Height) = (size.Width, size.Height);
            await SettleAsync();
            Shoot(window, Path.Combine(output, size.Name), "drivers-checked", screen: size.Name == "default");
        }
    }

    private static async Task SearchForAsync(MainViewModel model, string query)
    {
        model.Search.Query = query;
        await SettleAsync();
    }

    /// <summary>
    /// Fills what the window only loads when asked: Apps' winget search and installed list, and a cleanup scan. Each
    /// is a list whose rows are never drawn otherwise.
    /// </summary>
    private static async Task FillListsAsync(MainViewModel model)
    {
        var apps = model.AppsManager ?? throw new InvalidOperationException("The Apps page has no winget manager.");
        apps.Query = SamplePc.AppSearch;
        await apps.SearchAsync();
        await apps.RefreshInstalledAsync();
        await model.Cleanup.ScanAsync();
        // The PC checks run by themselves once the window connects; Home's findings and the page wait for them.
        await WaitUntilAsync(() => model.PcChecks.HasChecked, TimeSpan.FromSeconds(30), () => $"the PC checks to run ({model.PcChecks.Message})");
    }

    /// <summary>Puts a page into the state with the most to draw, where it needs more than being opened.</summary>
    private static async Task ShowEveryStateAsync(MainViewModel model, string page)
    {
        switch (page)
        {
            case MainViewModel.Home:
                // Every kind of row Home draws: a proven tweak that is off, a check not yet run (the drivers), the fold
                // of other proven tweaks, and a restart waiting.
                var home = model.HomePage;
                if (!home.Worth.Items.Any(i => i.Kind == WorthALookKind.Tweak) || !home.Worth.Items.Any(i => i.Kind == WorthALookKind.NotRun) ||
                    !home.Worth.HasMoreTweaks)
                    throw new InvalidOperationException(
                        $"Home's Worth a look lacks a tweak, a check not yet run or the fold: {string.Join("; ", home.Worth.Items.Select(i => i.Title))}");
                if (!home.Waiting.Any(w => w.OffersRestart))
                    throw new InvalidOperationException("Home's WAITING has no restart, so \"Restart now…\" isn't drawn.");
                // The PC checks' findings: the third tile counts them, and each is listed first under Worth a look.
                if (!home.ShowsFindings || home.Worth.Items.FirstOrDefault()?.Kind != WorthALookKind.Finding)
                    throw new InvalidOperationException("Home shows no PC checks findings, so the findings tile and their rows aren't drawn.");
                // The newest result, which Results reads once the window connects, so its card is drawn too.
                await WaitUntilAsync(() => home.HasNewestResult, TimeSpan.FromSeconds(30), () => $"Home's newest result ({model.Results.Message})");
                await SettleAsync();
                break;
            case Sections.Apps:
                // Two apps ticked, so the install button says how many it installs rather than sitting greyed.
                foreach (var app in model.Catalogue.Apps.Take(2))
                    app.IsTicked = true;
                await SettleAsync();
                break;
            case Sections.StartupAndServices:
                // Advanced on, so the Services tab also lists the advanced-only services, the drivers and the
                // protected services that stay locked.
                (model.ServicesPage ?? throw new InvalidOperationException("The Services page didn't load.")).Advanced = true;
                await SettleAsync();
                break;
            case MainViewModel.PerGameProfiles:
                // The game with a profile, so the detail pane's editor shows its power plan, apps to close, upload cap and settings.
                model.Profiles.SelectedGame = model.Profiles.Games.FirstOrDefault(g => g.HasProfile)
                    ?? throw new InvalidOperationException("The sample PC's game profile didn't load.");
                await SettleAsync();
                break;
            case MainViewModel.ResultsPage:
                // The game a change made better, whose last session was GPU-bound, so the report draws its verdict, the
                // changes compared, the range bars, the GPU-bound note, its frame times and its steady connection.
                await model.Results.LoadAsync();
                await model.Results.SelectAsync(model.Results.Games.FirstOrDefault(g => g.Pill?.Look == PillLook.Better)
                    ?? throw new InvalidOperationException("The sample PC's play sessions didn't load."));
                // This PC's row above the games, with its verdict and what changed.
                if (model.Results.ThisPcRows is not [{ HasPill: true }])
                    throw new InvalidOperationException("Results has no This PC row with a verdict.");
                if (model.Results.Report is not { HasRanges: true, HasChart: true, GpuBound: true, HasConnection: true })
                    throw new InvalidOperationException("The better game's report has no range bars, chart, GPU-bound note or connection check.");
                // On By change, which the tab shots draw, the change with a result in the most games, so its detail draws
                // range bars, a game without enough play yet and "with 1 other change". Never undone here: the
                // pages after Results draw the sample PC's own changes.
                model.Results.SelectedChange = model.Results.Changes.MaxBy(c => c.Games.Count)
                    ?? throw new InvalidOperationException("The sample PC's results by change didn't load.");
                if (model.Results.SelectedChange.Games is not { Count: > 1 } games || !games.Any(g => g.HasRanges) || !games.Any(g => !g.HasRanges))
                    throw new InvalidOperationException("The sample PC's change has no game with range bars and one without.");
                await SettleAsync();
                break;
            case MainViewModel.PcChecksPage:
                // A finding with a fix button, so the detail pane draws its fix and "This is on purpose".
                model.PcChecks.SelectedCheck = model.PcChecks.Checks.FirstOrDefault(c => c.ShowsFixOnRow)
                    ?? throw new InvalidOperationException("The sample PC's PC checks have no finding with a fix.");
                await SettleAsync();
                break;
            case MainViewModel.UndoHistory:
                // Undo the change Windows set back, which is refused, so a row shows why.
                var drifted = model.History.All.FirstOrDefault(h => h.Change.TweakId == SamplePc.Drifted && h.CanUndo)
                    ?? throw new InvalidOperationException("The sample PC's drifted change isn't in the Undo history.");
                await model.UndoAsync(drifted);
                if (drifted.Message is null)
                    throw new InvalidOperationException("Undoing the drifted change wasn't refused.");
                await SettleAsync();
                break;
        }
    }

    /// <summary>
    /// Every other tab of the page's tab controls, then the page with every fold open, each shot on its own. Only the
    /// first tab and closed folds are drawn otherwise.
    /// </summary>
    private static async Task ShootTabsAndFoldsAsync(MainWindow window, string folder, string name)
    {
        foreach (var tabs in Visible<TabControl>(window).ToList())
        {
            for (var i = 1; i < tabs.Items.Count; i++)
            {
                tabs.SelectedIndex = i;
                await SettleAsync();
                Shoot(window, folder, $"{name}-{Slug(((TabItem)tabs.Items[i]).Header.ToString()!)}", screen: false);
            }
            tabs.SelectedIndex = 0;
            await SettleAsync();
        }

        var folds = Visible<Expander>(window).Where(e => !e.IsExpanded).ToList();
        if (folds.Count == 0)
            return;
        folds.ForEach(f => f.IsExpanded = true);
        await SettleAsync();
        Shoot(window, folder, $"{name}-open", screen: false);
        folds.ForEach(f => f.IsExpanded = false);
        await SettleAsync();
    }

    /// <summary>
    /// Scrolls the detail pane to the game's spot test, which sits after the play sessions, shoots it, and scrolls back
    /// to the top for the shots after it.
    /// </summary>
    private static async Task ShootSpotTestAsync(MainWindow window, string folder, string name, bool screen)
    {
        await SettleAsync();
        var panel = Visible<Pages.SpotTestPanel>(window).FirstOrDefault()
            ?? throw new InvalidOperationException("The game's report draws no spot test.");
        panel.BringIntoView();
        await SettleAsync();
        Shoot(window, folder, name, screen);
        for (DependencyObject? up = panel; up is not null; up = VisualTreeHelper.GetParent(up))
        {
            if (up is ScrollViewer scroller)
            {
                scroller.ScrollToTop();
                break;
            }
        }
        await SettleAsync();
    }

    /// <summary>Every element of this type on screen, skipping the window's hidden pages.</summary>
    private static IEnumerable<T> Visible<T>(DependencyObject parent) where T : FrameworkElement
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            if (VisualTreeHelper.GetChild(parent, i) is not UIElement { IsVisible: true } child)
                continue;
            if (child is T match)
                yield return match;
            foreach (var nested in Visible<T>(child))
                yield return nested;
        }
    }

    /// <summary>
    /// Lets the window grow past the screen. Windows caps a window at about the screen's size, and CI's screen tops
    /// out at 1080p, so without this the 1440p shots were really 1080p ones. Raises the cap in WM_GETMINMAXINFO and
    /// leaves the message to the Window's own handler (hooks added later run first), which keeps the cap it is given
    /// and adds the window's minimum size. Takes effect from the next resize.
    /// </summary>
    private static void AllowLargerThanScreen(Window window)
    {
        const int WmGetMinMaxInfo = 0x0024;
        HwndSource.FromHwnd(new WindowInteropHelper(window).Handle).AddHook((IntPtr _, int message, IntPtr _, IntPtr info, ref bool _) =>
        {
            if (message == WmGetMinMaxInfo)
            {
                var sizes = Marshal.PtrToStructure<MinMaxInfo>(info);
                sizes.MaxTrackSize = new(8192, 8192);
                Marshal.StructureToPtr(sizes, info, fDeleteOld: false);
            }
            return IntPtr.Zero;
        });
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DevicePoint(int x, int y)
    {
        public int X = x;
        public int Y = y;
    }

    /// <summary>Win32's MINMAXINFO.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public DevicePoint Reserved;
        public DevicePoint MaxSize;
        public DevicePoint MaxPosition;
        public DevicePoint MinTrackSize;
        public DevicePoint MaxTrackSize;
    }

    /// <summary>
    /// Confirmation dialogs: the one a destructive tweak asks before it is applied, and the one an on-off test asks
    /// before it starts, over the window at its default size. Each shown without waiting for an answer, then closed.
    /// </summary>
    private static async Task ShootConfirmationAsync(MainWindow window, MainViewModel model, string output)
    {
        var size = Sizes[0];
        (window.Width, window.Height) = (size.Width, size.Height);
        TweakItemViewModel? destructive = null;
        foreach (var page in model.Pages)
        {
            model.SelectedPage = page;
            destructive = model.Tweaks.FirstOrDefault(t => t.View.DestructiveWarning is not null);
            if (destructive is not null)
                break;
        }
        if (destructive is null)
            throw new InvalidOperationException("The sample PC has no destructive tweak to confirm.");
        await SettleAsync();

        var dialog = window.DestructiveTweakDialog(destructive.View);
        dialog.Show();
        await SettleAsync();
        Shoot(dialog, Path.Combine(output, size.Name), "confirmation-destructive-tweak", screen: true);
        dialog.Close();
        await SettleAsync();

        // As By change asks it, for the sample PC's first change in its first game.
        var change = model.Results.Changes.FirstOrDefault() ?? throw new InvalidOperationException("The sample PC's results by change didn't load.");
        var onOff = new ConfirmDialog(window, Question.OnOffTest(change.Name, change.Games[0].Game));
        onOff.Show();
        await SettleAsync();
        Shoot(onOff, Path.Combine(output, size.Name), "confirmation-on-off-test", screen: true);
        onOff.Close();
        await SettleAsync();
    }

    /// <summary>
    /// The accent wave must stop while the window is minimised, and when the Settings page's Animated accents switch is
    /// turned off. The switch saves its value, which goes to the tour's own settings file (see Program).
    /// </summary>
    private static async Task CheckWaveHoldsStillAsync(Window window, MainViewModel model)
    {
        // CI machines often have Windows' animation effects off, which holds the wave still too.
        Console.WriteLine($"Accent wave moving while the window is open: {AccentWave.IsMoving} (Windows animations on: {SystemParameters.ClientAreaAnimation}, Animated accents: {model.AnimatedAccents})");
        window.WindowState = WindowState.Minimized;
        await SettleAsync();
        if (AccentWave.IsMoving)
            throw new InvalidOperationException("The accent wave kept moving while the window was minimised.");
        window.WindowState = WindowState.Normal;
        window.Activate();
        model.SelectedPage = MainViewModel.Settings;
        // On first, so turning it off is a real change even where it starts off (Windows' animation effects off).
        var animatedAccents = model.AnimatedAccents;
        model.AnimatedAccents = true;
        await SettleAsync();
        Console.WriteLine($"Accent wave moving with Animated accents on and the window in front: {AccentWave.IsMoving}");
        model.AnimatedAccents = false;
        await SettleAsync();
        if (AccentWave.IsEnabled || AccentWave.IsMoving)
            throw new InvalidOperationException("The accent wave kept moving after Animated accents was turned off.");
        model.AnimatedAccents = animatedAccents;
    }

    private static int DetailLength(TweakItemViewModel tweak) =>
        tweak.View.WhatItDoes.Length + tweak.View.Evidence.Length + tweak.View.Undo.Length +
        tweak.View.ExactChange.Sum(c => c.Length) + tweak.Warnings.Sum(w => w.Length) + tweak.AntiCheatWarnings.Sum(w => w.Length) +
        (tweak.View.ApplyWarning?.Length ?? 0) + (tweak.View.DestructiveWarning?.Length ?? 0);

    private static void Shoot(Window window, string folder, string name, bool screen)
    {
        Render(window, Path.Combine(folder, $"{name}.png"));
        if (screen)
            CaptureScreen(window, Path.Combine(folder, $"{name}.screen.png"));
        Console.WriteLine($"{Path.GetFileName(folder)}/{name}");
    }

    /// <summary>Draws the window's content as WPF lays it out, at the window's DPI.</summary>
    private static void Render(Window window, string path)
    {
        window.UpdateLayout();
        var root = (FrameworkElement)window.Content;
        var size = new Size(root.ActualWidth, root.ActualHeight);
        var dpi = VisualTreeHelper.GetDpi(window);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Background(window), null, new Rect(size));
            context.DrawRectangle(
                new VisualBrush(root)
                {
                    Stretch = Stretch.None,
                    AlignmentX = AlignmentX.Left,
                    AlignmentY = AlignmentY.Top,
                    ViewboxUnits = BrushMappingMode.Absolute,
                    Viewbox = new Rect(size),
                },
                null,
                new Rect(size));
        }
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(size.Width * dpi.DpiScaleX), (int)Math.Ceiling(size.Height * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>
    /// The window's backdrop. The Fluent theme leaves the window transparent for Mica, which a render doesn't
    /// include, so this falls back to the theme's solid background.
    /// </summary>
    private static Brush Background(Window window)
    {
        if (window.Background is SolidColorBrush { Color.A: 255 } solid)
            return solid;
        foreach (var key in new[] { "ApplicationBackgroundBrush", "SolidBackgroundFillColorBaseBrush" })
        {
            if (window.TryFindResource(key) is SolidColorBrush { Color.A: 255 } themed)
                return themed;
        }
        return Application.Current.ThemeMode == ThemeMode.Dark ? Brushes.Black : Brushes.White;
    }

    /// <summary>Copies the window's rectangle off the screen. Skipped where there is no desktop to copy from.</summary>
    private static void CaptureScreen(Window window, string path)
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(window);
            var left = (int)Math.Round(window.Left * dpi.DpiScaleX);
            var top = (int)Math.Round(window.Top * dpi.DpiScaleY);
            var width = (int)Math.Round(window.ActualWidth * dpi.DpiScaleX);
            var height = (int)Math.Round(window.ActualHeight * dpi.DpiScaleY);
            using var bitmap = new System.Drawing.Bitmap(width, height);
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
                graphics.CopyFromScreen(left, top, 0, 0, bitmap.Size);
            bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"No screen capture for {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    /// <summary>Lets bindings, layout and the page's own loading (on the fakes, quick) finish.</summary>
    private static async Task SettleAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(800);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, Func<string> what)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"Gave up waiting for {what()}.");
            await Task.Delay(200);
        }
    }

    private static string Slug(string page) => NotLetterOrDigit().Replace(page.ToLowerInvariant(), "-").Trim('-');

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotLetterOrDigit();
}
