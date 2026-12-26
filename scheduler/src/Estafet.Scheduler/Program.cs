using Estafet.Scheduler;
using Estafet.Scheduler.Runs;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
SchedulerSettings settings = builder.Configuration.Get<SchedulerSettings>() ?? new();
switch (RunFileReader.Read(settings.RunFile))
{
    case RunFileResult.Valid(RunFile run):
        SchedulerApp.AddModules(builder, run);
        await using (WebApplication app = SchedulerApp.Build(builder))
        {
            await app.RunAsync();
        }

        return 0;
    case RunFileResult.NotValid(string reason):
        await Console.Error.WriteLineAsync($"The run file is not valid: {reason}");
        return 1;
    default:
        throw new InvalidOperationException("The result of the reader is unknown.");
}
