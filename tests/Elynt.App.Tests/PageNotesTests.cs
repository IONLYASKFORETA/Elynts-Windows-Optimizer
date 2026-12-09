using System.IO.Pipes;
using Elynt.App.ViewModels;
using Elynt.Core;
using Elynt.Core.Ipc;
using Elynt.Core.Journal;
using Elynt.Core.Tests;
using Elynt.Core.Tweaks;

namespace Elynt.App.Tests;

/// <summary>
/// What a tweak page says above its tweaks, served over a real pipe as the app sees it: Gaming's note on what to expect
/// (spec #103 user story 55), and the advice the app can't act on itself, only on the PCs it fits (user story 54).
/// </summary>
public sealed class PageNotesTests : IAsyncDisposable
{
    private readonly string _pipeName = $"elynt-test-{Guid.NewGuid():N}";
    private readonly CancellationTokenSource _stop = new();
    private Task _server = Task.CompletedTask;
    private EnginePipeClient? _client;

    public async ValueTask DisposeAsync()
    {
        if (_client is not null)
            await _client.DisposeAsync();
        await _stop.CancelAsync();
        await _server;
    }

    /// <summary>The notes as the window loads them, from a PC with this hardware.</summary>
    private async Task<PageNotesViewModel> LoadAsync(HardwareTraits hardware, CancellationToken cancellation)
    {
        var engine = new Engine(
            Catalogue.Default,
            new SystemAdapters(new FakeRegistry(), new FakeSystemInfo { Hardware = hardware }),
            new ChangeJournal(new InMemoryJournalStore()),
            "S-1-5-21-test");
        var server = new EnginePipeServer(
            () => new NamedPipeServerStream(_pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, PipeOptions.Asynchronous),
            _ => engine,
            new FakeAdministratorCheck());
        _server = server.RunAsync(_stop.Token);
        _client = await EnginePipeClient.ConnectAsync(_pipeName, cancellation: cancellation);
        var notes = new PageNotesViewModel();
        await notes.LoadAsync(_client);
        return notes;
    }

    [Fact(Timeout = 10_000)]
    public async Task Gaming_says_what_to_expect_from_its_tweaks()
    {
        var notes = await LoadAsync(HardwareTraits.NvidiaGpu | HardwareTraits.AmdCpu, TestContext.Current.CancellationToken);

        notes.Show(Sections.Gaming);

        Assert.True(notes.HasAny);
        Assert.StartsWith("On a strong PC most of these change a few FPS at most.", notes.WhatToExpect);
        Assert.Contains("graphics card won't gain", notes.WhatToExpect);
        Assert.Contains("hidden losses", notes.WhatToExpect);
    }

    [Fact(Timeout = 10_000)]
    public async Task Another_page_says_nothing_above_its_tweaks()
    {
        var notes = await LoadAsync(HardwareTraits.Handheld, TestContext.Current.CancellationToken);
        notes.Show(Sections.Gaming);

        notes.Show(Sections.DebloatAndPrivacy);

        Assert.Equal((null, false, 0), (notes.WhatToExpect, notes.HasAny, notes.Advice.Count));
    }

    [Fact(Timeout = 10_000)]
    public async Task A_handheld_is_advised_to_try_Xbox_mode_on_Gaming()
    {
        var notes = await LoadAsync(HardwareTraits.Handheld | HardwareTraits.Laptop, TestContext.Current.CancellationToken);

        notes.Show(Sections.Gaming);

        var advice = Assert.Single(notes.Advice);
        Assert.Equal(GamingTweaks.XboxModeAdvice.Id, advice.Id);
    }

    [Fact(Timeout = 10_000)]
    public async Task A_desktop_with_plenty_of_memory_gets_the_note_without_the_advice()
    {
        var notes = await LoadAsync(HardwareTraits.NvidiaGpu | HardwareTraits.AmdCpu, TestContext.Current.CancellationToken);

        notes.Show(Sections.Gaming);

        Assert.Equal((true, 0), (notes.HasWhatToExpect, notes.Advice.Count));
    }

    [Fact(Timeout = 10_000)]
    public async Task Gamings_Network_notes_sit_under_the_Network_group_rather_than_above_the_list()
    {
        var notes = await LoadAsync(HardwareTraits.NvidiaGpu | HardwareTraits.AmdCpu, TestContext.Current.CancellationToken);

        notes.Show(Sections.Gaming);

        Assert.Empty(notes.Advice);
        Assert.Equal(
            [NetworkTweaks.OtherDownloadsAdvice.Id, NetworkTweaks.GameNetworkStatsAdvice.Id],
            PageNotesViewModel.ForGroup(notes.GroupAdvice, NetworkTweaks.NetworkGroup).Select(a => a.Id));
        Assert.Empty(PageNotesViewModel.ForGroup(notes.GroupAdvice, "Telemetry"));
    }

    [Fact(Timeout = 10_000)]
    public async Task Another_page_has_no_group_notes()
    {
        var notes = await LoadAsync(HardwareTraits.NvidiaGpu | HardwareTraits.AmdCpu, TestContext.Current.CancellationToken);
        notes.Show(Sections.Gaming);

        notes.Show(Sections.DebloatAndPrivacy);

        Assert.Empty(notes.GroupAdvice);
    }

    [Fact(Timeout = 10_000)]
    public async Task Disconnected_the_advice_is_gone_until_it_loads_again()
    {
        var notes = await LoadAsync(HardwareTraits.LowMemory, TestContext.Current.CancellationToken);
        notes.Show(Sections.Gaming);
        Assert.Single(notes.Advice);

        notes.Clear();
        notes.Show(Sections.Gaming);

        Assert.Empty(notes.Advice);
    }
}
