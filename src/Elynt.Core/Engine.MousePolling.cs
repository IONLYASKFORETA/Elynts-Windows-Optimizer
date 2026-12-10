using Elynt.Core.Checks;

namespace Elynt.Core;

/// <summary>
/// The mouse polling test's result. The window measures it, as Raw Input needs the user's desktop, and the Engine only
/// keeps it for the whole PC, so PC checks shows it and the test counts as run.
/// </summary>
public partial interface IEngine
{
    /// <summary>Keeps the mouse polling test's result the window measured, in place of the last one. Changes nothing on the PC.</summary>
    MousePollingResult SaveMousePolling(MousePollingResult result);
}

public sealed partial class Engine
{
    public MousePollingResult SaveMousePolling(MousePollingResult result)
    {
        _testResults.Update(results => results with { MousePolling = result });
        return result;
    }
}
