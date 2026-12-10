using Elynt.Core.Apps;
using Elynt.Core.Checks;
using Elynt.Core.Connection;
using Elynt.Core.Games;
using Elynt.Core.Journal;
using Elynt.Core.Measuring;
using Elynt.Core.Tests.Connection;
using Elynt.Core.Tests.Profiles;
using Elynt.Core.Tweaks;
using Microsoft.Extensions.Time.Testing;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// What used the connection during a match: the bytes each program other than the game sent and received, counted from
/// scripted kernel network events while the game ran, and what the Results commands, the live readout and PC checks
/// say about them.
/// </summary>
public sealed class ConnectionUseTests : IDisposable
{
    private const string User = "S-1-5-21-test";
    private const string Valorant = @"C:\Riot Games\VALORANT\live\VALORANT.exe";
    private const int Game = 100;

    private const string OneDriveExe = @"C:\Users\aden\AppData\Local\Microsoft\OneDrive\OneDrive.exe";
    private const int OneDrive = 300;
    private const string SteamExe = @"C:\Program Files (x86)\Steam\steam.exe";
    private const int Steam = 301;

    private const string ServiceHost = @"C:\Windows\System32\svchost.exe";
    private const int DeliveryOptimization = 400;

    private const long MB = 1L << 20;

    private const string Router = "192.168.1.1";

    private static readonly TimeSpan Minutes3 = TimeSpan.FromMinutes(3);

    private readonly FakeGameSources _pc = new FakeGameSources().File(Valorant);
    private readonly InMemoryGameStore _gameStore = new();
    private readonly InMemorySessionStore _sessions = new();
    private readonly InMemoryPlayCheckStore _playChecks = new();
    private readonly InMemoryDismissalStore _dismissals = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 19, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessEvents _events = new();
    private readonly FakeFrameCapture _capture = new();
    private readonly LiveFeed _live = new();
    private readonly FakeNetworkEvents _packets = new FakeNetworkEvents()
        .Runs(OneDrive, OneDriveExe, "Microsoft OneDrive")
        .Runs(Steam, SteamExe, "Steam")
        .Runs(DeliveryOptimization, ServiceHost, "Host Process for Windows Services", new HostedService("DoSvc", "Delivery Optimization"));

    /// <summary>OneDrive is installed, so Gaming's Network group offers its cap.</summary>
    private readonly FakeRemovableApps _apps = new();
    private readonly SessionRecorder _recorder;
    private DateTimeOffset _startedAt;

    public ConnectionUseTests()
    {
        _recorder = new SessionRecorder(_events, _capture, _ => Engine, _clock, live: _live,
            network: new NetworkAdapters(_packets, new FakePinger().Answers(Router, 1), new FakeNetworkInterfaces(Router)),
            play: new PlayAdapters([], []));
        _apps.Install(AppRemovalTweaks.OneDrive.PackageName);
        Assert.True(Engine.AddGame(Valorant).Succeeded);
    }

    public void Dispose() => _recorder.Dispose();

    private Engine Engine => new(
        Catalogue.Default,
        new SystemAdapters(new FakeRegistry(), new FakeSystemInfo(), Games: _pc) { Apps = _apps },
        _journal,
        User,
        clock: _clock,
        gameStore: _gameStore,
        sessions: _sessions,
        live: _live,
        playChecks: _playChecks,
        checkDismissals: _dismissals);

    /// <summary>VALORANT (or another game) starts, and its frames play out over 3 minutes.</summary>
    private void Start(string exe = Valorant)
    {
        _capture.Next(FakeFrameCapture.Steady(100, Minutes3));
        _startedAt = _clock.GetUtcNow();
        _events.Start(Game, exe, User);
    }

    /// <summary>A program moves this much one way from now on, a packet a millisecond.</summary>
    private IEnumerable<NetworkPacket> Moves(int processId, PacketDirection direction, long bytes, string remote = "203.0.113.80") =>
        FakeNetworkEvents.Transfer(processId, direction, bytes, _clock.GetUtcNow(), TimeSpan.FromMilliseconds(1), remote);

