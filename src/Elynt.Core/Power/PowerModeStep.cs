using Elynt.Core.Journal;
using Elynt.Core.Tweaks;

namespace Elynt.Core.Power;

/// <summary>
/// The power modes of Windows' power slider: overlay schemes Windows lays over the Balanced plan
/// (Microsoft Learn, "Customize the Windows performance power slider").
/// </summary>
public static class PowerModes
{
    /// <summary>The slider's middle: no overlay.</summary>
    public static readonly Guid Balanced = Guid.Empty;

    public static readonly Guid BestPowerEfficiency = new("961cc777-2547-4f9d-8174-7d86181b8a7a");

    public static readonly Guid BestPerformance = new("ded574b5-45a0-4f42-8737-46345c09c238");

    /// <summary>Windows' own plans that hide the slider, so no power mode applies while one of them is active.</summary>
    public static IReadOnlyList<Guid> PlansWithoutModes { get; } =
        [PowerPlans.HighPerformance, PowerPlans.PowerSaver, PowerPlans.ElyntUltimatePerformance];

    public static string Name(Guid mode) =>
        mode == Balanced ? "Balanced" : mode == BestPowerEfficiency ? "Best power efficiency" : mode == BestPerformance ? "Best performance" : mode.ToString();
}

/// <summary>
/// A tweak step that sets Windows' power mode, plugged in and on battery, keeping the active plan. The power mode only
/// exists on the Balanced plan, so the step doesn't fit while a plan that hides it is active.
/// </summary>
public sealed record PowerModeStep(Guid Mode) : TweakStep
{
    public override ChangeTarget Target => new PowerModeTarget(Mode);

    public override string DescribeChange() =>
        $"Set the power mode (Windows' power slider) to {PowerModes.Name(Mode)} plugged in and on battery: the overlay " +
        $"scheme {Mode} on top of the Balanced plan";

    public override string? WhyNotHere(SystemAdapters system)
    {
        try
        {
            var active = PowerPlanStep.Power(system).GetActive();
            return PowerModes.PlansWithoutModes.Contains(active)
                ? "Windows only has power modes on the Balanced power plan, and another plan is active. Set the power plan to Windows default first."
                : null;
        }
        catch (Exception ex)
        {
            // Listing tweaks must never throw: a plan that can't be read means the mode can't be checked either.
            return $"The active power plan can't be read on this PC: {ex.Message}";
        }
    }

    public override bool IsApplied(SystemAdapters system)
    {
        var power = PowerPlanStep.Power(system);
        return power.GetMode(PowerSource.Ac) == Mode && power.GetMode(PowerSource.Dc) == Mode;
    }

    public override StepRecord Capture(SystemAdapters system)
    {
        var power = PowerPlanStep.Power(system);
        return new PowerModeRecord(power.GetMode(PowerSource.Ac), power.GetMode(PowerSource.Dc), Mode);
    }

    public override void Apply(SystemAdapters system)
    {
        var power = PowerPlanStep.Power(system);
        power.SetMode(PowerSource.Ac, Mode);
        power.SetMode(PowerSource.Dc, Mode);
    }
}

/// <summary>The power modes, plugged in and on battery, before the app set <paramref name="After"/>.</summary>
public sealed record PowerModeRecord(Guid BeforeAc, Guid BeforeDc, Guid After) : StepRecord
{
    /// <summary>The power mode is the PC's, whoever is signed in.</summary>
    public override bool AffectsEveryAccount() => true;

    public override string? FindConflict(SystemAdapters system)
    {
        var power = PowerPlanStep.Power(system);
        var ac = power.GetMode(PowerSource.Ac);
        var dc = power.GetMode(PowerSource.Dc);
        return (ac == After || ac == BeforeAc) && (dc == After || dc == BeforeDc)
            ? null
            : $"Something else changed the power mode since the app set it to {PowerModes.Name(After)}. It is now " +
              $"{PowerModes.Name(ac)} plugged in and {PowerModes.Name(dc)} on battery.";
    }

    public override void Undo(SystemAdapters system)
    {
        var power = PowerPlanStep.Power(system);
        power.SetMode(PowerSource.Ac, BeforeAc);
        power.SetMode(PowerSource.Dc, BeforeDc);
    }
}
