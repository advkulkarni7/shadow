using Shadow.Runner;

namespace Shadow.Tests;

public sealed class VerdictTests
{
    [Theory]
    [InlineData("Passed", "Passed", "Passed")]
    [InlineData("Passed", "Inconclusive", "Inconclusive")]
    [InlineData("Inconclusive", "Blocked", "Blocked")]
    [InlineData("Blocked", "Passed", "Blocked")]
    public void Blocked_beats_inconclusive_which_beats_passed(string first, string second, string run) =>
        Assert.Equal(run, Experiment.RunVerdict([first, second]));
}
