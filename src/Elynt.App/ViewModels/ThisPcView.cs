using System.Globalization;
using Elynt.Core.Measuring;

namespace Elynt.App.ViewModels;

/// <summary>
/// This PC's row, first on Results' By game tab: its verdict and, in one line, what changed. The same row stays as the
/// report is read again, so it stays selected; its words change with the report.
/// </summary>
public sealed class ThisPcRow : ObservableObject
{
    private VerdictPill? _pill;
    private string _detail = "";

    public string Name => "This PC";

    /// <summary>Boot time's and the background load's newest verdicts as one, or null with nothing compared yet.</summary>
    public VerdictPill? Pill
    {
        get => _pill;
        private set
        {
            if (Set(ref _pill, value))
                OnPropertyChanged(nameof(HasPill));
        }
    }

    public bool HasPill => Pill is not null;

    /// <summary>"Boot time 41 s → 33 s · 38 fewer programs running at idle".</summary>
    public string Detail
    {
        get => _detail;
        private set => Set(ref _detail, value);
    }

    public void Show(ThisPcReportView report)
    {
        Pill = report.Pill;
        Detail = report.Detail;
    }
}

/// <summary>
/// This PC's report as the detail pane shows it: boot time from real restarts and the background load after each
/// sign-in, each with its newest verdict, the changes compared, range bars and the last reading; the starts left out
/// of boot time; and why Windows' log of each start couldn't be read, when it couldn't.
/// </summary>
/// <param name="Pill">Both parts' newest verdicts as one, as games' measures are: worse if either is worse.</param>
/// <param name="Detail">The row's line: each part's change in numbers, or why there is no verdict yet.</param>
public sealed record ThisPcReportView(PcPartView BootTime, PcPartView BackgroundLoad, VerdictPill? Pill, string Detail)
{
    /// <summary>"Left out of boot time: 2 starts from Fast Startup, … and 1 restart that finished an update, …"; null with none.</summary>
    public string? LeftOut { get; init; }

    public bool HasLeftOut => LeftOut is not null;

    /// <summary>Why Windows' log of each start couldn't be read just now, in its own words; null when it could.</summary>
    public string? BootLogUnread { get; init; }

    public bool HasBootLogUnread => BootLogUnread is not null;

    public static ThisPcReportView Of(ThisPcReport report, DateOnly today, TimeZoneInfo zone)
    {
        var boot = PcPartView.Of("BOOT TIME", report.BootTime, Restarts, today, zone);
        var background = PcPartView.Of("BACKGROUND LOAD", report.BackgroundLoad, SignIns, today, zone);
        var leftOut = new[]
            {
                Count(report.FastStartups, "start", "starts") + " from Fast Startup, which wakes a saved Windows rather than starting it afresh",
                Count(report.UpdateRestarts, "restart", "restarts") + " that finished an update, which takes longer than usual",
            }
            .Where((_, i) => (i == 0 ? report.FastStartups : report.UpdateRestarts) > 0)
            .ToList();
        return new ThisPcReportView(boot, background, PillOf(report), DetailOf(report, today, zone))
        {
            LeftOut = leftOut.Count == 0 ? null : $"Left out of boot time: {string.Join(", and ", leftOut)}.",
            BootLogUnread = report.BootLogUnread,
        };
    }

    /// <summary>The words for boot time's readings.</summary>
    internal static readonly PcWords Restarts = new("restart", "restarts", "Not enough restarts yet");

    /// <summary>The words for the background load's readings.</summary>
    internal static readonly PcWords SignIns = new("sign-in", "sign-ins", "Not enough sign-ins yet");

    /// <summary>"1 restart", "2 restarts".</summary>
    internal static string Count(int count, string one, string many) => $"{count} {(count == 1 ? one : many)}";

    private static VerdictPill? PillOf(ThisPcReport report)
    {
        var newest = new[] { (Part: report.BootTime, Words: Restarts), (Part: report.BackgroundLoad, Words: SignIns) }
            .Where(p => p.Part.Newest is not null)
            .ToList();
        if (newest.Count == 0)
            return report.BootTime.StartedAgain is not null || report.BackgroundLoad.StartedAgain is not null ? VerdictPill.StartedAgain : null;
        var verdicts = newest.Select(p => p.Part.Newest!.Verdict).ToList();
        if (verdicts.Contains(Verdict.Worse))
            return VerdictPill.Of(Verdict.Worse);
        if (verdicts.Contains(Verdict.Better))
            return VerdictPill.Of(Verdict.Better);
        if (verdicts.All(v => v == Verdict.NoClearDifference))
            return VerdictPill.Of(Verdict.NoClearDifference);
        return PcPartView.NotEnough(newest.First(p => p.Part.Newest!.Verdict == Verdict.NotEnoughPlay).Words);
    }

