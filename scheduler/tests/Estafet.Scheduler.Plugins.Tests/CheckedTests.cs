namespace Estafet.Scheduler.Plugins.Tests;

public sealed class CheckedTests
{
    [Fact]
    public void The_next_step_gets_correct_data() => Assert.Equal(
        new Checked<string>.Valid("7"),
        new Checked<int>.Valid(7).AndThen<string>(value => new Checked<string>.Valid($"{value}")));

    [Fact]
    public void Incorrect_data_keeps_its_reason_and_has_no_next_step() => Assert.Equal(
        new Checked<string>.NotValid("It is red."),
        new Checked<int>.NotValid("It is red.").AndThen<string>(_ =>
            throw new InvalidOperationException("There is no data.")));
}
