using Elynt.Core.Tweaks;

namespace Elynt.Core;

/// <summary>Advice the app can't apply itself (Xbox mode, Intel's shared GPU memory), shown only on PCs it fits.</summary>
public partial interface IEngine
{
    /// <summary>
    /// Every piece of advice that fits this PC, in page order: a page's own advice, and its tweak groups' notes (Gaming's
    /// Network). Advice that doesn't fit isn't listed at all.
    /// </summary>
    IReadOnlyList<AdviceView> ListAdvice();
}

public sealed partial class Engine
{
    public IReadOnlyList<AdviceView> ListAdvice() => GamingTweaks.Advice
        .Concat(IntelDriverTweaks.Advice)
        .Concat(NetworkTweaks.Advice)
        .Where(advice => advice.Applicability.WhyNot(system.System) is null)
        .Select(advice => advice.View)
        .ToList();
}
