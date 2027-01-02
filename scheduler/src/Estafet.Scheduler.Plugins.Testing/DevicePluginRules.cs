using System.Text.Json;

namespace Estafet.Scheduler.Plugins.Testing;

/// <summary>
/// The standard tests for all plugins. A test class of a plugin gets them when it inherits from
/// <see cref="ArmPluginRules{TPlugin}"/>, <see cref="MachinePluginRules{TPlugin}"/>,
/// <see cref="StorageRobotPluginRules{TPlugin}"/> or <see cref="FleetManagerPluginRules{TPlugin}"/>.
/// The plugin needs more tests for the words of its own API.
/// </summary>
/// <typeparam name="TDevice">What the plugin connects to.</typeparam>
public abstract class DevicePluginRules<TDevice> : IAsyncLifetime
    where TDevice : IDevice
{
    private const int _order = 7;
    private static readonly TimeSpan _connectionLimit = TimeSpan.FromSeconds(30);
    // A plugin that waits only for a longer time is busy, and this time is the limit for its work.
    private static readonly TimeSpan _longestShortWait = TimeSpan.FromSeconds(5);
    // How much real time one test waits for a busy plugin.
    private static readonly TimeSpan _busyLimit = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _longestStep = TimeSpan.FromMilliseconds(20);
    private readonly WatchedTime _realTime = new();
    private readonly JumpingClock _clock = new();
    private readonly IDevicePlugin _plugin;
    private readonly List<OrderReport> _reports = [];
    private TimeSpan _busyTime;
    private TestDevice? _program;
    private TDevice? _device;

    private protected DevicePluginRules(IDevicePlugin plugin) => _plugin = plugin;

    /// <summary>
    /// The product that these tests use. A plugin whose products have different APIs has one test
    /// class for each API, and each class gives a different product here.
    /// </summary>
    protected virtual DeviceProduct Product => Products[0];

    /// <summary>The products that the plugin has for this kind of device.</summary>
    private protected abstract IReadOnlyList<DeviceProduct> Products { get; }

    private protected static CancellationToken Cancellation =>
        TestContext.Current.CancellationToken;

    private protected TestDevice Program => _program ?? throw new InvalidOperationException("Not started.");

    private protected TDevice Device => _device ?? throw new InvalidOperationException("Not connected.");

    /// <summary>How much real time a step of a test can need.</summary>
    private protected static TimeSpan Patience { get; } = TimeSpan.FromSeconds(10);

    /// <summary>Starts a device program and connects the plugin to it.</summary>
    public async ValueTask InitializeAsync()
    {
        _program = await StartDeviceAsync();
        Checked<TDevice> device = Connect(_program.Address, "{}");
        if (device is Checked<TDevice>.NotValid(string reason))
        {
            Assert.Fail($"The plugin refused the test device: {reason}");
        }

        _device = Assert.IsType<Checked<TDevice>.Valid>(device).Value;
    }

    /// <summary>Closes the connection and stops the device program.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_device is not null)
        {
            await _device.DisposeAsync();
        }

        if (_program is not null)
        {
            await _program.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>The name goes into the factory file, so it has the form of all names there.</summary>
    [Fact]
    public void The_name_of_the_plugin_has_only_small_letters_digits_and_hyphens() =>
        Assert.Matches("^[a-z][a-z0-9-]*$", _plugin.Name);

    /// <summary>The scheduler refuses a product that is not in this list.</summary>
    [Fact]
    public void Each_product_has_a_vendor_and_a_model()
    {
        Assert.NotEmpty(Products);
        Assert.All(Products, product =>
        {
            Assert.False(string.IsNullOrWhiteSpace(product.Vendor), "The vendor is empty.");
            Assert.False(string.IsNullOrWhiteSpace(product.Model), "The model is empty.");
        });
    }

    /// <summary>The scheduler asks the plugin only for the products in its list.</summary>
    [Fact]
    public void The_product_of_these_tests_is_in_the_list_of_the_plugin() =>
        Assert.Contains(Product, Products);

    /// <summary>The scheduler finds a device by its name.</summary>
    [Fact]
    public void The_device_has_the_name_from_the_factory_file() =>
        Assert.Equal("device-1", Device.Name);

    /// <summary>An incorrect address must stop the start, and not the run.</summary>
    [Fact]
    public void An_empty_address_is_refused_with_a_reason() => AssertRefused(Connect("", "{}"));

    /// <summary>A setting with an incorrect name would otherwise have no effect.</summary>
    [Fact]
    public void An_unknown_setting_is_refused_with_a_reason() =>
        AssertRefused(Connect(Program.Address, """{"no_such_setting": 1}"""));

    /// <summary>The run starts when all devices are ready.</summary>
    [Fact]
    public async Task The_device_is_ready_when_it_answers()
    {
        Program.Disconnect();
        Task ready = Device.WaitUntilReadyAsync(Cancellation);
        await LetTimePassAsync(ready, seconds: 60);
        Assert.False(ready.IsCompleted, "The device is ready, but it did not answer.");

        Program.Reconnect();

        await LetTimePassAfterReconnectAsync(ready);
        await ready.WaitAsync(Patience, Cancellation);
    }

    /// <summary>The scheduler needs each state, and exactly one last state.</summary>
    [Fact]
    public async Task An_order_reports_its_states_until_it_is_done()
    {
        Task<OrderReport> order = await StartOrderAsync();

        Program.Show(OrderState.Done);

        OrderReport last = await order.WaitAsync(Patience, Cancellation);
        Assert.Equal(OrderState.Done, last.State);
        AssertOneLastReport(last);
    }

    /// <summary>The clock of a fast run would otherwise stand still without an end.</summary>
    [Fact]
    public async Task No_work_holds_the_clock_after_the_order()
    {
        Task<OrderReport> order = await StartOrderAsync();

        Program.Show(OrderState.Done);

        _ = await order.WaitAsync(Patience, Cancellation);
        Assert.Equal(0, _clock.Holds);
    }

    /// <summary>People see the reason on the web page.</summary>
    [Fact]
    public async Task A_failed_order_has_a_reason()
    {
        Task<OrderReport> order = await StartOrderAsync();

        Program.Show(OrderState.Failed);

        OrderReport last = await order.WaitAsync(Patience, Cancellation);
        AssertFailed(last);
        AssertOneLastReport(last);
    }

    /// <summary>The device answered, so a repeat of the order cannot help.</summary>
    [Fact]
    public async Task A_refused_order_is_failed_and_is_not_sent_again()
    {
        Program.RefuseOrders();

        AssertFailed(await EndOfAsync(SendAsync(Cancellation)));

        Assert.Equal([_order], Program.OrderNumbers);
    }

    /// <summary>A robot must not move two times because of a problem with the network.</summary>
    [Fact]
    public async Task An_order_continues_with_the_same_number_after_a_lost_connection()
    {
        Task<OrderReport> order = await StartOrderAsync();
        Program.Disconnect();
        await LetTimePassAsync(order, seconds: 5);
        Assert.False(
            order.IsCompleted, $"The order ended with the connection. Last report: {Reports()[^1]}");
        Program.Show(OrderState.Done);

        Program.Reconnect();

        await LetTimePassAfterReconnectAsync(order);
        OrderReport last = await order.WaitAsync(Patience, Cancellation);
        Assert.Equal(OrderState.Done, last.State);
        AssertOneLastReport(last);
        Assert.All(Program.OrderNumbers, number => Assert.Equal(_order, number));
    }

    /// <summary>The run then stops with an error, and does not wait without an end.</summary>
    [Fact]
    public async Task An_order_is_failed_after_30_seconds_without_a_connection()
    {
        Task<OrderReport> order = await StartOrderAsync();
        DateTimeOffset start = _realTime.GetUtcNow();

        Program.Disconnect();

        await LetTimePassAsync(order, seconds: 500);
        AssertFailed(await order.WaitAsync(Patience, Cancellation));
        // A plugin needs some more time to see the problem, and between two tries.
        Assert.InRange(
            _realTime.GetUtcNow() - start, _connectionLimit, 2 * _connectionLimit);
    }

    /// <summary>The clock of a fast run stands still until the answer, so only a limit in real time
    /// can end this wait.</summary>
    [Fact]
    public async Task An_order_is_failed_when_the_device_comes_back_without_an_answer()
    {
        Task<OrderReport> order = await StartOrderAsync();
        DateTimeOffset start = _realTime.GetUtcNow();
        Program.Disconnect();
        await LetTimePassAsync(order, seconds: 2);

        Program.ReconnectWithoutAnswers();

        await LetTimePassWithoutAnswersAsync(order, seconds: 500);
        AssertFailed(await order.WaitAsync(Patience, Cancellation));
        // A plugin needs some more time to see the problem, and between two tries.
        Assert.InRange(
            _realTime.GetUtcNow() - start, _connectionLimit, 2 * _connectionLimit);
        Assert.Equal(0, _clock.Holds);
    }

    /// <summary>The scheduler does not wait for an order that takes too long.</summary>
    [Fact]
    public async Task An_abort_ends_the_wait_for_an_order()
    {
        using CancellationTokenSource abort = new();
        Task<OrderReport> order = await StartOrderAsync(abort.Token);

        await abort.CancelAsync();

        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => order.WaitAsync(Patience, Cancellation));
    }

    /// <summary>Starts a program that speaks the API of the device. Each test gets a new one.
    /// </summary>
    protected abstract Task<TestDevice> StartDeviceAsync();

    private protected abstract Checked<TDevice> Connect(DeviceEntry device, PluginServices services);

    private protected abstract Task<OrderReport> SendAsync(
        TDevice device, int order, Action<OrderReport> onReport, CancellationToken cancellationToken);

    private static void AssertRefused(Checked<TDevice> result) =>
        Assert.NotEmpty(Assert.IsType<Checked<TDevice>.NotValid>(result).Reason);

    private static void AssertFailed(OrderReport last)
    {
        Assert.Equal(OrderState.Failed, last.State);
        Assert.False(string.IsNullOrWhiteSpace(last.Failure), "The failure has no reason.");
    }

    /// <summary>The plugin makes a pause before its next try, or its work has a short time limit. After
    /// a short limit, it tries again, so the time can move.</summary>
    private bool IsShortWait => _realTime.ShortestWait <= _longestShortWait;

    private Checked<TDevice> Connect(string address, string settings)
    {
        using var json = JsonDocument.Parse(settings);
        return Connect(
            new DeviceEntry("device-1", Product, address, json.RootElement.Clone()),
            new PluginServices(_clock, _realTime));
    }

    /// <summary>Sends an order, and waits until the plugin reports that it runs.</summary>
    private async Task<Task<OrderReport>> StartOrderAsync(CancellationToken? abort = null)
    {
        Program.Show(OrderState.Running);
        Task<OrderReport> order = SendAsync(abort ?? Cancellation);
        bool isRunning = false;
        await LetNormalTimePassUntilAsync(() =>
        {
            isRunning = Reports().Any(report => report.State is OrderState.Running);
            return isRunning || order.IsCompleted;
        });
        Assert.True(
            isRunning,
            order.IsCompleted
                ? "The order ended before it was running."
                : "The plugin did not report that the order runs.");
        return order;
    }

    /// <summary>Waits for the end of an order that starts now.</summary>
    private protected async Task<OrderReport> EndOfAsync(Task<OrderReport> work)
    {
        await LetNormalTimePassUntilAsync(() => work.IsCompleted);
        Assert.True(work.IsCompleted, $"The work did not end in {Patience.TotalSeconds} seconds.");
        return await work;
    }

    /// <summary>Moves the time at its normal speed until the condition is true, or until the end of
    /// <see cref="Patience"/>. The first try of a plugin can fail, for example because a network needs
    /// some time to find the device. The plugin then makes a pause before its next try.</summary>
    private async Task LetNormalTimePassUntilAsync(Func<bool> isTrue)
    {
        long start = TimeProvider.System.GetTimestamp();
        TimeSpan passed = TimeSpan.Zero;
        while (!isTrue() && passed < Patience)
        {
            await Task.Delay(1, Cancellation);
            TimeSpan now = TimeProvider.System.GetElapsedTime(start);
            TimeSpan step = now - passed;
            // The time must not jump to a limit of the plugin when the computer stood still.
            _realTime.Advance(step < _longestStep ? step : _longestStep);
            passed = now;
        }
    }

    private Task<OrderReport> SendAsync(CancellationToken cancellationToken) =>
        SendAsync(Device, _order, Receive, cancellationToken);

    private void Receive(OrderReport report)
    {
        lock (_reports)
        {
            _reports.Add(report);
        }
    }

    private List<OrderReport> Reports()
    {
        lock (_reports)
        {
            return [.. _reports];
        }
    }

    private void AssertOneLastReport(OrderReport last)
    {
        List<OrderReport> reports = Reports();
        Assert.Equal(last, reports[^1]);
        _ = Assert.Single(reports, report => report.IsFinal);
    }

    /// <summary>Moves the time of the computer for the plugin, until the work ends. The time stands
    /// still while the plugin is busy with a new connection, because a slow computer needs more real
    /// time for it.</summary>
    private async Task LetTimePassAsync(Task work, int seconds)
    {
        for (int second = 0; second < seconds && !work.IsCompleted; second++)
        {
            await WaitUntilAsync(() => work.IsCompleted || IsShortWait);
            await PassOneSecondAsync(work, realTime: TimeSpan.FromMilliseconds(20));
        }
    }

    /// <summary>Moves the time slowly. A busy computer can need some real seconds until a device
    /// answers again, and the plugin must not come to its limit before that.</summary>
    private async Task LetTimePassAfterReconnectAsync(Task work)
    {
        for (int second = 0; second < 100 && !work.IsCompleted; second++)
        {
            await PassOneSecondAsync(work, realTime: TimeSpan.FromMilliseconds(200));
            await WaitUntilAsync(() => work.IsCompleted || IsShortWait);
        }
    }

    /// <summary>Moves the time while a device is connected but does not answer. The plugin then waits
    /// only for a time limit.</summary>
    private async Task LetTimePassWithoutAnswersAsync(Task work, int seconds)
    {
        for (int second = 0; second < seconds && !work.IsCompleted; second++)
        {
            await PassOneSecondAsync(work, realTime: TimeSpan.FromMilliseconds(20));
            await WaitUntilAsync(() => work.IsCompleted || _realTime.ShortestWait is not null);
        }
    }

    private async Task PassOneSecondAsync(Task work, TimeSpan realTime)
    {
        _realTime.Advance(TimeSpan.FromSeconds(1));
        _ = await Task.WhenAny(work, Task.Delay(realTime, Cancellation));
    }

    /// <summary>Waits until the plugin is ready for more time. A plugin can also work without a wait
    /// that the test can see. Then the time moves without this signal after <see cref="_busyLimit"/>.
    /// </summary>
    private async Task WaitUntilAsync(Func<bool> isReady)
    {
        long start = TimeProvider.System.GetTimestamp();
        while (!isReady() && _busyTime + TimeProvider.System.GetElapsedTime(start) < _busyLimit)
        {
            await Task.Delay(1, Cancellation);
        }

        _busyTime += TimeProvider.System.GetElapsedTime(start);
    }
}

