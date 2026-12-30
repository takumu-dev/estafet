using Estafet.Scheduler.Clocks;
using Estafet.Scheduler.Devices;
using Estafet.Scheduler.Execution;
using Estafet.Scheduler.History;
using Estafet.Scheduler.Logs;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;
using Estafet.Scheduler.WebApi;
using HotChocolate.AspNetCore;

namespace Estafet.Scheduler;

/// <summary>Connects all modules of the scheduler.</summary>
internal static class SchedulerApp
{
    /// <summary>A request of the web page needs four levels, and a deeper one is an error.</summary>
    private const int _maxDepth = 6;

    /// <summary>Adds all modules for one run.</summary>
    /// <param name="builder">The web server and the settings of the program.</param>
    /// <param name="run">The run.</param>
    /// <param name="clock">The clock of the run.</param>
    /// <param name="realTime">The time of the computer.</param>
    /// <param name="devices">The devices of the run.</param>
    /// <param name="numbers">Gives the numbers of the orders.</param>
    public static void AddModules(
        WebApplicationBuilder builder,
        RunFile run,
        IRunningClock clock,
        TimeProvider realTime,
        DeviceSet devices,
        OrderNumbers numbers)
    {
        SchedulerSettings settings = builder.Configuration.Get<SchedulerSettings>() ?? new();
        IServiceCollection services = builder.Services;
        _ = services
            .AddSingleton(run)
            .AddSingleton(settings)
            .AddSingleton(clock)
            .AddSingleton<IRunClock>(clock)
            .AddSingleton(realTime)
            .AddSingleton(devices)
            .AddSingleton(settings.StopAtEnd ? StartLimits.AutomaticRun : StartLimits.None)
            .AddSingleton(numbers);
        AddLogs(builder, run);
        _ = services
            .AddSingleton(provider => new Planner(
                OptimizerWith(provider, SearchLimits.ForFirstPlan(run.Seed))))
            .AddSingleton(provider => new PlanUpdater(
                OptimizerWith(provider, SearchLimits.ForNewPlan(run.Seed)),
                PlanUpdater.StandardCost,
                provider.GetRequiredService<TimeProvider>()));

        _ = services
            .AddSingleton<SpareParts>()
            .AddSingleton<IPartRelease>(provider => provider.GetRequiredService<SpareParts>())
            .AddSingleton<RunView>()
            .AddSingleton<IRunReader>(provider => provider.GetRequiredService<RunView>())
            .AddSingleton<RunEventFeed>()
            .AddSingleton<IRunEventReader>(provider => provider.GetRequiredService<RunEventFeed>())
            // The view is before the feed, so a page that gets an event reads the new state.
            .AddSingleton<IRunObserver, RunLogger>()
            .AddSingleton<IRunObserver>(_ => new SqliteRunHistory(
                settings.History, run, settings.Clock))
            .AddSingleton<IRunObserver>(provider => provider.GetRequiredService<RunView>())
            .AddSingleton<IRunObserver>(provider => provider.GetRequiredService<RunEventFeed>())
            .AddSingleton<RunEventPublisher>()
            .AddHostedService<RunDirector>()
            .Configure<HostOptions>(host =>
                host.ShutdownTimeout = RunDirector.ActiveOrderLimit + TimeSpan.FromSeconds(5));

        if (settings.StopAtEnd)
        {
            _ = services
                .AddSingleton<StopAtEnd>()
                .AddSingleton<IRunObserver>(provider => provider.GetRequiredService<StopAtEnd>());
        }

        _ = AddGraphQL(services);
    }

    /// <summary>Makes the web server with the modules.</summary>
    /// <param name="builder">The web server, after <see cref="AddModules"/>.</param>
    public static WebApplication Build(WebApplicationBuilder builder)
    {
        WebApplication app = builder.Build();
        // Only names of this computer. Thus a web page from the internet cannot read the API with a
        // name that points to this computer.
        _ = app.UseHostFiltering();
        _ = app.UseOwnPageOnly();
        _ = app.UseDefaultFiles();
        _ = app.UseStaticFiles();
        _ = app.MapGraphQL().WithOptions((GraphQLServerOptions options) => options.Tool.Enable = false);
        SchedulerSettings settings = app.Services.GetRequiredService<SchedulerSettings>();
        _ = app.Lifetime.ApplicationStarted.Register(
            () => File.WriteAllText(settings.ReadyFile, ""));
        return app;
    }

    /// <summary>Adds the GraphQL API. The file api/scheduler/schema.graphql shows the result.
    /// </summary>
    public static HotChocolate.Execution.Configuration.IRequestExecutorBuilder AddGraphQL(
        IServiceCollection services) =>
        services
            .AddGraphQLServer()
            .AddQueryType<Query>()
            .AddMutationType<Mutation>()
            .AddSubscriptionType<Subscription>()
            .AddMaxExecutionDepthRule(_maxDepth);

    private static CpSatOptimizer OptimizerWith(IServiceProvider provider, SearchLimits limits) => new(
        limits,
        provider.GetRequiredService<TimeProvider>(),
        provider.GetRequiredService<ILogger<CpSatOptimizer>>());

    private static void AddLogs(WebApplicationBuilder builder, RunFile run)
    {
        _ = builder.Logging
            .ClearProviders()
            .AddConsoleFormatter<JsonLineFormatter, JsonLineOptions>(options => options.Run = run.Run)
            .AddConsole(options => options.FormatterName = JsonLineFormatter.FormatterName)
            // The start and the end of each web request are not interesting.
            .AddFilter("Microsoft.AspNetCore", LogLevel.Warning)
            .AddFilter("System.Net.Http", LogLevel.Warning);
    }
}
