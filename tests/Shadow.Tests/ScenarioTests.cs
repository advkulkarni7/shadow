using Shadow.Runner;

namespace Shadow.Tests;

public sealed class ScenarioTests
{
    [Theory]
    [InlineData("checkout", true)]
    [InlineData("gold", true)]
    [InlineData("sample-100", true)]
    [InlineData("", false)]
    [InlineData("../checkout", false)]
    [InlineData("..\\checkout", false)]
    [InlineData("scenarios/checkout", false)]
    [InlineData("C:checkout", false)]
    [InlineData("Checkout", false)]
    [InlineData("checkout.json", false)]
    [InlineData("checkout\n", false)]
    [InlineData("-checkout", false)]
    public void Only_plain_lowercase_names_are_accepted(string name, bool valid) =>
        Assert.Equal(valid, Scenarios.IsValidName(name));

    [Fact]
    public void A_name_resolves_only_inside_scenarios_and_must_exist()
    {
        var root = Lab.FindRoot();
        Assert.Equal(Path.Combine(root, "scenarios", "checkout.json"), Scenarios.PathOf(root, "checkout"));
        Assert.Throws<ArgumentException>(() => Scenarios.PathOf(root, "../checkout"));
        Assert.Throws<FileNotFoundException>(() => Scenarios.PathOf(root, "no-such-scenario"));
    }
}