/// <summary>The standard tests for the plugin of an arm.</summary>
/// <typeparam name="TPlugin">The plugin.</typeparam>
public abstract class ArmPluginRules<TPlugin>() : DevicePluginRules<IArm>(new TPlugin())
    where TPlugin : IArmPlugin, new()
{
    private readonly TPlugin _plugin = new();

    private protected override IReadOnlyList<DeviceProduct> Products => _plugin.Arms;

    private protected override Checked<IArm> Connect(DeviceEntry device, PluginServices services) =>
        _plugin.ConnectArm(device, services);

    private protected override Task<OrderReport> SendAsync(
        IArm device,
        int order,
        Action<OrderReport> onReport,
        CancellationToken cancellationToken) =>
        device.MoveAsync(
            new MoveOrder(order, "B1", "waiting-1", "machine-1"), onReport, cancellationToken);
}

/// <summary>The standard tests for the plugin of a machine.</summary>
/// <typeparam name="TPlugin">The plugin.</typeparam>
public abstract class MachinePluginRules<TPlugin>() : DevicePluginRules<IMachine>(new TPlugin())
    where TPlugin : IMachinePlugin, new()
{
    private readonly TPlugin _plugin = new();

    private protected override IReadOnlyList<DeviceProduct> Products => _plugin.Machines;

    private protected override Checked<IMachine> Connect(
        DeviceEntry device, PluginServices services) => _plugin.ConnectMachine(device, services);

    private protected override Task<OrderReport> SendAsync(
        IMachine device,
        int order,
        Action<OrderReport> onReport,
        CancellationToken cancellationToken) =>
        device.ProcessAsync(new ProcessOrder(order, "B1", 1), onReport, cancellationToken);
}

