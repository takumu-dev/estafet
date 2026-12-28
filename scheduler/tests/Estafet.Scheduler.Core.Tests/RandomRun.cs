using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Planning;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

/// <summary>Does the steps of a plan until a time, with random delays. Thus it makes the random states
/// from which a new plan must start.</summary>
internal sealed class RandomRun
{
    private readonly RunFile _run;
    private readonly Random _random;
    private readonly RunProgress _progress;
    private readonly Dictionary<int, TimeSpan> _ends = [];
    private readonly HashSet<int> _ended = [];

    /// <param name="run">The factory and the scenario.</param>
    /// <param name="plan">The first plan.</param>
    /// <param name="seed">The same seed gives the same run.</param>
    public RandomRun(RunFile run, IReadOnlyList<PlannedStep> plan, int seed)
    {
        _run = run;
        _random = new Random(seed);
        _progress = new RunProgress(run);
        Use(plan, TimeSpan.Zero);
    }

    /// <summary>The time until which the steps started.</summary>
    public TimeSpan Now { get; private set; }

    public int NextNumber { get; private set; }

    public FactoryState State => _progress.StateAt(Now);

    /// <summary>The steps that did not start, with times relative to now.</summary>
    public IReadOnlyList<PlannedStep> Remaining =>
        [.. _progress.Remaining.Select(step => step.Later(-Now))];

    /// <param name="steps">The steps with times relative to <paramref name="start"/>.</param>
    /// <param name="start">The start of the plan.</param>
    public void Use(IReadOnlyList<PlannedStep> steps, TimeSpan start)
    {
        _progress.Use(new Plan(1, "", start, [.. steps.Select(step => step.Later(start))]), start);
        NextNumber = Math.Max(NextNumber, steps.Count == 0 ? 1 : steps[^1].Number + 1);
    }

    /// <summary>Starts all steps before a time. Some of them need more time than planned.</summary>
    public void GoTo(TimeSpan time)
    {
        List<PlannedStep> before = [.. _progress.Active];
        foreach (PlannedStep step in _progress.Remaining)
        {
            TimeSpan start = StepSequence.StepsBefore(step, before)
                .Select(other => _ends.GetValueOrDefault(other.Number, TimeSpan.MaxValue))
                .Append(Now)
                .Append(step is ProcessStep { StartsOnTime: true } ? step.Start : TimeSpan.Zero)
                .Max();
            before.Add(step);
            if (start >= time)
            {
                continue;
            }

            // Most steps need a little more or less time than planned, and some need much more.
            double factor = _random.Next(10) == 0
                ? 1 + (5 * _random.NextDouble())
                : 0.9 + (0.2 * _random.NextDouble());
            _ends[step.Number] = start + ((step.End - step.Start) * factor);
            _progress.Start(step, start);
            if (step is TransportStep { Task: TransportTask.BringVehicle })
            {
                _progress.Report(step.Number, new OrderReport(
                    OrderState.Running, Vehicle: step is TransportStep bring ? bring.Vehicle : null));
            }
        }

        foreach (PlannedStep step in _progress.Active)
        {
            TimeSpan end = _ends[step.Number];
            if (end <= time)
            {
                _progress.End(step.Number, end);
                _ = _ended.Add(step.Number);
            }
            else if (_random.Next(2) == 0)
            {
                _progress.Report(
                    step.Number, new OrderReport(OrderState.Running, ExpectedEnd: end));
            }
        }

        Now = time;
    }

    /// <summary>Rejects a part, or lets a part arrive.</summary>
    public void ChangeAnyPart()
    {
        string part = _run.Parts[_random.Next(_run.Parts.Count)].Name;
        switch (_progress.PhaseOf(part))
        {
            case PartPhase.NotArrived:
                _progress.Arrive(part);
                break;
            case PartPhase.InProcess when _progress.Remaining.Any(step => step.Part == part):
                _progress.Reject(part);
                break;
            default:
                break;
        }
    }
}
