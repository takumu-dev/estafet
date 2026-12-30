using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Clocks;

/// <summary>Makes a clock, or returns one sentence that says which setting is wrong.</summary>
/// <param name="settings">The settings of the program.</param>
/// <param name="realTime">The time of the computer.</param>
public delegate Checked<IRunningClock> OpenClock(IConfiguration settings, TimeProvider realTime);

/// <summary>A clock that people can select. The start of the program has the list.</summary>
/// <param name="Name">The value of the setting <c>Clock</c>. The run history also has it.</param>
/// <param name="Open">Makes the clock.</param>
public sealed record ClockOption(string Name, OpenClock Open);