    /// <summary>VALORANT closes, at the end of its 3 minutes or now if later, and its session as the report shows it.</summary>
    private SessionView Close()
    {
        var end = _startedAt + Minutes3;
        if (end > _clock.GetUtcNow())
            _clock.Advance(end - _clock.GetUtcNow());
        _events.Exit(Game);
        return Engine.GetGameReport(Valorant).Sessions[0];
    }

    /// <summary>The big-transfer rows on PC checks, as the page lists them now.</summary>
    private IReadOnlyList<CheckView> Rows(Engine? engine = null) =>
        [.. (engine ?? Engine).ListChecks(new DesktopReadings(null)).Checks.Where(row => row.CheckId == PlayChecks.BigTransfers.Id)];

    private static IEnumerable<FixView> Fixes(CheckView row) => [row.Fix, .. row.MoreFixes];

    private static IEnumerable<(string Name, long Sent, long Received)> Totals(SessionView session) =>
        session.Transfers!.Select(t => (t.Name, t.SentBytes, t.ReceivedBytes));

    [Fact]
    public void Each_program_but_the_game_has_what_it_sent_and_received_counted_and_named_in_the_session()
    {
        Start();
        _packets.Play(
            Moves(OneDrive, PacketDirection.Sent, 300 * MB),
            Moves(Steam, PacketDirection.Received, 40 * MB),
            Moves(Steam, PacketDirection.Sent, 12 * MB),
            // The game's own traffic is the connection check's, so it isn't counted here.
            Moves(Game, PacketDirection.Received, 500 * MB));

        var session = Close();

        Assert.Equal([("Microsoft OneDrive", 300 * MB, 0), ("Steam", 12 * MB, 40 * MB)], Totals(session));
    }

    [Fact]
    public void A_program_that_closes_mid_match_keeps_the_name_it_had_while_it_ran()
    {
        Start();
        _packets.Play(Moves(OneDrive, PacketDirection.Sent, 200 * MB));
        _clock.Advance(TimeSpan.FromSeconds(1));
        _packets.Closes(OneDrive);

        var session = Close();

        Assert.Equal([("Microsoft OneDrive", 200 * MB, 0)], Totals(session));
        Assert.Equal(OneDriveExe, session.Transfers![0].ExePath);
    }

    [Fact]
    public void A_service_host_is_named_for_its_service_and_Windows_Updates_services_as_Windows_Update()
    {
        const string ServiceHost = @"C:\Windows\System32\svchost.exe";
        _packets
            .Runs(400, ServiceHost, "Host Process for Windows Services", new HostedService("DoSvc", "Delivery Optimization"))
            .Runs(401, ServiceHost, "Host Process for Windows Services", new HostedService("BITS", "Background Intelligent Transfer Service"));
        Start();
        _packets.Play(Moves(400, PacketDirection.Received, 900 * MB), Moves(401, PacketDirection.Received, 30 * MB));

        var session = Close();

        Assert.Equal(
            [("Windows Update", "DoSvc", 900 * MB), ("Background Intelligent Transfer Service", "BITS", 30 * MB)],
            session.Transfers!.Select(t => (t.Name, t.Service, t.ReceivedBytes)));
    }

    [Fact]
    public void Two_processes_of_one_program_count_as_one_and_a_program_windows_wont_name_is_unnamed()
    {
        _packets.Runs(302, SteamExe, "Steam");
        Start();
        _packets.Play(
            Moves(Steam, PacketDirection.Received, 30 * MB), Moves(302, PacketDirection.Received, 20 * MB),
            Moves(999, PacketDirection.Sent, 15 * MB));

        var session = Close();

        Assert.Equal([("Steam", 0, 50 * MB), ("An unnamed program", 15 * MB, 0)], Totals(session));
    }

