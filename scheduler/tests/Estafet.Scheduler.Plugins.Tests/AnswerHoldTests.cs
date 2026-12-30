using Estafet.Scheduler.Plugins.Testing;

namespace Estafet.Scheduler.Plugins.Tests;

public sealed class AnswerHoldTests
{
    private readonly JumpingClock _clock = new();

    [Fact]
    public void The_clock_stands_still_from_each_question_until_its_answer()
    {
        using AnswerHold hold = new(_clock);
        Assert.Equal(1, _clock.Holds);

        hold.Answered();
        hold.Answered();
        Assert.Equal(0, _clock.Holds);

        hold.Ask();
        hold.Ask();
        Assert.Equal(1, _clock.Holds);
    }

    [Fact]
    public void No_hold_remains_when_there_was_no_answer()
    {
        AnswerHold hold = new(_clock);

        hold.Dispose();

        Assert.Equal(0, _clock.Holds);
    }
}
