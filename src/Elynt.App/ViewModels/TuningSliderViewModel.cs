using Elynt.Core.Tuning;

namespace Elynt.App.ViewModels;

/// <summary>
/// One Overclocking slider (GPU or CPU tuning), bounded by the driver's range and snapped to its step. Its fill runs
/// from the default point to the value, and its number box takes an exact value.
/// </summary>
public sealed class TuningSliderViewModel(TuningControl control) : ObservableObject
{
    private TuningControl _control = control;
    private int _value = control.Current;

    public string Id => _control.Id;
    public string Name => _control.Name;
    public string Unit => _control.Unit;
    public int Min => _control.Min;
    public int Max => _control.Max;
    public int Step => _control.Step;

    /// <summary>The driver's own value, where the slider's fill starts: a third of the way along for a clock offset.</summary>
    public int Default => _control.Default;

    public string RangeText => $"{Min}–{Max} {Unit}, default {Default}";

    public int Value
    {
        get => _value;
        set
        {
            var snapped = Math.Clamp(Min + (int)Math.Round((value - Min) / (double)Step) * Step, Min, Max);
            if (Set(ref _value, snapped))
            {
                OnPropertyChanged(nameof(ValueEntry));
                OnPropertyChanged(nameof(IsChanged));
            }
        }
    }

    /// <summary>
    /// The number box: a typed number becomes the value, held to the range and snapped to the step; anything else
    /// leaves the value as it was. Either way the box then shows the value.
    /// </summary>
    public string ValueEntry
    {
        get => Value.ToString();
        set
        {
            if (int.TryParse(value, out var typed))
                Value = typed;
            OnPropertyChanged();
        }
    }

    public bool IsChanged => Value != _control.Current;

    internal void Update(TuningControl control)
    {
        _control = control;
        _value = control.Current;
        OnPropertyChanged(string.Empty);
    }
}