    [Fact]
    public void Only_traffic_over_the_internet_counts_and_programs_that_moved_little_arent_kept()
    {
        Start();
        _packets.Play(
            // A backup to a NAS at home and a local service never cross the line to the internet.
            Moves(OneDrive, PacketDirection.Sent, 800 * MB, remote: "192.168.1.20"),
            Moves(Steam, PacketDirection.Received, 800 * MB, remote: "127.0.0.1"),
            // Under 10 MB either way: web pages and chat, not a transfer.
            Moves(OneDrive, PacketDirection.Sent, 9 * MB));

        Assert.Empty(Close().Transfers!);
    }

    [Fact]
    public void The_report_says_what_each_program_moved_each_way_it_moved_a_lot_the_bigger_first()
    {
        _packets.Runs(303, @"C:\Users\aden\AppData\Local\Discord\app-1.0.9170\Discord.exe", "Discord");
        Start();
        _packets.Play(
            Moves(OneDrive, PacketDirection.Sent, 1229 * MB),
            Moves(Steam, PacketDirection.Received, 3482 * MB), Moves(Steam, PacketDirection.Sent, 20 * MB),
            // Under 10 MB the other way, so only its upload is named.
            Moves(303, PacketDirection.Sent, 15 * MB), Moves(303, PacketDirection.Received, 5 * MB));

        var session = Close();

        Assert.Equal(
            ["Steam downloaded 3.4 GB and uploaded 20 MB", "Microsoft OneDrive uploaded 1.2 GB", "Discord uploaded 15 MB"],
            session.Transfers!.Select(t => t.Moved));
    }

    [Fact]
    public void A_session_whose_network_events_couldnt_be_read_has_no_transfers_rather_than_none()
    {
        _packets.FailNext("Access is denied.");
        Start();

        Assert.Null(Close().Transfers);
    }

    [Fact]
    public void A_program_that_moved_100_MB_one_way_is_a_finding_on_PC_checks_once_the_game_closes_and_one_that_moved_less_isnt()
    {
        Start();
        _packets.Play(Moves(OneDrive, PacketDirection.Sent, 1229 * MB), Moves(Steam, PacketDirection.Received, 60 * MB));
        _clock.Advance(TimeSpan.FromSeconds(10));

        var midGame = Rows();
        var session = Close();
        var rows = Rows();

        Assert.Equal([CheckState.CantTell], midGame.Select(row => row.State));
        Assert.Equal(
            [(CheckState.Found, "Microsoft OneDrive uploaded 1.2 GB during your last VALORANT match",
              "Big uploads fill a home line's upload, so the game's packets wait behind them: lag and ping spikes.")],
            rows.Select(row => (row.State, row.Title, row.Line)));
        Assert.Equal("network.big-transfers:Microsoft OneDrive", rows[0].Key);
        // Frames aren't what it costs, so the session stays in before-and-after; its report names the transfer instead.
        Assert.Empty(session.Marks);
    }

    [Fact]
    public void A_match_where_nothing_else_moved_100_MB_is_ok_and_says_what_did_move()
    {
        Start();
        _packets.Play(Moves(Steam, PacketDirection.Received, 60 * MB));

        Close();
        var row = Assert.Single(Rows());

        Assert.Equal(
            (CheckState.Ok, "No big transfers in your last game", "No other program moved 100 MB or more while VALORANT ran."),
            (row.State, row.Title, row.Line));
        Assert.Equal("Counted from Windows' network events while VALORANT ran for 3 minutes: Steam downloaded 60 MB.", row.WhatItRead);
    }

    [Fact]
    public void OneDrive_can_be_closed_or_capped_in_the_games_profile_or_capped_on_Gaming()
    {
        Start();
        _packets.Play(Moves(OneDrive, PacketDirection.Sent, 1229 * MB));

        Close();
        var row = Assert.Single(Rows());

        Assert.Equal(
            [
                (CheckFixKind.CloseInProfile, "Close it in VALORANT's profile", OneDriveExe, Valorant, null),
                (CheckFixKind.CapUploadsInProfile, "Cap its uploads in VALORANT's profile", OneDriveExe, Valorant, null),
                (CheckFixKind.Tweak, "Open the OneDrive cap", null, null, NetworkTweaks.OneDriveBandwidthCap.Id),
            ],
            Fixes(row).Select(fix => (fix.Kind, fix.Button, fix.App, fix.Game, fix.TweakId)));
    }

