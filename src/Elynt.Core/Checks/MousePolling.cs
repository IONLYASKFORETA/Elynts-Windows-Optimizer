namespace Elynt.Core.Checks;

/// <summary>
/// The mouse polling test's last run. The window measures it, as Raw Input needs the user's desktop: two seconds of
/// mouse reports timed per device, the median gap between them giving each mouse's rate. The Engine only keeps it.
/// </summary>
/// <param name="RanAt">When the two seconds started.</param>
/// <param name="Mice">Each mouse that moved, the one with the most reports first.</param>
public sealed record MousePollingResult(DateTimeOffset RanAt, IReadOnlyList<MouseRate> Mice);

/// <summary>One mouse's rate.</summary>
/// <param name="Name">The mouse as Windows names it: "Logitech G502 HERO Gaming Mouse".</param>
/// <param name="Hz">Reports a second, from the median gap between them; null when it sent too few to tell.</param>
/// <param name="Reports">How many reports it sent in the two seconds.</param>
public sealed record MouseRate(string Name, double? Hz, int Reports);
