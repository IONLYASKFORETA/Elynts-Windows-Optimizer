using Elynt.Core.Measuring;

namespace Elynt.Core.Tests.Measuring;

/// <summary>
/// A verdict in words, one wording for Results' pills, the tray notes and an on-off test's end note, and what moved, for
/// a game (higher is better) and for This PC (lower is better).
/// </summary>
public sealed class VerdictWordsTests
{
    [Fact]
    public void Each_verdict_has_one_name()
    {
        Assert.Equal(
            ["Better", "Worse", "No clear difference", "Not enough play yet"],
            [VerdictWords.Of(Verdict.Better), VerdictWords.Of(Verdict.Worse), VerdictWords.Of(Verdict.NoClearDifference), VerdictWords.Of(Verdict.NotEnoughPlay)]);
    }

    [Fact]
    public void What_moved_comes_first_and_reads_up_for_a_game_and_down_for_This_PC()
    {
        Assert.Equal("1% lows up, average FPS about the same",
            VerdictWords.Moved([("average FPS", Verdict.NoClearDifference), ("1% lows", Verdict.Better)]));
        Assert.Equal("Programs running down, memory in use up, idle CPU not clear yet",
            VerdictWords.Moved([("programs running", Verdict.Better), ("memory in use", Verdict.Worse), ("idle CPU", null)], lowerIsBetter: true));
    }
}
