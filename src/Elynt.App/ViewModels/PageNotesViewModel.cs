using System.Collections.ObjectModel;
using Elynt.Core.Ipc;
using Elynt.Core.Tweaks;

namespace Elynt.App.ViewModels;

/// <summary>
/// What a tweak page says about its tweaks: above them, Gaming's note on what to expect and the advice for this PC that
/// the app can't act on itself, such as Xbox mode on a handheld; under a group's header, that group's notes, such as
/// Network's on other programs' downloads.
/// </summary>
public sealed class PageNotesViewModel : ObservableObject
{
    /// <summary>Gaming's note, after "What to expect.": small gains on a strong PC, and where the big ones hide.</summary>
    public const string GamingNote =
        "On a strong PC most of these change a few FPS at most. A game held back by the graphics card won't gain from " +
        "Windows tweaks at all. The biggest wins usually come from hidden losses, such as a monitor left at 60 Hz or a " +
        "game running on the integrated graphics.";

    private IReadOnlyList<AdviceView> _advice = [];
    private IReadOnlyList<AdviceView> _groupAdvice = [];
    private string? _whatToExpect;

    /// <summary>The page's note on what to expect from its tweaks; null on a page without one.</summary>
    public string? WhatToExpect
    {
        get => _whatToExpect;
        private set
        {
            if (Set(ref _whatToExpect, value))
                OnPropertyChanged(nameof(HasWhatToExpect));
        }
    }

    public bool HasWhatToExpect => WhatToExpect is not null;

    /// <summary>The advice for this PC about the whole page shown, which the app can't act on itself.</summary>
    public ObservableCollection<AdviceView> Advice { get; } = [];

    /// <summary>
    /// The notes of the shown page's tweak groups, each shown under its group's header (see <see cref="ForGroup"/>).
    /// Replaced whole when the page changes, so a group's header picks up its notes.
    /// </summary>
    public IReadOnlyList<AdviceView> GroupAdvice
    {
        get => _groupAdvice;
        private set => Set(ref _groupAdvice, value);
    }

    /// <summary>One group's notes, in the order the service lists them.</summary>
    public static IReadOnlyList<AdviceView> ForGroup(IEnumerable<AdviceView> groupAdvice, string group) =>
        groupAdvice.Where(a => a.Group == group).ToList();

    /// <summary>Whether the page says anything above its tweaks.</summary>
    public bool HasAny => HasWhatToExpect || Advice.Count > 0;

    /// <summary>Asks the service for the advice that fits this PC; each page shows its own from the next <see cref="Show"/>.</summary>
    public async Task LoadAsync(EnginePipeClient client) => _advice = await client.ListAdviceAsync();

    /// <summary>Shows what this page says: its note, its advice that fits this PC, and its groups' notes.</summary>
    public void Show(string page)
    {
        WhatToExpect = page == Sections.Gaming ? GamingNote : null;
        Advice.Clear();
        foreach (var advice in _advice.Where(a => a.Section == page && a.Group is null))
            Advice.Add(advice);
        GroupAdvice = _advice.Where(a => a.Section == page && a.Group is not null).ToList();
        OnPropertyChanged(nameof(HasAny));
    }

    /// <summary>Forgets the advice when the connection goes; the next connection loads it again.</summary>
    public void Clear()
    {
        _advice = [];
        Advice.Clear();
        GroupAdvice = [];
        OnPropertyChanged(nameof(HasAny));
    }
}
