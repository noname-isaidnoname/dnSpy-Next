using System.Runtime.InteropServices;
using DnSpy.App.Automation;

namespace DnSpy.App.Services;

/// <summary>JIT_DEBUG_INFO structure read from a Windows JIT-debugged target process.</summary>
public readonly record struct JitDebugInfoData(
    uint Size,
    uint ProcessorArchitecture,
    uint ThreadId,
    uint Reserved0,
    ulong Reserved1,
    ulong Reserved2,
    ulong Context,
    ulong ExceptionRecord,
    ulong ModuleName,
    ulong Process,
    ulong Thread,
    ulong BaseOfImage);

public sealed class JitDebugLaunchResult
{
    public bool IsJitInvocation { get; init; }
    public bool IsWindows { get; init; }
    public int? TargetPid { get; init; }
    public JitDebugInfoData? Info { get; init; }
    public bool EventSignaled { get; set; }
    public List<string> Messages { get; } = new();
    public List<string> Warnings { get; } = new();
}

/// <summary>
/// Implements the Windows JIT-debug command line contract used by AeDebug / .NET JIT debugging:
/// <c>dnSpy.exe -p &lt;pid&gt; -e &lt;event handle&gt; --jdinfo &lt;address of JIT_DEBUG_INFO&gt;</c>.
/// The 80-byte JIT_DEBUG_INFO structure is read from the target process on Windows; on other
/// platforms the arguments are handled gracefully (warning + normal -p attach when present).
/// </summary>
public static class JitDebugService
{
    public const int JitDebugInfoSize = 80;

    public static bool TryParseJitDebugInfo(ReadOnlySpan<byte> buffer, out JitDebugInfoData info, out string? error)
    {
        info = default;
        error = null;
        if (buffer.Length < JitDebugInfoSize)
        {
            error = $"JIT_DEBUG_INFO buffer is too small ({buffer.Length} bytes, expected {JitDebugInfoSize}).";
            return false;
        }
        try
        {
            var span = buffer[..JitDebugInfoSize];
            var size = BitConverter.ToUInt32(span[..4]);
            // The structure starts with dwSize; some runtimes write only the prefix that fits dwSize.
            if (size != 0 && size < 16)
            {
                error = $"JIT_DEBUG_INFO.dwSize is invalid ({size}).";
                return false;
            }
            info = new JitDebugInfoData(
                size == 0 ? (uint)JitDebugInfoSize : size,
                BitConverter.ToUInt32(span.Slice(4, 4)),
                BitConverter.ToUInt32(span.Slice(8, 4)),
                BitConverter.ToUInt32(span.Slice(12, 4)),
                BitConverter.ToUInt64(span.Slice(16, 8)),
                BitConverter.ToUInt64(span.Slice(24, 8)),
                BitConverter.ToUInt64(span.Slice(32, 8)),
                BitConverter.ToUInt64(span.Slice(40, 8)),
                BitConverter.ToUInt64(span.Slice(48, 8)),
                BitConverter.ToUInt64(span.Slice(56, 8)),
                BitConverter.ToUInt64(span.Slice(64, 8)),
                BitConverter.ToUInt64(span.Slice(72, 8)));
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Reads JIT_DEBUG_INFO from a target process. Returns null outside Windows or on failure.</summary>
    public static JitDebugInfoData? TryReadFromProcess(int pid, ulong address, out string? error)
    {
        error = null;
        if (!OperatingSystem.IsWindows())
        {
            error = "JIT_DEBUG_INFO can only be read from a process on Windows.";
            return null;
        }
        if (pid <= 0 || address == 0)
        {
            error = "Invalid process id or JIT_DEBUG_INFO address.";
            return null;
        }
        IntPtr process = IntPtr.Zero;
        try
        {
            process = OpenProcess(ProcessQueryLimitedInformation | ProcessVmRead, false, (uint)pid);
            if (process == IntPtr.Zero)
            {
                error = $"OpenProcess({pid}) failed (Win32 error {Marshal.GetLastWin32Error()}).";
                return null;
            }
            var buffer = new byte[JitDebugInfoSize];
            if (!ReadProcessMemory(process, new IntPtr(unchecked((long)address)), buffer, buffer.Length, out var read) ||
                read.ToInt64() < 16)
            {
                error = $"ReadProcessMemory(0x{address:X}) failed (Win32 error {Marshal.GetLastWin32Error()}).";
                return null;
            }
            if (!TryParseJitDebugInfo(buffer, out var info, out error))
                return null;
            return info;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
        finally
        {
            if (process != IntPtr.Zero)
                CloseHandle(process);
        }
    }

    /// <summary>Signals the duplicated event handle passed with -e so the JIT-debugged process can continue.</summary>
    public static bool TrySignalJitEvent(uint eventHandle, out string? error)
    {
        error = null;
        if (!OperatingSystem.IsWindows())
        {
            error = "JIT debugger event handles are only supported on Windows.";
            return false;
        }
        if (eventHandle == 0)
            return true;
        try
        {
            if (SetEvent(new IntPtr(unchecked((int)eventHandle))))
                return true;
            error = $"SetEvent(0x{eventHandle:X}) failed (Win32 error {Marshal.GetLastWin32Error()}).";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Processes the -e/--jdinfo JIT arguments for an app startup/attach request.</summary>
    public static JitDebugLaunchResult Process(AppOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var result = new JitDebugLaunchResult
        {
            IsJitInvocation = options.HasWindowsJitArguments,
            IsWindows = OperatingSystem.IsWindows(),
            TargetPid = options.DebugAttachPid,
        };
        if (!options.HasWindowsJitArguments)
            return result;
        if (!OperatingSystem.IsWindows())
        {
            result.Warnings.Add("Windows JIT debugger flags (-e/--jdinfo) are only applicable on Windows; they were ignored. The process still starts normally.");
            if (options.DebugAttachPid is { } nonWindowsPid)
                result.Messages.Add($"Attaching to process {nonWindowsPid} as a regular -p attach request.");
            return result;
        }
        if (options.JitDebugInfo is { } jitAddress && options.DebugAttachPid is { } pid)
        {
            var info = TryReadFromProcess(pid, jitAddress, out var error);
            if (info is null)
            {
                result.Warnings.Add($"Could not read JIT_DEBUG_INFO at 0x{jitAddress:X} from process {pid}: {error ?? "unknown error"}");
            }
            else
            {
                result.Messages.Add(
                    $"JIT debug info: pid={pid}, thread={info.Value.ThreadId}, module=0x{info.Value.ModuleName:X}, exception=0x{info.Value.ExceptionRecord:X}, image=0x{info.Value.BaseOfImage:X}");
            }
        }
        else if (options.JitDebugInfo is { } addressWithoutPid)
        {
            result.Warnings.Add($"JIT_DEBUG_INFO address 0x{addressWithoutPid:X} was supplied without -p <pid>; cannot attach to a target process.");
        }
        if (options.DebugEvent is { } eventHandle)
        {
            if (TrySignalJitEvent(eventHandle, out var eventError))
            {
                result.EventSignaled = true;
                result.Messages.Add($"Signaled JIT debugger event handle 0x{eventHandle:X}.");
            }
            else
            {
                result.Warnings.Add($"Could not signal JIT debugger event handle 0x{eventHandle:X}: {eventError}");
            }
        }
        return result;
    }

    private const uint ProcessVmRead = 0x0010;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadProcessMemory(IntPtr process, IntPtr baseAddress, byte[] buffer, int size, out IntPtr bytesRead);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetEvent(IntPtr handle);
}