    private static string DetailOf(ThisPcReport report, DateOnly today, TimeZoneInfo zone)
    {
        var parts = new List<string>();
        if (report.BootTime.Newest is { } boot)
            parts.Add(boot.Ranges.FirstOrDefault(r => r.Measure == PcMeasure.BootTime) is { } time
                ? $"Boot time {Seconds(time.Range.Before)} → {Seconds(time.Range.After)}"
                : boot.Reason);
        if (report.BackgroundLoad.Newest is { } background)
            parts.Add(background.Ranges.FirstOrDefault(r => r.Measure == PcMeasure.Programs) is { } programs
                ? ProgramsMoved(programs.Range)
                : background.Reason);
        if (parts.Count > 0)
            return string.Join(" · ", parts);
        if ((report.BootTime.StartedAgain ?? report.BackgroundLoad.StartedAgain) is { } update)
            return $"{update.What} {ResultsPageViewModel.On(update.At, today, zone)}: earlier restarts and sign-ins aren't compared";
        return report.BootTime.Readings + report.BackgroundLoad.Readings == 0
            ? "Boot time and the background load show here after the next restart."
            : "Boot time and the background load, outside games. Nothing to compare yet.";
    }

    /// <summary>"38 fewer programs running at idle", from the middle readings before and after.</summary>
    private static string ProgramsMoved(MeasureRange programs)
    {
        var moved = (int)Math.Round(programs.After) - (int)Math.Round(programs.Before);
        return moved switch
        {
            < 0 => $"{-moved} fewer program{(moved == -1 ? "" : "s")} running at idle",
            > 0 => $"{moved} more program{(moved == 1 ? "" : "s")} running at idle",
            _ => "As many programs running at idle",
        };
    }

    internal static string Seconds(double seconds) => $"{seconds.ToString("0", CultureInfo.CurrentCulture)} s";
}

/// <summary>What one kind of This PC reading is called, and its pill while there aren't enough of them.</summary>
public sealed record PcWords(string One, string Many, string NotEnough);

/// <summary>
/// Boot time or the background load in This PC's report: its newest verdict and why, the changes compared, a range bar
/// for each number, how many readings were compared, and the last reading.
/// </summary>
/// <param name="Title">The part's heading, in capitals.</param>
/// <param name="Pill">The newest verdict, "Started again after an update", or null with nothing compared yet.</param>
/// <param name="Reason">Why, over how many readings; or the update that started it again; or how a verdict comes about.</param>
public sealed record PcPartView(string Title, VerdictPill? Pill, string Reason)
{
    /// <summary>The changes the newest before-and-after compares, each named: "Startup item: Discord, SysMain: Manual".</summary>
    public string? ChangesCompared { get; init; }

    /// <summary>A bar for each number, once both sides have enough readings.</summary>
    public IReadOnlyList<RangeBar> Ranges { get; init; } = [];

    /// <summary>What the bars show and the normal spread a difference must clear.</summary>
    public string? RangeNote { get; init; }

    /// <summary>"6 restarts compared from before the changes, 6 from after."</summary>
    public string? Compared { get; init; }

    /// <summary>"Last restart: Today, 08:12", or null with none read yet.</summary>
    public string? LastWhen { get; init; }

    /// <summary>The last reading's numbers: "Boot time", "32.6 s".</summary>
    public IReadOnlyList<Readout> Last { get; init; } = [];

    public bool HasPill => Pill is not null;

    public bool HasComparison => ChangesCompared is not null;

    public bool HasRanges => Ranges.Count > 0;

    public bool HasLast => LastWhen is not null;

    internal static VerdictPill NotEnough(PcWords words) => new(PillLook.Dim, words.NotEnough, null);