/// <summary>The standard tests for the plugin of a storage robot. The tests that are the same for all
/// devices put a part into a cell.</summary>
/// <typeparam name="TPlugin">The plugin.</typeparam>
public abstract class StorageRobotPluginRules<TPlugin>()
    : DevicePluginRules<IStorageRobot>(new TPlugin())
    where TPlugin : IStorageRobotPlugin, new()
{
    private static readonly StorageOrder _order = new(7, "B1", Row: 2, Column: 3);
    private readonly TPlugin _plugin = new();

    /// <summary>The way out of the rack is a different request.</summary>
    [Fact]
    public async Task A_part_also_comes_out_of_its_cell()
    {
        Program.Show(OrderState.Done);

        OrderReport last = await EndOfAsync(
            Device.RetrieveAsync(_order, _ => { }, Cancellation));

        Assert.Equal(OrderState.Done, last.State);
        Assert.Equal([_order.Number], Program.OrderNumbers);
    }

    private protected override IReadOnlyList<DeviceProduct> Products => _plugin.StorageRobots;

    private protected override Checked<IStorageRobot> Connect(
        DeviceEntry device, PluginServices services) =>
        _plugin.ConnectStorageRobot(device, services);

    private protected override Task<OrderReport> SendAsync(
        IStorageRobot device,
        int order,
        Action<OrderReport> onReport,
        CancellationToken cancellationToken) =>
        device.StoreAsync(_order with { Number = order }, onReport, cancellationToken);
}

