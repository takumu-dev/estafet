namespace Estafet.Scheduler.Plugins;

/// <summary>The result of a check of data that a person wrote.</summary>
/// <typeparam name="T">What the program makes from correct data.</typeparam>
public abstract record Checked<T>
{
    /// <summary>Continues with correct data. The reason of incorrect data stays the same.</summary>
    /// <typeparam name="TNext">What the next step makes.</typeparam>
    /// <param name="make">Makes or checks something with the data.</param>
    public abstract Checked<TNext> AndThen<TNext>(Func<T, Checked<TNext>> make);

    /// <summary>The data is correct.</summary>
    /// <param name="Value">What the program made from the data.</param>
    public sealed record Valid(T Value) : Checked<T>
    {
        /// <inheritdoc/>
        public override Checked<TNext> AndThen<TNext>(Func<T, Checked<TNext>> make) => make(Value);
    }

    /// <summary>The data is not correct.</summary>
    /// <param name="Reason">One sentence that says what is wrong.</param>
    public sealed record NotValid(string Reason) : Checked<T>
    {
        /// <inheritdoc/>
        public override Checked<TNext> AndThen<TNext>(Func<T, Checked<TNext>> make) =>
            new Checked<TNext>.NotValid(Reason);
    }
}
