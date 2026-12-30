// Simulates an Eye 1, so that a run does not need the real machine. The program gets the name of the
// machine in the factory file as its first argument.
using Acme.Device;

if (args is not [string machine, ..])
{
    Console.Error.WriteLine("Give the name of the machine in the factory file.");
    return 1;
}

WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
builder.Logging
    .AddJsonConsole(log =>
    {
        log.UseUtcTimestamp = true;
        log.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
    })
    // The scheduler asks for the state each second, and each question would make four lines.
    .AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
builder.Services.AddSingleton(services => new RunClock(
    machine, new Uri("http://world-clock:50052"), services.GetRequiredService<ILogger<RunClock>>()));
builder.Services.AddSingleton(_ => new MachineHardware(machine, new Uri("http://world-link:50051")));
builder.Services.AddSingleton(services => new Inspections(
    services.GetRequiredService<RunClock>(),
    services.GetRequiredService<MachineHardware>(),
    RunFile.ReadDurations("/run/estafet/run.json", machine)));
builder.Services.AddHostedService(services => services.GetRequiredService<RunClock>());
builder.Services.AddHostedService<SignalLight>();
WebApplication server = builder.Build();

server.MapPost("/inspections", async (
    NewInspection request, Inspections inspections, CancellationToken cancellation) =>
    ToMessage(await inspections.StartAsync(request, cancellation)));
server.MapGet("/inspections/{number:int}", async (
    int number, Inspections inspections, CancellationToken cancellation) =>
    ToMessage(await inspections.GetAsync(number, cancellation)));

await server.RunAsync();
return 0;

static IResult ToMessage(Answer answer) => answer switch
{
    Answer.Busy => Results.Ok(new { state = "busy" }),
    Answer.Ended(bool isGood) => Results.Ok(new { state = isGood ? "good" : "bad" }),
    Answer.Refused(int status, string message) => Results.Json(new { message }, statusCode: status),
    _ => throw new InvalidOperationException("The answer is unknown."),
};
