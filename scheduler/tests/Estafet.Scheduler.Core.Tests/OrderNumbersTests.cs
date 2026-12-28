using System.Globalization;
using Estafet.Scheduler.Execution;
using Estafet.Scheduler.Plugins;
using Microsoft.Extensions.Time.Testing;

namespace Estafet.Scheduler.Tests;

public sealed class OrderNumbersTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("estafet-").FullName;

    private string FilePath => Path.Combine(_folder, "numbers");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Each_run_has_larger_numbers_than_the_run_before_also_after_a_sudden_stop()
    {
        int last = 0;
        for (int run = 0; run < 3; run++)
        {
            // Nobody closes the numbers, and the time of the computer stands still.
            OrderNumbers numbers = Open(new FakeTimeProvider());
            for (int order = 0; order < 250; order++)
            {
                int next = Take(numbers);
                Assert.True(next > last, $"The run {run} uses the number {next} again.");
                last = next;
            }
        }
    }

    /// <summary>Each run has its own scheduler, and they start in the same second.</summary>
    [Fact]
    public async Task Runs_at_the_same_time_never_use_the_same_number()
    {
        OrderNumbers[] runs =
            [.. Enumerable.Range(0, 4).Select(_ => Open(new FakeTimeProvider()))];

        int[][] taken = await Task.WhenAll(runs.Select(run => Task.Run(() =>
            Enumerable.Range(0, 1000).Select(_ => Take(run)).ToArray())));

        Assert.Equal(4000, taken.SelectMany(numbers => numbers).Distinct().Count());
        Assert.All(taken, numbers => Assert.Equal(numbers.Order(), numbers));
    }

    [Fact]
    public async Task A_file_that_a_different_run_never_releases_gives_the_reason()
    {
        FakeTimeProvider realTime = new();
        using FileStream other = new(
            FilePath + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        Task<Checked<OrderNumbers>> opening = Task.Run(() => OrderNumbers.Open(FilePath, realTime));
        while (!opening.IsCompleted)
        {
            realTime.Advance(TimeSpan.FromSeconds(1));
            await Task.Yield();
        }

        Assert.Contains(
            "A different run",
            Assert.IsType<Checked<OrderNumbers>.NotValid>(await opening).Reason,
            StringComparison.Ordinal);
    }

    /// <summary>A stop can come at each moment, so the file is never behind the numbers.</summary>
    [Fact]
    public void The_file_covers_each_number_before_its_use()
    {
        OrderNumbers numbers = Open(new FakeTimeProvider());

        for (int order = 0; order < 250; order++)
        {
            int next = Take(numbers);
            int saved = int.Parse(File.ReadAllText(FilePath), CultureInfo.InvariantCulture);
            Assert.True(saved >= next, $"The file has {saved}, and the number {next} is in use.");
        }
    }

    [Fact]
    public void A_later_date_gives_larger_numbers_than_the_file()
    {
        File.WriteAllText(FilePath, "5");
        FakeTimeProvider realTime = new(new DateTimeOffset(2000, 1, 1, 1, 0, 0, TimeSpan.Zero));

        Assert.Equal(3601, Take(Open(realTime)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("many")]
    [InlineData("99999999999")]
    public void A_file_without_a_number_is_not_valid(string content)
    {
        File.WriteAllText(FilePath, content);

        _ = Assert.IsType<Checked<OrderNumbers>.NotValid>(
            OrderNumbers.Open(FilePath, new FakeTimeProvider()));
    }

    [Fact]
    public void The_numbers_never_become_negative()
    {
        File.WriteAllText(FilePath, "2147483540\n");
        OrderNumbers numbers = Open(new FakeTimeProvider());
        for (int order = 0; order < 100; order++)
        {
            Assert.True(Take(numbers) > 0);
        }

        _ = Assert.IsType<Checked<int>.NotValid>(numbers.Next());
        Assert.Equal("2147483640", File.ReadAllText(FilePath));
    }

    [Fact]
    public void A_folder_that_disappears_gives_the_reason_and_no_number()
    {
        OrderNumbers numbers = Open(new FakeTimeProvider());
        for (int order = 0; order < 100; order++)
        {
            _ = Take(numbers);
        }

        Directory.Delete(_folder, recursive: true);

        Assert.Contains(
            FilePath,
            Assert.IsType<Checked<int>.NotValid>(numbers.Next()).Reason,
            StringComparison.Ordinal);
        // The numbers continue when the folder is there again.
        _ = Directory.CreateDirectory(_folder);
        Assert.Equal(101, Take(numbers));
    }

    private static int Take(OrderNumbers numbers) =>
        Assert.IsType<Checked<int>.Valid>(numbers.Next()).Value;

    private OrderNumbers Open(FakeTimeProvider realTime) =>
        Assert.IsType<Checked<OrderNumbers>.Valid>(OrderNumbers.Open(FilePath, realTime)).Value;
}
