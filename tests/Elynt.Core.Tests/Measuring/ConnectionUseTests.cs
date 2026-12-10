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

    private const long MB = 1L << 20;

    private const string Router = "192.168.1.1";

    private static readonly TimeSpan Minutes3 = TimeSpan.FromMinutes(3);

    private readonly FakeGameSources _pc = new FakeGameSources().File(Valorant);
    private readonly InMemoryGameStore _gameStore = new();
    private readonly InMemorySessionStore _sessions = new();
    private readonly InMemoryPlayCheckStore _playChecks = new();
    private readonly ChangeJournal _journal = new(new InMemoryJournalStore());
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 9, 19, 0, 0, TimeSpan.Zero));
    private readonly FakeProcessEvents _events = new();
    private readonly FakeFrameCapture _capture = new();
    private readonly LiveFeed _live = new();
    private readonly FakeNetworkEvents _packets = new FakeNetworkEvents()
        .Runs(OneDrive, OneDriveExe, "Microsoft OneDrive")
        .Runs(Steam, SteamExe, "Steam");
    private readonly SessionRecorder _recorder;
    private DateTimeOffset _startedAt;

    public ConnectionUseTests()
    {
        _recorder = new SessionRecorder(_events, _capture, _ => Engine, _clock, live: _live,
            network: new NetworkAdapters(_packets, new FakePinger().Answers(Router, 1), new FakeNetworkInterfaces(Router)),
            play: new PlayAdapters([], []));
        Assert.True(Engine.AddGame(Valorant).Succeeded);
    }

    public void Dispose() => _recorder.Dispose();

    private Engine Engine => new(
        Catalogue.Default,
        new SystemAdapters(new FakeRegistry(), new FakeSystemInfo(), Games: _pc),
        _journal,
        User,
        clock: _clock,
        gameStore: _gameStore,
        sessions: _sessions,
        live: _live,
        playChecks: _playChecks);

    /// <summary>VALORANT starts, and its frames play out over 3 minutes.</summary>
    private void Start()
    {
        _capture.Next(FakeFrameCapture.Steady(100, Minutes3));
        _startedAt = _clock.GetUtcNow();
        _events.Start(Game, Valorant, User);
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
