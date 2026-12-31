using System.Diagnostics;

namespace WinKit.Tests;

internal static class Assert
{
    public static void True(bool condition, string message = "expected true")
    {
        if (!condition)
        {
            throw new AssertionException(message);
        }
    }

    public static void False(bool condition, string message = "expected false")
    {
        if (condition)
        {
            throw new AssertionException(message);
        }
    }

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new AssertionException(message ?? $"expected `{expected}`, got `{actual}`");
        }
    }

    public static void NotNull(object? value, string message = "expected non-null")
    {
        if (value is null)
        {
            throw new AssertionException(message);
        }
    }

    public static void Null(object? value, string message = "expected null")
    {
        if (value is not null)
        {
            throw new AssertionException($"{message}, got `{value}`");
        }
    }

    public static void Contains(string needle, string haystack, string? message = null)
    {
        if (!haystack.Contains(needle, StringComparison.Ordinal))
        {
            throw new AssertionException(message ?? $"expected `{haystack}` to contain `{needle}`");
        }
    }

    public static TException Throws<TException>(Action action, string? message = null) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            throw new AssertionException(message ?? $"expected {typeof(TException).Name}, got {ex.GetType().Name}: {ex.Message}");
        }
        throw new AssertionException(message ?? $"expected {typeof(TException).Name}, but no exception was thrown");
    }
}

internal sealed class AssertionException(string message) : Exception(message);

public static class TestRunner
{
    [STAThread]
    public static int Main(string[] args)
    {
        string? filter = args.Length > 0 ? args[0] : null;
        var suites = new List<(string Suite, IReadOnlyList<(string Name, Action Test)> Tests)>
        {
            ("UnitTests", UnitTests.All()),
            ("CliContractTests", CliContractTests.All()),
            ("DryRunMatrixTests", DryRunMatrixTests.All()),
        };

        int passed = 0;
        int failed = 0;
        var sw = Stopwatch.StartNew();

        foreach (var (suite, tests) in suites)
        {
            foreach (var (name, test) in tests)
            {
                string fullName = $"{suite}.{name}";
                if (filter is not null && !fullName.Contains(filter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                try
                {
                    test();
                    passed++;
                    Console.WriteLine($"  [PASS] {fullName}");
                }
                catch (Exception ex)
                {
                    failed++;
                    Console.Error.WriteLine($"  [FAIL] {fullName}: {ex.Message}");
                }
            }
        }

        Console.WriteLine();
        Console.WriteLine($"Summary: {passed} passed, {failed} failed ({sw.ElapsedMilliseconds} ms)");
        return failed == 0 ? 0 : 1;
    }
}
