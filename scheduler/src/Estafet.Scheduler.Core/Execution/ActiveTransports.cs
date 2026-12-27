using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Execution;

/// <summary>
/// Remembers the transport of each part. All steps of a transport have the same order number, and the
/// arms need the dock that the fleet manager selected.
/// </summary>
internal sealed class ActiveTransports
{
    private readonly Dictionary<string, int> _numbers = [];
    private readonly Dictionary<string, string> _docks = [];

    /// <summary>Returns the number of the transport to which a step belongs. A step that starts a new
    /// order has none.</summary>
    public int? NumberOf(PlannedStep step) =>
        step is TransportStep { Task: not TransportTask.BringVehicle }
            ? _numbers[step.Part]
            : null;

    /// <summary>Remembers the number of a step that starts a transport.</summary>
    public void Start(PlannedStep step, int number)
    {
        if (step is TransportStep)
        {
            _numbers[step.Part] = number;
        }
    }

    /// <summary>Remembers the place of the vehicle at the end of a step.</summary>
    public void End(PlannedStep step, OrderReport report)
    {
        if (step is TransportStep && report.Place is string dock)
        {
            _docks[step.Part] = dock;
        }
    }

    /// <summary>Returns the dock where the vehicle with this part is.</summary>
    public string DockOf(string part) => _docks[part];
}