/// <summary>The standard tests for the plugin of a fleet manager. The tests that are the same for all
/// devices use the first step of a transport.</summary>
/// <typeparam name="TPlugin">The plugin.</typeparam>
public abstract class FleetManagerPluginRules<TPlugin>()
    : DevicePluginRules<IFleetManager>(new TPlugin())
    where TPlugin : IFleetManagerPlugin, new()
{
    private static readonly TransportOrder _transport = new(7, "B1", "north", "south");
    private readonly TPlugin _plugin = new();

    /// <summary>The arm needs the place of the vehicle, and people want to know which one it is.
    /// </summary>
    [Fact]
    public async Task A_transport_has_three_steps_and_the_vehicle_waits_at_a_place_after_two_of_them()
    {
        Program.Show(OrderState.Done);

        OrderReport start = await EndOf(Device.BringVehicleAsync);
        OrderReport end = await EndOf(Device.DriveAsync);
        _ = await EndOf(Device.ReleaseVehicleAsync);

        Assert.All([start.Vehicle, start.Place, end.Vehicle, end.Place], Assert.NotNull);
        Assert.Equal(start.Vehicle, end.Vehicle);
        Assert.NotEqual(start.Place, end.Place);
        Assert.All(Program.OrderNumbers, number => Assert.Equal(_transport.Number, number));
    }

    /// <summary>When a part is rejected before the loading, the vehicle leaves without it.</summary>
    [Fact]
    public async Task A_transport_can_end_before_the_vehicle_gets_the_part()
    {
        Program.Show(OrderState.Done);

        _ = await EndOf(Device.BringVehicleAsync);
        _ = await EndOf(Device.ReleaseVehicleAsync);

        Assert.All(Program.OrderNumbers, number => Assert.Equal(_transport.Number, number));
    }

    /// <summary>People see on the web page when the part arrives.</summary>
    [Fact]
    public async Task A_vehicle_that_drives_has_an_expected_arrival()
    {
        Program.Show(OrderState.Running);
        TaskCompletionSource<OrderReport> running = new();
        using CancellationTokenSource abort = new();

        Task<OrderReport> order = Device.BringVehicleAsync(
            _transport,
            report =>
            {
                if (report.State is OrderState.Running)
                {
                    _ = running.TrySetResult(report);
                }
            },
            abort.Token);

        Assert.NotNull((await EndOfAsync(running.Task)).ExpectedEnd);
        await abort.CancelAsync();
        _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => order);
    }

    private protected override IReadOnlyList<DeviceProduct> Products => _plugin.FleetManagers;

    private protected override Checked<IFleetManager> Connect(
        DeviceEntry device, PluginServices services) =>
        _plugin.ConnectFleetManager(device, services);

    private protected override Task<OrderReport> SendAsync(
        IFleetManager device,
        int order,
        Action<OrderReport> onReport,
        CancellationToken cancellationToken) =>
        device.BringVehicleAsync(_transport with { Number = order }, onReport, cancellationToken);

    private async Task<OrderReport> EndOf(
        Func<TransportOrder, Action<OrderReport>, CancellationToken, Task<OrderReport>> step)
    {
        OrderReport last = await EndOfAsync(step(_transport, _ => { }, Cancellation));
        Assert.Equal(OrderState.Done, last.State);
        return last;
    }
}
