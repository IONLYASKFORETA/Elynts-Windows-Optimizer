using System.Windows;
using System.Windows.Media;

namespace Elynt.App.Theme;

/// <summary>
/// The track of a <c>Slider.FromDefault</c> (Theme.xaml): filled from the setting's default point to its value rather
/// than from the left end, with a small mark at the default, so a slider left at its default shows no fill. A clock
/// offset whose default sits a third of the way along fills from there; a clock cap whose default is its maximum fills
/// leftwards as it is lowered. Set <see cref="OriginProperty"/> on the Slider; the template passes it on.
/// </summary>
public sealed class SliderFill : FrameworkElement
{
    /// <summary>The value the fill starts from: the setting's default. Attached to the Slider, and set on the fill.</summary>
    public static readonly DependencyProperty OriginProperty = DependencyProperty.RegisterAttached(
        "Origin", typeof(double), typeof(SliderFill), new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty MinimumProperty = Register(nameof(Minimum), 0.0);
    public static readonly DependencyProperty MaximumProperty = Register(nameof(Maximum), 1.0);
    public static readonly DependencyProperty ValueProperty = Register(nameof(Value), 0.0);
    public static readonly DependencyProperty TrackProperty = Register<Brush?>(nameof(Track), null);
    public static readonly DependencyProperty FillProperty = Register<Brush?>(nameof(Fill), null);
    public static readonly DependencyProperty MarkProperty = Register<Brush?>(nameof(Mark), null);

    public static double GetOrigin(DependencyObject element) => (double)element.GetValue(OriginProperty);

    public static void SetOrigin(DependencyObject element, double value) => element.SetValue(OriginProperty, value);

    public double Origin
    {
        get => GetOrigin(this);
        set => SetOrigin(this, value);
    }

    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>The whole track, under the fill.</summary>
    public Brush? Track
    {
        get => (Brush?)GetValue(TrackProperty);
        set => SetValue(TrackProperty, value);
    }

    /// <summary>From the default point to the value.</summary>
    public Brush? Fill
    {
        get => (Brush?)GetValue(FillProperty);
        set => SetValue(FillProperty, value);
    }

    /// <summary>The small mark across the track at the default point.</summary>
    public Brush? Mark
    {
        get => (Brush?)GetValue(MarkProperty);
        set => SetValue(MarkProperty, value);
    }

    /// <summary>Spans the thumb's centre from end to end: the template insets it by half the thumb's width.</summary>
    protected override void OnRender(DrawingContext drawing)
    {
        var (width, height) = (ActualWidth, ActualHeight);
        var radius = height / 2;
        drawing.DrawRoundedRectangle(Track, null, new Rect(0, 0, width, height), radius, radius);
        if (Maximum <= Minimum)
            return;

        double At(double value) => Math.Clamp((value - Minimum) / (Maximum - Minimum), 0, 1) * width;
        var (origin, value) = (At(Origin), At(Value));
        var (from, to) = (Math.Min(origin, value), Math.Max(origin, value));
        if (to > from)
            drawing.DrawRoundedRectangle(Fill, null, new Rect(from, 0, to - from, height), radius, radius);
        drawing.DrawRectangle(Mark, null, new Rect(origin - 1, -3, 2, height + 6));
    }

    private static DependencyProperty Register<T>(string name, T fallback) =>
        DependencyProperty.Register(name, typeof(T), typeof(SliderFill), new FrameworkPropertyMetadata(fallback, FrameworkPropertyMetadataOptions.AffectsRender));
}
