using Elynt.Core.Tweaks;

namespace Elynt.Core;

/// <summary>Advice the app can't apply itself (Xbox mode), shown only on PCs it fits.</summary>
public partial interface IEngine
{
    /// <summary>Every piece of advice that fits this PC, in page order. Advice that doesn't fit isn't listed at all.</summary>
    IReadOnlyList<AdviceView> ListAdvice();
}

public sealed partial class Engine
{
    public IReadOnlyList<AdviceView> ListAdvice() => GamingTweaks.Advice
        .Where(advice => advice.Applicability.WhyNot(system.System) is null)
        .Select(advice => new AdviceView(advice.Id, advice.Section, advice.Title, advice.Text, advice.Sources))
        .ToList();
}
