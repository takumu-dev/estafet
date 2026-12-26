namespace Estafet.Scheduler.Plugins;

/// <summary>The result of a check of data that a person wrote.</summary>
/// <typeparam name="T">What the program makes from correct data.</typeparam>
public abstract record Checked<T>
{
    /// <summary>The data is correct.</summary>
    /// <param name="Value">What the program made from the data.</param>
    public sealed record Valid(T Value) : Checked<T>;

    /// <summary>The data is not correct.</summary>
    /// <param name="Reason">One sentence that says what is wrong.</param>
    public sealed record NotValid(string Reason) : Checked<T>;
}
