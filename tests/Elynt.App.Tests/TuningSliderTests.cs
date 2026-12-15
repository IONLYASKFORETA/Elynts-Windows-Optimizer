using System.ComponentModel;
using Elynt.App.ViewModels;
using Elynt.Core.Tuning;

namespace Elynt.App.Tests;

/// <summary>An Overclocking slider: its default point, which its fill starts from, and its box for an exact value.</summary>
public sealed class TuningSliderTests
{
    /// <summary>A core clock offset from −500 to 1000 MHz in steps of 5, default 0.</summary>
    private static TuningSliderViewModel CoreOffset(int current = 0) =>
        new(new TuningControl(GpuControls.CoreClockOffset, "Core clock offset", "MHz", -500, 1000, 5, Default: 0, current));

    [Fact]
    public void A_slider_knows_its_default_point_so_its_fill_starts_there_rather_than_at_the_left_end()
    {
        var slider = CoreOffset(current: 150);

        Assert.Equal((-500, 0, 150), (slider.Min, slider.Default, slider.Value));
        Assert.Equal("-500–1000 MHz, default 0", slider.RangeText);
    }

    [Fact]
    public void The_number_box_takes_an_exact_value_snapped_to_the_step_and_held_to_the_range()
    {
        var slider = CoreOffset();

        slider.ValueEntry = "152";
        var typed = (slider.Value, slider.ValueEntry);
        slider.ValueEntry = " -2000 ";
        var tooLow = (slider.Value, slider.ValueEntry);

        Assert.Equal((150, "150"), typed);
        Assert.Equal((-500, "-500"), tooLow);
        Assert.True(slider.IsChanged);
    }

    [Fact]
    public void Words_in_the_number_box_leave_the_value_and_the_box_shows_it_again()
    {
        var slider = CoreOffset(current: 100);
        var changed = new List<string?>();
        slider.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        slider.ValueEntry = "fast";

        Assert.Equal((100, "100", false), (slider.Value, slider.ValueEntry, slider.IsChanged));
        Assert.Contains(nameof(TuningSliderViewModel.ValueEntry), changed);
    }

    [Fact]
    public void Moving_the_slider_shows_the_new_value_in_the_number_box()
    {
        var slider = CoreOffset();
        var changed = new List<string?>();
        slider.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        slider.Value = 300;

        Assert.Equal("300", slider.ValueEntry);
        Assert.Contains(nameof(TuningSliderViewModel.ValueEntry), changed);
    }
}
