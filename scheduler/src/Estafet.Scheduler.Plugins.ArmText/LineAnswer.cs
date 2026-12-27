namespace Estafet.Scheduler.Plugins.ArmText;

/// <summary>What came back after a line of text.</summary>
internal abstract record LineAnswer
{
    /// <summary>The program at the other end answered.</summary>
    /// <param name="Text">The line without its end.</param>
    public sealed record Received(string Text) : LineAnswer;

    /// <summary>There is no answer, or it is not a line.</summary>
    /// <param name="Reason">What went wrong.</param>
    public sealed record Lost(string Reason) : LineAnswer;
}
