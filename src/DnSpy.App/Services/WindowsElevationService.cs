using System.ComponentModel;
using System.Diagnostics;

namespace DnSpy.App.Services;

public sealed record ElevationRestartResult(bool Success, bool Canceled, bool Started, string Message, ProcessStartInfo? StartInfo = null);

/// <summary>
/// Implements the baseline File ▸ Restart as Administrator command. On Windows the current
/// executable is relaunched through ShellExecute with the "runas" verb (UAC prompt); on other
/// platforms it returns a graceful unsupported result.
/// </summary>
public static class WindowsElevationService
{
    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>True when the current process is running elevated (always false outside Windows).</summary>
    public static bool IsRunningAsAdministrator()
    {
        if (!OperatingSystem.IsWindows())
            return false;
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Baseline command visibility: hidden when already elevated on Windows; visible elsewhere.</summary>
    public static bool IsCommandVisible => !IsSupported || !IsRunningAsAdministrator();

    /// <summary>Builds the runas ProcessStartInfo for the current app executable (with dotnet-host handling).</summary>
    public static ProcessStartInfo? BuildRestartStartInfo(IReadOnlyList<string>? arguments = null, string? executablePath = null, string? entryAssemblyPath = null)
    {
        var path = executablePath;
        if (string.IsNullOrWhiteSpace(path))
            path = Environment.ProcessPath;
        var assembly = entryAssemblyPath;
        if (string.IsNullOrWhiteSpace(assembly))
        {
            try { assembly = System.Reflection.Assembly.GetEntryAssembly()?.Location; } catch { }
        }
        if (string.IsNullOrWhiteSpace(path))
            return null;
        var psi = new ProcessStartInfo
        {
            FileName = path,
            UseShellExecute = true,
            Verb = "runas",
        };
        var fileName = PortableFileNameWithoutExtension(path);
        if (string.Equals(fileName, "dotnet", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(assembly))
        {
            psi.ArgumentList.Add(assembly!);
        }
        if (arguments is not null)
        {
            foreach (var arg in arguments)
                psi.ArgumentList.Add(arg);
        }
        return psi;
    }

    private static string PortableFileNameWithoutExtension(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return "";
        var normalized = path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        return Path.GetFileNameWithoutExtension(normalized);
    }

    /// <summary>Relaunches the app elevated. <paramref name="starter"/> is injectable for tests.</summary>
    public static ElevationRestartResult RestartElevated(
        IReadOnlyList<string>? arguments = null,
        string? executablePath = null,
        string? entryAssemblyPath = null,
        Func<ProcessStartInfo, Process?>? starter = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return new ElevationRestartResult(false, false, false, Localization.T("Restart as Administrator is only supported on Windows."));
        }
        if (IsRunningAsAdministrator())
            return new ElevationRestartResult(true, false, false, Localization.T("dnSpy is already running as Administrator."));
        var psi = BuildRestartStartInfo(arguments, executablePath, entryAssemblyPath);
        if (psi is null)
            return new ElevationRestartResult(false, false, false, Localization.T("Cannot locate the dnSpy executable to restart."));
        try
        {
            var process = (starter ?? Process.Start)(psi);
            if (process is null)
                return new ElevationRestartResult(false, false, false, Localization.T("Windows did not start the elevated process."));
            return new ElevationRestartResult(true, false, true, Localization.T("Restarted as Administrator."), psi);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // ERROR_CANCELLED: user rejected the UAC prompt; keep the current window open (baseline behavior).
            return new ElevationRestartResult(false, true, false, Localization.T("The elevation request was canceled."), psi);
        }
        catch (Exception ex)
        {
            return new ElevationRestartResult(false, false, false, string.Format(Localization.T("Could not restart as Administrator: {0}"), ex.Message), psi);
        }
    }
}

/// <summary>Injectible abstraction over <see cref="WindowsElevationService"/> used by the shell command.</summary>
public interface IWindowsElevationService
{
    bool IsSupported { get; }
    bool IsRunningAsAdministrator();
    bool IsCommandVisible { get; }
    ElevationRestartResult RestartElevated(
        IReadOnlyList<string>? arguments = null,
        string? executablePath = null,
        string? entryAssemblyPath = null,
        Func<ProcessStartInfo, Process?>? starter = null);
}

/// <summary>Default implementation delegating to the static <see cref="WindowsElevationService"/> helpers.</summary>
public sealed class DefaultWindowsElevationService : IWindowsElevationService
{
    public bool IsSupported => WindowsElevationService.IsSupported;
    public bool IsRunningAsAdministrator() => WindowsElevationService.IsRunningAsAdministrator();
    public bool IsCommandVisible => WindowsElevationService.IsCommandVisible;
    public ElevationRestartResult RestartElevated(
        IReadOnlyList<string>? arguments = null,
        string? executablePath = null,
        string? entryAssemblyPath = null,
        Func<ProcessStartInfo, Process?>? starter = null) =>
        WindowsElevationService.RestartElevated(arguments, executablePath, entryAssemblyPath, starter);
}
