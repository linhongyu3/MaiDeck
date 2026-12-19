// Tiny zero-dependency test runner for MaiDeck.
// Every public static parameterless method in a public static class whose name
// ends with "Tests" (in namespace MaiDeck.Tests) is treated as one test.
//
//   dotnet run --project tests/MaiDeck.Tests            # run everything
//   dotnet run --project tests/MaiDeck.Tests -- Aqua    # filter by class/method substring
using System.Reflection;
using System.Diagnostics;

namespace MaiDeck.Tests;

public static class Assert
{
    public static void True(bool condition, string? message = null)
    {
        if (!condition) throw new Exception(message ?? "expected condition to be true");
    }

    public static void False(bool condition, string? message = null) => True(!condition, message ?? "expected condition to be false");

    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"{(message is null ? "" : message + ": ")}expected <{expected}> but got <{actual}>");
    }

    public static void NotEqual<T>(T notExpected, T actual, string? message = null)
    {
        if (EqualityComparer<T>.Default.Equals(notExpected, actual))
            throw new Exception($"{(message is null ? "" : message + ": ")}did not expect <{actual}>");
    }

    public static void NotNull(object? value, string? message = null)
    {
        if (value is null) throw new Exception(message ?? "expected non-null value");
    }

    public static void Null(object? value, string? message = null)
    {
        if (value is not null) throw new Exception(message ?? $"expected null but got <{value}>");
    }

    public static void Contains(string needle, string haystack, string? message = null)
    {
        if (haystack is null || !haystack.Contains(needle, StringComparison.Ordinal))
            throw new Exception($"{(message is null ? "" : message + ": ")}expected to find <{needle}> in <{Truncate(haystack)}>");
    }

    public static void DoesNotContain(string needle, string haystack, string? message = null)
    {
        if (haystack is not null && haystack.Contains(needle, StringComparison.Ordinal))
            throw new Exception($"{(message is null ? "" : message + ": ")}did not expect to find <{needle}> in <{Truncate(haystack)}>");
    }

    public static void SequenceEqual<T>(IEnumerable<T> expected, IEnumerable<T> actual, string? message = null)
    {
        var e = expected.ToList();
        var a = actual.ToList();
        if (e.Count != a.Count || !e.SequenceEqual(a))
            throw new Exception($"{(message is null ? "" : message + ": ")}sequences differ: expected [{string.Join(", ", e)}] but got [{string.Join(", ", a)}]");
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
            throw new Exception($"{(message is null ? "" : message + ": ")}expected {typeof(TException).Name} but got {ex.GetType().Name}: {ex.Message}");
        }
        throw new Exception($"{(message is null ? "" : message + ": ")}expected {typeof(TException).Name} but nothing was thrown");
    }

    public static async Task<TException> ThrowsAsync<TException>(Func<Task> action, string? message = null) where TException : Exception
    {
        try
        {
            await action();
        }
        catch (TException ex)
        {
            return ex;
        }
        catch (Exception ex)
        {
            throw new Exception($"{(message is null ? "" : message + ": ")}expected {typeof(TException).Name} but got {ex.GetType().Name}: {ex.Message}");
        }
        throw new Exception($"{(message is null ? "" : message + ": ")}expected {typeof(TException).Name} but nothing was thrown");
    }

    public static void FileExists(string path, string? message = null)
    {
        if (!File.Exists(path)) throw new Exception($"{(message is null ? "" : message + ": ")}file not found: {path}");
    }

    public static void DirectoryExists(string path, string? message = null)
    {
        if (!Directory.Exists(path)) throw new Exception($"{(message is null ? "" : message + ": ")}directory not found: {path}");
    }

    private static string Truncate(string? s)
    {
        if (s is null) return "<null>";
        return s.Length <= 200 ? s : s.Substring(0, 200) + "…";
    }
}

public static class Program
{
    public static int Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try { Console.InputEncoding = System.Text.Encoding.UTF8; } catch { }

        var filters = args.Where(a => !a.StartsWith("--")).ToArray();
        var verbose = args.Contains("--verbose");
        var asm = typeof(Program).Assembly;
        var testTypes = asm.GetTypes()
            .Where(t => t.IsClass && t.IsPublic && t.IsAbstract && t.IsSealed && t.Name.EndsWith("Tests", StringComparison.Ordinal))
            .OrderBy(t => t.Name, StringComparer.Ordinal)
            .ToList();

        int passed = 0, failed = 0, skipped = 0;
        var failures = new List<(string Name, Exception Error)>();
        var sw = Stopwatch.StartNew();

        foreach (var type in testTypes)
        {
            var methods = type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(m => m.GetParameters().Length == 0 && m.ReturnType == typeof(void) || m.ReturnType == typeof(Task))
                .OrderBy(m => m.MetadataToken)
                .ToList();
            foreach (var method in methods)
            {
                var full = $"{type.Name}.{method.Name}";
                if (filters.Length > 0 && !filters.Any(f => full.Contains(f, StringComparison.OrdinalIgnoreCase))) continue;
                var t0 = Stopwatch.StartNew();
                try
                {
                    if (method.ReturnType == typeof(Task))
                    {
                        var task = (Task)method.Invoke(null, null)!;
                        task.GetAwaiter().GetResult();
                    }
                    else
                    {
                        method.Invoke(null, null);
                    }
                    passed++;
                    Console.WriteLine($"  PASS  {full} ({t0.ElapsedMilliseconds} ms)");
                }
                catch (Exception ex)
                {
                    var inner = ex is TargetInvocationException tie && tie.InnerException is not null ? tie.InnerException : ex;
                    failed++;
                    failures.Add((full, inner));
                    Console.WriteLine($"  FAIL  {full} ({t0.ElapsedMilliseconds} ms)");
                    Console.WriteLine($"        {inner.GetType().Name}: {inner.Message}");
                    if (verbose) Console.WriteLine(inner.StackTrace);
                }
            }
        }

        if (failed == 0 && passed == 0)
        {
            Console.WriteLine("No tests matched the filter: " + string.Join(" ", filters));
            return 2;
        }

        Console.WriteLine();
        Console.WriteLine($"  {passed} passed, {failed} failed, {skipped} skipped  ({sw.Elapsed.TotalSeconds:F1}s)");
        if (failures.Count > 0)
        {
            Console.WriteLine("  Failures:");
            foreach (var (name, err) in failures)
                Console.WriteLine($"   - {name}: {err.Message}");
        }
        return failed == 0 ? 0 : 1;
    }
}
