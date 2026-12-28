using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

/// <summary>
/// A small model of a factory with random delays and rejected parts. It knows where each part is, and it
/// refuses an order that is not possible, for example to an occupied place.
/// </summary>
internal sealed class FakeFactory
{
    private readonly RunFile _run;
    private readonly IRunClock _clock;
    private readonly int _seed;
    private readonly Dictionary<string, string> _parts;
    private readonly Dictionary<string, Car> _cars;
    private readonly Dictionary<int, Car> _transports = [];
    private readonly HashSet<string> _busy = [];

    /// <param name="run">The factory and the scenario.</param>
    /// <param name="clock">The clock of the run.</param>
    /// <param name="seed">The same seed gives the same delays and the same rejected parts.</param>
    public FakeFactory(RunFile run, IRunClock clock, int seed)
    {
        (_run, _clock, _seed) = (run, clock, seed);
        _parts = run.Parts.ToDictionary(part => part.Start, part => part.Name);
        _cars = (run.Fleet?.Vehicles ?? []).ToDictionary(
            vehicle => vehicle.Name,
            vehicle => new Car(
                vehicle.Name, run.Places.Single(place => place.Name == vehicle.Start).Area));
        Devices = new DeviceSet(
            run.Arms.ToDictionary(arm => arm.Name, IArm (arm) => new Device(this, arm.Name)),
            run.Machines.ToDictionary(
                machine => machine.Name, IMachine (machine) => new Device(this, machine.Name)),
            run.StorageRobots.ToDictionary(
                robot => robot.Name, IStorageRobot (robot) => new Device(this, robot.Name)),
            run.Fleet is null
                ? []
                : new Dictionary<string, IFleetManager>
                {
                    [run.Fleet.Manager.Name] = new Device(this, run.Fleet.Manager.Name),
                });
    }

    public DeviceSet Devices { get; }

    /// <summary>The parts that a machine rejected.</summary>
    public HashSet<string> Rejected { get; } = [];

    /// <summary>The first order that was not possible, or null.</summary>
    public string? Error { get; private set; }

    /// <summary>Returns the place of a part.</summary>
    public string PlaceOf(string part) => _parts.Single(entry => entry.Value == part).Key;

    /// <summary>The place of a part on a vehicle is the dock, and each vehicle has its own docks.</summary>
    private static string DockOf(Car car) => $"dock of {car.Name} in {car.Area}";

    /// <summary>The delay belongs to the order, so the other orders do not change it.</summary>
    private Random RandomOf(int order) => new((_seed * 10007) + order);

    private void Check(bool isPossible, string problem) =>
        Error ??= isPossible ? null : $"{problem} at {_clock.Now}";

    private async Task<OrderReport> DoAsync(
        string device,
        int order,
        TimeSpan time,
        Action<OrderReport> onReport,
        Func<OrderReport, OrderReport> atEnd,
        OrderReport? first = null)
    {
        Check(_busy.Add(device), $"{device} got order {order} before it was free");
        using IClockHold hold = _clock.Hold();
        TimeSpan start = _clock.Now;
        Random random = RandomOf(order);
        TimeSpan end = start + (time * (random.Next(10) == 0
            ? 1 + (5 * random.NextDouble())
            : 0.9 + (0.2 * random.NextDouble())));
        OrderReport running = (first ?? new OrderReport(OrderState.Running)) with
        {
            AcceptedAt = start,
            ExpectedEnd = random.Next(2) == 0 ? end : null,
        };
        onReport(running);
        await hold.WaitUntilAsync(end, CancellationToken.None);
        _ = _busy.Remove(device);
        OrderReport last = atEnd(running with
        {
            State = OrderState.Done,
            EndedAt = end,
            ExpectedEnd = null,
        });
        onReport(last);
        return last;
    }

    private Task<OrderReport> CarryAsync(
        string device, int order, string part, string from, string to, TimeSpan time,
        Action<OrderReport> onReport)
    {
        Check(_parts.GetValueOrDefault(from) == part, $"{from} does not have the part {part}");
        Check(!_busy.Contains(from), $"{device} takes the part {part} out of the busy {from}");
        Check(!_parts.ContainsKey(to), $"{to} is not free for the part {part}");
        // The place stays occupied until the end of the movement.
        _parts[to] = part;
        return DoAsync(device, order, time, onReport, last =>
        {
            _ = _parts.Remove(from);
            return last;
        });
    }

