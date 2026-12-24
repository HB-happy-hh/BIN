using System;
using System.Diagnostics;

namespace QuickTranslate;

// Only diagnostic builds can emit selection stages. Never pass user content,
// window metadata, pointer coordinates or provider error messages.
internal static class SelectionTrace
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    [Conditional("DEBUG")]
    internal static void Mark(string stage)
    {
        if (Clock.Elapsed.TotalMinutes < 5 && Console.IsOutputRedirected &&
            Environment.GetEnvironmentVariable("QT_TRACE_SELECTION") == "1")
            Console.WriteLine($"{Clock.ElapsedMilliseconds} {stage}");
    }
}
