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
/// keep the largest number. Runs at the same time use the same file, so each one takes a block of numbers
/// that no other run has.
/// </remarks>
internal sealed class OrderNumbers
{
    /// <summary>The file changes only one time for so many numbers.</summary>
    private const int _block = 100;

    /// <summary>How long a different run can use the file. It needs only some milliseconds.</summary>
    private static readonly TimeSpan _lockLimit = TimeSpan.FromSeconds(2);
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
        OrderNumbers numbers = new(seconds, file);
        // A file that is not correct stops the start, and not the run.
        return numbers.Reserve() is string reason
            ? new Checked<OrderNumbers>.NotValid(reason)
            : new Checked<OrderNumbers>.Valid(numbers);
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

    /// <summary>Takes the next block of numbers. The file gets the end of the block before the first use
    /// of its numbers, so a stop at each moment is safe. Returns the reason when this is not possible.
    /// </summary>
    private string? Reserve()
    {
        try
        {
            using FileStream? hold = _file.Length > 0 ? LockFile() : null;
            int first = Math.Max(_reserved, ReadFile());
            if (first > int.MaxValue - _block)
            {
                return ReasonOf("There are no more numbers.");
            }

            if (hold is not null)
            {
                WriteFile(first + _block);
            }

            // Without a different run, the numbers continue after the last one.
            _last = first;
            _reserved = first + _block;
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or FormatException or OverflowException or TimeoutException)
        {
            return ReasonOf(error.Message);
        }
    }

    /// <summary>Waits until no other run uses the file. The lock ends with the stream, also after a
    /// sudden stop of the program.</summary>
    private FileStream LockFile()
    {
        FileStream? stream = null;
        _ = SpinWait.SpinUntil(() => (stream = TryLockFile()) is not null, _lockLimit);
        return stream ?? throw new TimeoutException("a different run uses it for too long.");
    }

    private FileStream? TryLockFile()
    {
        try
        {
            // The file with the number is not the lock, because each change replaces it.
            return new FileStream(
                _file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException error) when (error is not DirectoryNotFoundException)
        {
            return null;
        }
    }

    private int ReadFile() => File.Exists(_file)
        ? int.Parse(
            File.ReadAllText(_file), NumberStyles.AllowTrailingWhite, CultureInfo.InvariantCulture)
        : 0;

    private void WriteFile(int end)
    {
        // The move replaces the file in one step, so the file is never empty.
        string next = _file + ".next";
        File.WriteAllText(next, end.ToString(CultureInfo.InvariantCulture));
        File.Move(next, _file, overwrite: true);
    }

    private string ReasonOf(string problem) =>
        $"The file {_file} cannot keep the order numbers: {problem}";
}