    [Fact]
    public void Windows_Update_gets_its_download_cap_a_launcher_its_own_download_setting_and_Windows_and_an_unnamed_program_advice()
    {
        // Windows' own System process, which has no .exe, as the real adapter names it.
        _packets.Runs(4, null, "Windows");
        Start();
        _packets.Play(
            Moves(DeliveryOptimization, PacketDirection.Received, 900 * MB), Moves(Steam, PacketDirection.Received, 2000 * MB),
            Moves(999, PacketDirection.Sent, 150 * MB), Moves(4, PacketDirection.Sent, 120 * MB));

        Close();
        var rows = Rows().ToDictionary(row => row.Title);

        Assert.Equal(
            [(CheckFixKind.Tweak, "Open the Windows Update cap")],
            Fixes(rows["Windows Update downloaded 900 MB during your last VALORANT match"]).Select(fix => (fix.Kind, fix.Button)));
        var steam = rows["Steam downloaded 2 GB during your last VALORANT match"];
        Assert.Equal([(CheckFixKind.CloseInProfile, "Close it in VALORANT's profile"), (CheckFixKind.Advice, null)], Fixes(steam).Select(fix => (fix.Kind, fix.Button)));
        Assert.Contains("untick \"Allow downloads during gameplay\"", steam.Fix.HowTo + string.Join(" ", steam.MoreFixes.Select(f => f.HowTo)));
        var unnamed = rows["An unnamed program uploaded 150 MB during your last VALORANT match"];
        var windows = rows["Windows uploaded 120 MB during your last VALORANT match"];
        Assert.Equal([(CheckFixKind.Advice, null), (CheckFixKind.Advice, null)], Fixes(unnamed).Concat(Fixes(windows)).Select(fix => (fix.Kind, fix.Button)));
        Assert.StartsWith("Windows didn't say which program this was.", unnamed.Fix.HowTo);
        Assert.StartsWith("This is Windows' own traffic, so the app never closes it or caps it.", windows.Fix.HowTo);
    }