    private async Task<OrderReport> BringAsync(TransportOrder order, Action<OrderReport> onReport)
    {
        Car[] free = [.. _cars.Values.Where(car => !car.IsBusy)];
        if (free.Length == 0)
        {
            Check(false, $"No vehicle is free for order {order.Number}");
            return OrderReport.Failed("No vehicle is free.");
        }

        // The fleet manager selects a vehicle, which can be a different one than in the plan.
        Car car = free[order.Number % free.Length];
        car.IsBusy = true;
        _transports.Add(order.Number, car);
        TimeSpan time = car.Area == order.StartArea
            ? TimeSpan.Zero
            : TripTime(car.Area, order.StartArea);
        car.Area = order.StartArea;
        return await DoAsync(
            car.Name, order.Number, time, onReport, last => last, ReportOf(car));
    }

    private async Task<OrderReport> DriveAsync(TransportOrder order, Action<OrderReport> onReport)
    {
        Car car = _transports[order.Number];
        string start = DockOf(car);
        Check(_parts.GetValueOrDefault(start) == order.Part, $"{car.Name} drives without {order.Part}");
        _ = _parts.Remove(start);
        TimeSpan time = TripTime(car.Area, order.EndArea);
        car.Area = order.EndArea;
        _parts[DockOf(car)] = order.Part;
        return await DoAsync(car.Name, order.Number, time, onReport, last => last, ReportOf(car));
    }

    private Task<OrderReport> ReleaseAsync(TransportOrder order)
    {
        Car car = _transports[order.Number];
        Check(!_parts.ContainsKey(DockOf(car)), $"{car.Name} leaves with the part {order.Part}");
        car.IsBusy = false;
        return Task.FromResult(ReportOf(car) with
        {
            State = OrderState.Done,
            AcceptedAt = _clock.Now,
            EndedAt = _clock.Now,
        });
    }

    private TimeSpan TripTime(string start, string end) => _run.Fleet?.TripTime(start, end)
        ?? throw new InvalidOperationException($"There is no way from {start} to {end}.");

    private static OrderReport ReportOf(Car car) =>
        new(OrderState.Running, Vehicle: car.Name, Place: DockOf(car));

    private Task<OrderReport> ProcessAsync(
        string machine, ProcessOrder order, Action<OrderReport> onReport)
    {
        Check(
            _parts.GetValueOrDefault(machine) == order.Part, $"{machine} does not have {order.Part}");
        Machine type = _run.Machines.Single(other => other.Name == machine);
        TimeSpan time = _run.Programs.Single(program =>
            program.MachineType == type.Type && program.Number == order.Program).Duration;
        bool isRejected = RandomOf(order.Number).Next(15) == 0;
        return DoAsync(machine, order.Number, time, onReport, last =>
        {
            if (isRejected)
            {
                _ = Rejected.Add(order.Part);
            }

            return last with { Result = isRejected ? PartResult.Rejected : PartResult.Accepted };
        });
    }

    private sealed class Car(string name, string area)
    {
        public string Name { get; } = name;

        public string Area { get; set; } = area;

        public bool IsBusy { get; set; }
    }

    private sealed class Device(FakeFactory factory, string name)
        : IArm, IMachine, IStorageRobot, IFleetManager
    {
        public string Name => name;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        public Task WaitUntilReadyAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<OrderReport> MoveAsync(
            MoveOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
            factory.CarryAsync(
                name, order.Number, order.Part, order.From, order.To, factory._run.PlannedArmMove,
                onReport);

        public Task<OrderReport> ProcessAsync(
            ProcessOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
            factory.ProcessAsync(name, order, onReport);

        public Task<OrderReport> StoreAsync(
            StorageOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
            factory.CarryAsync(
                name, order.Number, order.Part, Robot.Incoming, CellOf(order), Robot.PlannedMove,
                onReport);

        public Task<OrderReport> RetrieveAsync(
            StorageOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
            factory.CarryAsync(
                name, order.Number, order.Part, CellOf(order), Robot.Outgoing, Robot.PlannedMove,
                onReport);

        public Task<OrderReport> BringVehicleAsync(
            TransportOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
            factory.BringAsync(order, onReport);

        public Task<OrderReport> DriveAsync(
            TransportOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
            factory.DriveAsync(order, onReport);

        public Task<OrderReport> ReleaseVehicleAsync(
            TransportOrder order, Action<OrderReport> onReport, CancellationToken cancellationToken) =>
            factory.ReleaseAsync(order);

        private StorageRobot Robot => factory._run.StorageRobots.Single(robot => robot.Name == name);

        private string CellOf(StorageOrder order) => Robot.Cells
            .Single(cell => cell.Row == order.Row && cell.Column == order.Column).Place;
    }
}
