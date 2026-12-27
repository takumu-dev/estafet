using System.Net;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.RestConnections;

/// <summary>What came back after a question to a device.</summary>
/// <typeparam name="T">The data that the device gives.</typeparam>
public abstract record RestAnswer<T>
{
    /// <summary>The device gave the data.</summary>
    /// <param name="Body">The data.</param>
    /// <param name="Status">The status of the answer. Its number is from 200 to 299.</param>
    public sealed record Received(T Body, HttpStatusCode Status) : RestAnswer<T>;

    /// <summary>There is no data, so the connection for the order ends.</summary>
    /// <param name="End">A lost connection, or a failed order because the device refused it.</param>
    public sealed record NotReceived(ConnectionEnd End) : RestAnswer<T>;
}
