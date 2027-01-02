#pragma warning disable CA1416
using System.Security;
using Microsoft.Win32;

namespace DnSpy.App.Services;

/// <summary>Minimal registry abstraction so shell integration logic is testable cross-platform.</summary>
public interface IRegistryStore
{
    IRegistryKey? OpenSubKey(string path);
    IRegistryKey CreateSubKey(string path);
    void DeleteSubKeyTree(string path);
}

public interface IRegistryKey : IDisposable
{
    string? GetValue(string? name);
    void SetValue(string? name, string value);
    void DeleteValue(string? name, bool throwOnMissingValue);
    IRegistryKey? OpenSubKey(string name);
    IRegistryKey CreateSubKey(string name);
    void DeleteSubKeyTree(string name, bool throwOnMissingSubKey);
    string[] GetSubKeyNames();
}

/// <summary>HKCU-backed registry store used on Windows.</summary>
public sealed class WindowsRegistryStore : IRegistryStore
{
    public static WindowsRegistryStore Instance { get; } = new();

    public IRegistryKey? OpenSubKey(string path) => Wrap(Microsoft.Win32.Registry.CurrentUser.OpenSubKey(path));

    public IRegistryKey CreateSubKey(string path) => new KeyWrapper(Microsoft.Win32.Registry.CurrentUser.CreateSubKey(path));

    public void DeleteSubKeyTree(string path) => Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(path, false);

    private static IRegistryKey? Wrap(RegistryKey? key) => key is null ? null : new KeyWrapper(key);

    private sealed class KeyWrapper : IRegistryKey
    {
        private readonly RegistryKey _key;
        public KeyWrapper(RegistryKey key) => _key = key;
        public string? GetValue(string? name) => _key.GetValue(name) as string;
        public void SetValue(string? name, string value) => _key.SetValue(name ?? string.Empty, value);
        public void DeleteValue(string? name, bool throwOnMissingValue) => _key.DeleteValue(name ?? string.Empty, throwOnMissingValue);
        public IRegistryKey? OpenSubKey(string name) => Wrap(_key.OpenSubKey(name));
        public IRegistryKey CreateSubKey(string name) => new KeyWrapper(_key.CreateSubKey(name));
        public void DeleteSubKeyTree(string name, bool throwOnMissingSubKey) => _key.DeleteSubKeyTree(name, throwOnMissingSubKey);
        public string[] GetSubKeyNames() => _key.GetSubKeyNames();
        public void Dispose() => _key.Dispose();
    }
}

public sealed record ShellIntegrationResult(bool Success, bool Changed, string Message);

/// <summary>
/// Port of the baseline Windows Explorer integration (General options ▸ Windows Explorer
/// integration): registers HKCU\Software\Classes\.{exe,dll,netmodule,winmd}\shell\Open with dnSpy\command
/// pointing at the current executable, and removes/restores it on unregistration.
/// </summary>
public sealed class WindowsShellIntegrationService
{
    public const string MenuText = "Open with dnSpy";
    public const string StateKeyPath = @"Software\dnSpyNext\ShellIntegration";
    private static readonly string[] OpenExtensions = { "exe", "dll", "netmodule", "winmd" };

    private readonly IRegistryStore _store;
    private readonly bool _forceSupported;
    private readonly Func<string?> _executablePath;

    public WindowsShellIntegrationService(IRegistryStore? store = null, bool forceSupported = false, Func<string?>? executablePath = null)
    {
        _store = store ?? WindowsRegistryStore.Instance;
        _forceSupported = forceSupported;
        _executablePath = executablePath ?? (() => Environment.ProcessPath);
    }

    public static WindowsShellIntegrationService Default { get; } = new();

    public bool IsSupported => _forceSupported || OperatingSystem.IsWindows();

