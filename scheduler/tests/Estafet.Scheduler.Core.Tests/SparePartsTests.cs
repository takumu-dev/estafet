using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Plugins;
using Estafet.Scheduler.Runs;

namespace Estafet.Scheduler.Tests;

/// <summary>These tests show which spare part a person gets, and when there is none.</summary>
public sealed class SparePartsTests
{
    private readonly SpareParts _spareParts = new(Example.WithSpareParts(Example.Run(parts: 3), "B2", "B3"));
    private int _news;

    [Fact]
    public void Each_release_gives_the_next_spare_part_of_the_type()
    {
        _spareParts.Open(() => _news++);

        Assert.Equal(Released("B2"), _spareParts.Release("B"));
        Assert.Equal(Released("B3"), _spareParts.Release("B"));
        Assert.Equal(Refused("There is no spare part of the type B."), _spareParts.Release("B"));

        Assert.Equal(2, _news);
        Assert.Equal(["B2", "B3"], _spareParts.TakeReleased());
        Assert.Empty(_spareParts.TakeReleased());
    }

    [Fact]
    public void A_type_without_a_spare_part_is_refused()
    {
        _spareParts.Open(() => _news++);

        Assert.Equal(Refused("There is no spare part of the type X."), _spareParts.Release("X"));
        Assert.Equal(0, _news);
    }

    [Fact]
    public void Nobody_can_release_a_part_before_and_after_the_run()
    {
        Checked<string> refused = Refused("A spare part can come into the factory only during a run.");

        Assert.Equal(refused, _spareParts.Release("B"));
        _spareParts.Open(() => _news++);
        _spareParts.Close();

        Assert.Equal(refused, _spareParts.Release("B"));
    }

    /// <summary>The page already said that the part comes, so the run must not end without it.</summary>
    [Fact]
    public void A_run_cannot_end_before_it_took_each_released_part()
    {
        _spareParts.Open(() => _news++);
        _ = _spareParts.Release("B");

        Assert.False(_spareParts.TryClose());
        _ = _spareParts.TakeReleased();

        Assert.True(_spareParts.TryClose());
        Assert.True(_spareParts.TryClose());
        _ = Assert.IsType<Checked<string>.NotValid>(_spareParts.Release("B"));
    }

    private static Checked<string> Released(string part) => new Checked<string>.Valid(part);

    private static Checked<string> Refused(string reason) => new Checked<string>.NotValid(reason);
}