    [Fact]
    public void A_Battle_net_game_isnt_offered_closing_Battle_net_only_its_download_limit()
    {
        const string CallOfDuty = @"C:\Program Files (x86)\Call of Duty\cod.exe";
        const string Agent = @"C:\ProgramData\Battle.net\Agent\Agent.9012\Agent.exe";
        _pc.Key(@"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Call of Duty",
                ("DisplayName", "Call of Duty"), ("InstallLocation", @"C:\Program Files (x86)\Call of Duty"),
                ("UninstallString", @"""C:\ProgramData\Battle.net\Agent\Blizzard Uninstaller.exe"" --lang=enUS --uid=auks"))
            .Directory(@"C:\Program Files (x86)\Call of Duty");
        _packets.Runs(302, Agent, "Battle.net Update Agent");
        Start(CallOfDuty);
        _packets.Play(Moves(302, PacketDirection.Received, 3000 * MB));

        _clock.Advance(Minutes3);
        _events.Exit(Game);
        var row = Assert.Single(Rows());

        Assert.Equal("Battle.net Update Agent downloaded 2.9 GB during your last Call of Duty match", row.Title);
        Assert.Equal([CheckFixKind.Advice], Fixes(row).Select(fix => fix.Kind));
        Assert.Contains("leave Battle.net running", row.Fix.HowTo);
    }

    [Fact]
    public void A_dismissed_transfer_stays_dismissed_while_the_same_program_moves_a_lot_the_same_way()
    {
        Start();
        _packets.Play(Moves(OneDrive, PacketDirection.Sent, 1229 * MB));
        Close();
        var engine = Engine;
        Assert.True(engine.DismissCheck(Assert.Single(Rows(engine)).Key).Succeeded);

        _clock.Advance(TimeSpan.FromHours(1));
        Start();
        _packets.Play(Moves(OneDrive, PacketDirection.Sent, 400 * MB));
        Close();
        var again = Assert.Single(Rows());
        _clock.Advance(TimeSpan.FromHours(1));
        Start();
        _packets.Play(Moves(OneDrive, PacketDirection.Received, 400 * MB));
        Close();
        var downloads = Assert.Single(Rows());

        Assert.Equal((CheckState.Dismissed, CheckState.Found), (again.State, downloads.State));
    }

    [Fact]
    public void A_match_whose_network_events_couldnt_be_read_cant_tell_what_used_the_connection()
    {
        _packets.FailNext("Access is denied.");
        Start();

        Close();
        var row = Assert.Single(Rows());

        Assert.Equal(
            (CheckState.CantTell, "Can't tell what used the connection in your last game"),
            (row.State, row.Title));
    }

    [Fact(Timeout = 10_000)]
    public async Task The_live_readout_shows_the_programs_moving_over_1_Mbit_a_second_now_the_busiest_first()
    {
        var ct = TestContext.Current.CancellationToken;
        _packets.Runs(303, @"C:\Users\aden\AppData\Local\Discord\app-1.0.9170\Discord.exe", "Discord");
        Start();
        var live = new Readouts();
        var watching = Engine.WatchLiveAsync(Valorant, live, ct);
        var first = await live.NextAsync(ct);

        // For 5 seconds OneDrive uploads 4 MB a second and Steam downloads 2 MB a second, while Discord's voice chat
        // trickles 64 KB a second, which is no transfer. The readout changes once, then holds while they hold.
        for (var second = 0; second < 5; second++)
        {
            _packets.Play(
                Moves(OneDrive, PacketDirection.Sent, 4 * MB), Moves(Steam, PacketDirection.Received, 2 * MB),
                Moves(303, PacketDirection.Sent, 64 * 1024));
            _clock.Advance(TimeSpan.FromSeconds(1));
        }
        var busiest = (await live.NextAsync(ct)).Transfers;

        // Then they stop, and the readout lets them go over the 5 seconds its speeds are over, rather than flickering.
        var fading = new List<double?>();
        for (var second = 0; second < 5; second++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            var readout = await live.NextAsync(ct);
            fading.Add(readout.Transfers.FirstOrDefault(t => t.Name == "Microsoft OneDrive") is { } t ? Math.Round(t.SentBytesPerSecond / MB, 1) : null);
        }
        _clock.Advance(TimeSpan.FromSeconds(3));
        _events.Exit(Game);
        await watching.WaitAsync(ct);

        Assert.Empty(first.Transfers);
        Assert.Equal(
            [("Microsoft OneDrive", 4d, 0d), ("Steam", 0d, 2d)],
            busiest.Select(t => (t.Name, Math.Round(t.SentBytesPerSecond / MB, 1), Math.Round(t.ReceivedBytesPerSecond / MB, 1))));
        Assert.Equal([3.2, 2.4, 1.6, 0.8, null], fading);
        Assert.Equal(0, live.Left);
    }

    /// <summary>The readouts the window is sent, read one at a time as each arrives.</summary>
    private sealed class Readouts : IProgress<LiveReadout>
    {
        private readonly System.Threading.Channels.Channel<LiveReadout> _sent = System.Threading.Channels.Channel.CreateUnbounded<LiveReadout>();

        public void Report(LiveReadout value) => _sent.Writer.TryWrite(value);

        public ValueTask<LiveReadout> NextAsync(CancellationToken ct) => _sent.Reader.ReadAsync(ct);

        /// <summary>Readouts sent and not read yet.</summary>
        public int Left => _sent.Reader.Count;
    }
}
