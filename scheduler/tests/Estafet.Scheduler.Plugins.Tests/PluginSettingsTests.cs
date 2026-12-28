using System.Text.Json;

namespace Estafet.Scheduler.Plugins.Tests;

public sealed class PluginSettingsTests
{
    private enum Speed
    {
        Slow,
        VeryFast,
    }

    [Fact]
    public void Settings_have_names_in_snake_case_and_times_in_seconds() => Assert.Equal(
        new Example(TimeSpan.FromSeconds(1.5), Speed.VeryFast),
        Assert.IsType<Checked<Example>.Valid>(
            Read("""{"ask_interval": 1.5, "arm_speed": "very_fast"}""")).Value);

    [Fact]
    public void A_setting_that_is_absent_has_its_standard_value() => Assert.Equal(
        new Example(TimeSpan.FromSeconds(2)),
        Assert.IsType<Checked<Example>.Valid>(Read("""{"ask_interval": 2}""")).Value);

    [Theory]
    [InlineData("""{"ask_interval": 1, "colour": "red"}""", "colour")]
    [InlineData("""{"ask_interval": "often"}""", "$.ask_interval")]
    [InlineData("""{"ask_interval": 1e300}""", "$.ask_interval")]
    [InlineData("""{"ask_interval": -1e300}""", "$.ask_interval")]
    [InlineData("""{"arm_speed": "slow"}""", "ask_interval")]
    [InlineData("null", "empty")]
    public void An_incorrect_setting_gives_a_reason_with_its_name(string settings, string name) =>
        Assert.Contains(
            name,
            Assert.IsType<Checked<Example>.NotValid>(Read(settings)).Reason,
            StringComparison.Ordinal);

    [Theory]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("0.5", true)]
    public void The_time_between_two_questions_is_above_0(string interval, bool isValid)
    {
        using var json = JsonDocument.Parse($$"""{"ask_interval": {{interval}}}""");

        Checked<AskExample> settings =
            PluginSettings.ReadWithAskInterval<AskExample>(json.RootElement);

        Assert.Equal(
            isValid
                ? new Checked<AskExample>.Valid(new AskExample(TimeSpan.FromSeconds(0.5)))
                : new Checked<AskExample>.NotValid("The setting ask_interval is not above 0."),
            settings);
    }

    private static Checked<Example> Read(string settings)
    {
        using var json = JsonDocument.Parse(settings);
        return PluginSettings.Read<Example>(json.RootElement);
    }

    private sealed record Example(TimeSpan AskInterval, Speed ArmSpeed = Speed.Slow);

    private sealed record AskExample(TimeSpan AskInterval) : IAskSettings;
}