    /// <summary>Queries integration state: true all extensions registered, false none, null partial.</summary>
    public bool? QueryEnabled()
    {
        if (!IsSupported)
            return false;
        int count = 0;
        try
        {
            foreach (var ext in OpenExtensions)
            {
                var progId = ReadProgId(ext);
                if (string.IsNullOrEmpty(progId))
                    continue;
                if (SubKeyExists(@"Software\Classes\" + progId + @"\shell\" + MenuText))
                    count++;
            }
        }
        catch
        {
            return false;
        }
        return count == OpenExtensions.Length ? true : count == 0 ? false : null;
    }

    /// <summary>Registers or unregisters the Explorer context menu entries. Safe no-op on non-Windows.</summary>
    public ShellIntegrationResult SetEnabled(bool enabled, string? executablePath = null)
    {
        if (!IsSupported)
            return new ShellIntegrationResult(false, false, Localization.T("Windows Explorer integration is only supported on Windows."));
        if (!enabled)
            return Unregister();
        return Register(executablePath);
    }

    public ShellIntegrationResult Register(string? executablePath = null)
    {
        var exe = executablePath ?? _executablePath();
        if (string.IsNullOrWhiteSpace(exe))
            return new ShellIntegrationResult(false, false, Localization.T("Cannot locate dnSpy!"));
        // If launched through the dotnet host, register the dotnet host + entry assembly.
        string command;
        var entry = System.Reflection.Assembly.GetEntryAssembly()?.Location;
        if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(entry))
            command = "\"" + exe + "\" \"" + entry + "\" -- \"%1\"";
        else
            command = "\"" + exe + "\" -- \"%1\"";
        try
        {
            foreach (var ext in OpenExtensions)
            {
                var progId = ReadProgId(ext);
                bool createdProgId = false;
                if (string.IsNullOrEmpty(progId))
                {
                    progId = ext + "file";
                    using var extKey = _store.CreateSubKey(@"Software\Classes\." + ext);
                    extKey.SetValue("", progId);
                    createdProgId = true;
                }
                using (var shellKey = _store.CreateSubKey(@"Software\Classes\" + progId + @"\shell"))
                using (var cmdKey = shellKey.CreateSubKey(MenuText + @"\command"))
                {
                    cmdKey.SetValue("", command);
                }
                if (createdProgId)
                {
                    using var state = _store.CreateSubKey(StateKeyPath);
                    using var created = state.CreateSubKey("CreatedProgId");
                    created.SetValue("." + ext, progId!);
                }
            }
            return new ShellIntegrationResult(true, true, Localization.T("Windows Explorer integration registered for .exe, .dll, .netmodule and .winmd files."));
        }
        catch (UnauthorizedAccessException)
        {
            return new ShellIntegrationResult(false, false, Localization.T("Cannot obtain access to registry!"));
        }
        catch (SecurityException)
        {
            return new ShellIntegrationResult(false, false, Localization.T("Cannot obtain access to registry!"));
        }
        catch (Exception ex)
        {
            return new ShellIntegrationResult(false, false, Localization.T("Cannot add context menu item!") + Environment.NewLine + ex.Message);
        }
    }

    public ShellIntegrationResult Unregister()
    {
        try
        {
            foreach (var ext in OpenExtensions)
            {
                var progId = ReadProgId(ext);
                if (string.IsNullOrEmpty(progId))
                    continue;
                DeleteKeyIfExists(@"Software\Classes\" + progId + @"\shell\" + MenuText);
                // Clean up a ProgId that we created when enabling (restores the pre-dnSpy state).
                var created = ReadCreatedProgId(ext);
                if (!string.IsNullOrEmpty(created))
                {
                    if (string.Equals(created, progId, StringComparison.OrdinalIgnoreCase))
                    {
                        using var extKey = _store.OpenSubKey(@"Software\Classes\." + ext);
                        if (extKey is not null && string.Equals(extKey.GetValue(""), created, StringComparison.OrdinalIgnoreCase))
                            extKey.DeleteValue("", false);
                    }
                    DeleteKeyIfExists(@"Software\Classes\" + created);
                    using var state = _store.OpenSubKey(StateKeyPath);
                    using var createdKey = state?.OpenSubKey("CreatedProgId");
                    if (createdKey is not null)
                        createdKey.DeleteValue("." + ext, false);
                }
            }
            return new ShellIntegrationResult(true, true, Localization.T("Windows Explorer integration removed."));
        }
        catch (UnauthorizedAccessException)
        {
            return new ShellIntegrationResult(false, false, Localization.T("Cannot obtain access to registry!"));
        }
        catch (SecurityException)
        {
            return new ShellIntegrationResult(false, false, Localization.T("Cannot obtain access to registry!"));
        }
        catch (Exception ex)
        {
            return new ShellIntegrationResult(false, false, Localization.T("Cannot remove context menu item!") + Environment.NewLine + ex.Message);
        }
    }

    private string? ReadProgId(string ext)
    {
        using var key = _store.OpenSubKey(@"Software\Classes\." + ext);
        var value = key?.GetValue("");
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private string? ReadCreatedProgId(string ext)
    {
        using var state = _store.OpenSubKey(StateKeyPath);
        using var created = state?.OpenSubKey("CreatedProgId");
        return created?.GetValue("." + ext);
    }

    private bool SubKeyExists(string path)
    {
        using var key = _store.OpenSubKey(path);
        return key is not null;
    }

    private void DeleteKeyIfExists(string path)
    {
        try { _store.DeleteSubKeyTree(path); }
        catch (ArgumentException) { }
    }
}
