using System.Globalization;
using Elynt.Core;

namespace Elynt.App.ViewModels;

/// <summary>
/// One row of the Undo history: the time, which tweak, where it stands, and an Undo button when it can be undone. The
/// row sits under its <see cref="Day"/>. A destructive change that is in place says it can't be undone instead, with
/// no Undo button.
/// </summary>
/// <param name="now">This PC's time when the history was read, which decides what is today and yesterday.</param>
/// <param name="culture">How times and dates are written: the user's own settings in the app.</param>
/// <param name="changedOutside">Something else (usually a Windows update) has changed the setting since, as the last drift check found.</param>
public sealed class HistoryItemViewModel(ChangeView change, DateTimeOffset now, CultureInfo culture, bool changedOutside = false) : ObservableObject
{
    private string? _message;
    private bool _isBusy;

    public ChangeView Change { get; } = change;

    /// <summary>The heading the row sits under: "Today", "Yesterday" or the date.</summary>
    public string Day { get; } = DayOf(change.ChangedAt, now, culture);

    /// <summary>The time of the change; the day is the heading above the row.</summary>
    public string When => Change.ChangedAt.ToLocalTime().ToString("t", culture);

    public string TweakName => Change.TweakName;

    /// <summary>Applied, but something else has changed the setting since, so undo would be refused.</summary>
    public bool ChangedOutside { get; } = changedOutside && change.State is ChangeState.Applied or ChangeState.Interrupted;

    public string StateText => Change.State switch
    {
        _ when ChangedOutside => "Changed outside the app",
        ChangeState.Applied => "Applied",
        ChangeState.Interrupted when Change.Destructive => "Interrupted",
        ChangeState.Interrupted => "Interrupted (can be undone)",
        ChangeState.Failed => "Failed and put back",
        ChangeState.Undone when Change.UndoneAt is { } at => $"Undone {at.ToLocalTime().ToString("g", culture)}",
        _ => "Undone",
    };

    /// <summary>
    /// A destructive change still in place: it has nothing to put back (ADR 0002), so the row has no Undo button and
    /// shows <see cref="CantBeUndoneText"/> instead.
    /// </summary>
    public bool CantBeUndone => Change is { Destructive: true, State: ChangeState.Applied or ChangeState.Interrupted };

    /// <summary>The label a row that <see cref="CantBeUndone"/> shows: the same words as the tweak's own locked switch.</summary>
    public string CantBeUndoneText => TweakItemViewModel.CantBeUndoneText;

    /// <summary>The row shows an Undo button unless it <see cref="CantBeUndone"/>.</summary>
    public bool HasUndoButton => !CantBeUndone;

    public bool CanUndo => Change.CanUndo && !IsBusy;

    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (Set(ref _isBusy, value))
                OnPropertyChanged(nameof(CanUndo));
        }
    }

    /// <summary>Why the last undo of this row didn't happen, e.g. something else changed the value since.</summary>
    public string? Message
    {
        get => _message;
        set => Set(ref _message, value);
    }

    private static string DayOf(DateTimeOffset changedAt, DateTimeOffset now, CultureInfo culture)
    {
        var day = changedAt.ToLocalTime().Date;
        var today = now.ToLocalTime().Date;
        return day == today ? "Today"
            : day == today.AddDays(-1) ? "Yesterday"
            : day.ToString("D", culture);
    }
}
