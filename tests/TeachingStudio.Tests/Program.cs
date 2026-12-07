using System.Diagnostics;
using System.Reflection;

namespace TeachingStudio.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute;

public sealed class CheckFailed(string message) : Exception(message);

/// <summary>What a test checks with.</summary>
public static class Check
{
    public static void That(bool condition, string what)
    {
        if (!condition) throw new CheckFailed(what);
    }

    public static void Equal<T>(T expected, T actual, string what = "")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new CheckFailed($"{(what.Length == 0 ? "" : what + ": ")}expected <{expected}>, got <{actual}>");
    }

    public static void Sequence<T>(IEnumerable<T> expected, IEnumerable<T> actual, string what = "") =>
        Equal(string.Join(" | ", expected), string.Join(" | ", actual), what);
}

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (Environment.GetEnvironmentVariable(TestProgram.Variable) is { Length: > 0 } play && TestProgram.IsMe) return TestProgram.Run(play);
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (args is ["--pictures", var folder, var theme, ..])
        {
            Pictures.Run(folder, Enum.Parse<TeachingStudio.Core.Studio.PanelTheme>(theme, ignoreCase: true), args.ElementAtOrDefault(3));
            return 0;
        }
        if (args is ["--showcase", var content, var results])
        {
            Showcase.Run(content, results);
            return 0;
        }
        if (args is ["--rate-window", var height])
        {
            Rate.RunWindow(int.Parse(height));
            return 0;
        }
        if (args is ["--rate", ..])
        {
            Rate.Run(args[1..]);
            return 0;
        }
        var filter = args.FirstOrDefault() ?? "";
        var tests = Assembly.GetExecutingAssembly().GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Where(m => m.GetCustomAttribute<TestAttribute>() is not null)
            .Where(m => $"{m.DeclaringType!.Name}.{m.Name}".Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.DeclaringType!.Name).ThenBy(m => m.MetadataToken)
            .ToList();
        var failed = 0;
        foreach (var test in tests)
        {
            var name = $"{test.DeclaringType!.Name}.{test.Name}";
            var clock = Stopwatch.StartNew();
            try
            {
                if (test.Invoke(null, null) is Task task) task.GetAwaiter().GetResult();
                Console.WriteLine($"  ok    {name} ({clock.ElapsedMilliseconds} ms)");
            }
            catch (Exception e)
            {
                failed++;
                var cause = e is TargetInvocationException { InnerException: { } inner } ? inner : e;
                Console.WriteLine($"  FAIL  {name}: {(cause is CheckFailed ? cause.Message : cause.ToString())}");
            }
        }
        Console.WriteLine(failed == 0 ? $"All {tests.Count} tests passed." : $"{failed} of {tests.Count} tests failed.");
        return failed == 0 ? 0 : 1;
    }
}
