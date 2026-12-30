using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Execution;

/// <summary>Lets a person bring one more part into a run.</summary>
public interface IPartRelease
{
    /// <summary>Releases the next spare part of a type.</summary>
    /// <param name="type">The type of the part.</param>
    /// <returns>The name of the part, or why there is none.</returns>
    Checked<string> Release(string type);
}

/// <summary>
/// The spare parts of a run. They stand at their places from the start, but the run does nothing with a
/// spare part before somebody releases it. The web page and the executor use this at the same time.
/// </summary>
internal sealed class SpareParts(RunFile run) : IPartRelease
{
    private readonly Lock _lock = new();
    private readonly List<Part> _left = [.. run.Parts.Where(part => part.IsSpare)];

    /// <summary>The released parts that the executor does not know yet.</summary>
    private readonly List<string> _released = [];

    /// <summary>Tells the executor about a released part. It is null when there is no active run.</summary>
    private Action? _onRelease;

    public Checked<string> Release(string type)
    {
        lock (_lock)
        {
            if (_onRelease is null)
            {
                return new Checked<string>.NotValid(
                    "A spare part can come into the factory only during a run.");
            }

            if (_left.Find(part => part.Type == type) is not Part next)
            {
                return new Checked<string>.NotValid($"There is no spare part of the type {type}.");
            }

            _ = _left.Remove(next);
            _released.Add(next.Name);
            _onRelease();
            return new Checked<string>.Valid(next.Name);
        }
    }

    /// <summary>Permits the release of parts from now on.</summary>
    /// <param name="onRelease">Gets a call for each released part. It must not wait.</param>
    public void Open(Action onRelease)
    {
        lock (_lock)
        {
            _onRelease = onRelease;
        }
    }

    /// <summary>Returns the parts that were released after the last call.</summary>
    public IReadOnlyList<string> TakeReleased()
    {
        lock (_lock)
        {
            string[] released = [.. _released];
            _released.Clear();
            return released;
        }
    }

    /// <summary>Permits no more releases, but only when the executor took all released parts.</summary>
    /// <returns>False when a released part waits for the executor.</returns>
    public bool TryClose()
    {
        lock (_lock)
        {
            if (_onRelease is not null && _released.Count > 0)
            {
                return false;
            }

            _onRelease = null;
            return true;
        }
    }

    /// <summary>Permits no more releases, because the run starts no more steps.</summary>
    public void Close()
    {
        lock (_lock)
        {
            _onRelease = null;
        }
    }
}