    public static PcPartView Of(string title, PcPart part, PcWords words, DateOnly today, TimeZoneInfo zone)
    {
        var newest = part.Newest;
        var settled = newest is not null && newest.Verdict != Verdict.NotEnoughPlay;
        var reason = newest switch
        {
            { } compared when settled => $"{compared.Reason}, over {ThisPcReportView.Count(compared.Before + compared.After, words.One, words.Many)}.",
            { } compared => $"{compared.Reason}.",
            _ when part.StartedAgain is { } update =>
                $"{update.What} {ResultsPageViewModel.On(update.At, today, zone)}: earlier {words.Many} aren't compared.",
            _ when part.Readings == 0 => words == ThisPcReportView.Restarts
                ? "No restarts read yet. Boot time is read from Windows' own log of each start."
                : "No sign-ins read yet. The background load is read 5 minutes after each sign-in.",
            _ => $"Nothing to compare yet: no change was made between {words.Many}. Make a change, use the PC as usual, and its before-and-after shows here.",
        };
        var pill = newest is null ? part.StartedAgain is null ? null : VerdictPill.StartedAgain
            : settled ? VerdictPill.Of(newest.Verdict)
            : NotEnough(words);
        var subject = newest?.Changes.Count == 1 ? "the change" : "the changes";
        return new PcPartView(title, pill, reason)
        {
            ChangesCompared = newest is null ? null : string.Join(", ", newest.Changes.Select(c => c.Undone ? $"{c.Name} (undone)" : c.Name)),
            Ranges = newest is null ? [] : [.. newest.Ranges.Select(r => BarOf(r.Measure, r.Range))],
            RangeNote = newest is { Ranges.Count: > 0 } ? RangeNoteOf(newest, words, subject) : null,
            Compared = newest is null ? null
                : $"{ThisPcReportView.Count(newest.Before, words.One, words.Many)} compared from before {subject}, {newest.After} from after.",
            LastWhen = part.LastAt is { } at
                ? $"Last {words.One}: {ResultsPageViewModel.When(at, today, zone)}"
                : null,
            Last = [.. part.Last.Select(ValueOf)],
        };
    }

    /// <summary>A range bar: "Boot time", "41 → 33 s".</summary>
    private static RangeBar BarOf(PcMeasure measure, MeasureRange range)
    {
        static string Number(double value, string format) => value.ToString(format, CultureInfo.CurrentCulture);
        var (label, format, unit) = measure switch
        {
            PcMeasure.BootTime => ("Boot time", "0", " s"),
            PcMeasure.Programs => ("Programs", "0", " running"),
            PcMeasure.MemoryInUse => ("Memory", "0.0", " GB in use"),
            _ => ("Idle CPU", "0.0", "%"),
        };
        return RangeBar.Of(label, $"{Number(range.Before, format)} → {Number(range.After, format)}{unit}", range);
    }

    /// <summary>One number of the last reading: "Programs running", "175".</summary>
    private static Readout ValueOf(PcValue value) => value.Measure switch
    {
        PcMeasure.BootTime => new("Boot time", $"{value.Value.ToString("0.0", CultureInfo.CurrentCulture)} s"),
        PcMeasure.Programs => new("Programs running", value.Value.ToString("0", CultureInfo.CurrentCulture)),
        PcMeasure.MemoryInUse => new("Memory in use", $"{value.Value.ToString("0.0", CultureInfo.CurrentCulture)} GB"),
        _ => new("Idle CPU", $"{value.Value.ToString("0.0", CultureInfo.CurrentCulture)}%"),
    };

    /// <summary>What the bars show and the spread a difference must clear: measured on this PC, or the usual one.</summary>
    private static string RangeNoteOf(PcComparison comparison, PcWords words, string subject)
    {
        var spreads = comparison.Ranges.Where(r => r.Range.NoiseFloor is not null).ToList();
        string Spread(PcRange range) => range.Measure switch
        {
            PcMeasure.BootTime => $"{range.Range.NoiseFloor!.Value.ToString("0.#", CultureInfo.CurrentCulture)} s for boot time",
            PcMeasure.Programs => $"{range.Range.NoiseFloor!.Value.ToString("0", CultureInfo.CurrentCulture)} programs",
            PcMeasure.MemoryInUse => $"{range.Range.NoiseFloor!.Value.ToString("0.0#", CultureInfo.CurrentCulture)} GB of memory",
            _ => $"{range.Range.NoiseFloor!.Value.ToString("0.0#", CultureInfo.CurrentCulture)} points of idle CPU",
        };
        var usual = words == ThisPcReportView.Restarts ? "the usual 10% of boot time" : "the usual 5% for programs and memory and 25% for idle CPU";
        return "Bars show the likely range of the middle reading. " + (comparison.SpreadMeasured
            ? $"A difference counts once its whole range is past the normal spread on this PC: {string.Join(", ", spreads.Select(Spread))}."
            : $"A difference counts once its whole range is past the normal spread: {usual}, until there are enough {words.Many} before {subject} to measure it on this PC.");
    }
}
