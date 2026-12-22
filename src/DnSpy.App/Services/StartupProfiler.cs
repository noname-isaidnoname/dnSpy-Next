using System.Diagnostics;

namespace DnSpy.App.Services;

/// <summary>Opt-in startup phase profiler (enable with DNSPY_STARTUP_PROFILE=1).</summary>
public static class StartupProfiler
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();
    private static readonly bool Enabled = string.Equals(
        Environment.GetEnvironmentVariable("DNSPY_STARTUP_PROFILE"), "1", StringComparison.Ordinal);

    public static bool IsEnabled => Enabled;
    public static TimeSpan Elapsed => Clock.Elapsed;

    public static void Mark(string phase)
    {
        if (!Enabled)
            return;
        Console.Error.WriteLine($"[startup] {Clock.Elapsed.TotalMilliseconds,8:0.0} ms  {phase}");
    }
}
