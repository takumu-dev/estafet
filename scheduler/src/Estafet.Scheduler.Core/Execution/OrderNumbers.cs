using System.Globalization;
using Estafet.Scheduler.Plugins;

namespace Estafet.Scheduler.Execution;

/// <summary>
/// Gives each order a number. A device does not do an order again if it knows the number, and a device
/// that stays on remembers the numbers of the runs before. Thus a number is unique in all runs.
/// </summary>
/// <remarks>
/// The numbers start with the seconds since the year 2000. Thus they are larger than all numbers of the
/// runs before, if a run has fewer orders than seconds and the computer has the correct date. A
/// clock that is faster than the real time makes more orders than seconds possible, so a file can also
/// keep the largest number.
/// </remarks>
internal sealed class OrderNumbers
{
    /// <summary>The file changes only one time for so many numbers.</summary>
    private const int _block = 100;
    private static readonly DateTimeOffset _zero = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly Lock _lock = new();
    private readonly string _file;

    /// <summary>The device APIs permit only positive numbers of 32 bits, which is sufficient until the
    /// year 2068.</summary>
    private int _last;

    /// <summary>No run after this one uses the numbers up to this one.</summary>
    private int _reserved;

    private OrderNumbers(int last, string file)
    {
        _last = _reserved = last;
        _file = file;
    }

    /// <summary>Reads the file with the largest number of the runs before.</summary>
    /// <param name="file">The file. It can be missing. Without a name, there is no file.</param>
    /// <param name="realTime">The time of the computer.</param>
    public static Checked<OrderNumbers> Open(string file, TimeProvider realTime)
    {
        int seconds = (int)Math.Max(0, (realTime.GetUtcNow() - _zero).TotalSeconds);
        try
        {
            int saved = File.Exists(file)
                ? int.Parse(
                    File.ReadAllText(file),
                    NumberStyles.AllowTrailingWhite,
                    CultureInfo.InvariantCulture)
                : 0;
            OrderNumbers numbers = new(Math.Max(seconds, saved), file);
            // A folder that is not correct stops the start, and not the run.
            return numbers.Reserve() is string reason
                ? new Checked<OrderNumbers>.NotValid(reason)
                : new Checked<OrderNumbers>.Valid(numbers);
        }
        catch (Exception error)
            when (IsFileProblem(error) || error is FormatException or OverflowException)
        {
            return new Checked<OrderNumbers>.NotValid(ReasonOf(file, error.Message));
        }
    }

    /// <summary>Returns a new number, or the reason why there are no more numbers.</summary>
    public Checked<int> Next()
    {
        lock (_lock)
        {
            return _last == _reserved && Reserve() is string reason
                ? new Checked<int>.NotValid(reason)
                : new Checked<int>.Valid(++_last);
        }
    }

    private static bool IsFileProblem(Exception error) =>
        error is IOException or UnauthorizedAccessException;

    private static string ReasonOf(string file, string problem) =>
        $"The file {file} cannot keep the order numbers: {problem}";

    /// <summary>Writes the end of the next block before the first use of its numbers. Thus a stop at
    /// each moment is safe. Returns the reason when this is not possible.</summary>
    private string? Reserve()
    {
        if (_reserved > int.MaxValue - _block)
        {
            return ReasonOf(_file, "There are no more numbers.");
        }

        int end = _reserved + _block;
        if (_file.Length > 0)
        {
            try
            {
                // The move replaces the file in one step, so the file is never empty.
                string next = _file + ".next";
                File.WriteAllText(next, end.ToString(CultureInfo.InvariantCulture));
                File.Move(next, _file, overwrite: true);
            }
            catch (Exception error) when (IsFileProblem(error))
            {
                return ReasonOf(_file, error.Message);
            }
        }

        _reserved = end;
        return null;
    }
}
