namespace Estafet.Scheduler.TcpConnections;

/// <summary>What came back after a question.</summary>
/// <typeparam name="T">The form of the answer.</typeparam>
public abstract record TcpAnswer<T>
{
    /// <summary>The program at the other end answered.</summary>
    /// <param name="Value">The answer.</param>
    public sealed record Received(T Value) : TcpAnswer<T>;

    /// <summary>There is no answer, or it does not have the correct form.</summary>
    /// <param name="Reason">What went wrong.</param>
    public sealed record Lost(string Reason) : TcpAnswer<T>;
}
