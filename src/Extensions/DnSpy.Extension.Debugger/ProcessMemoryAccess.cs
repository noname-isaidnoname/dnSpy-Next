using System.Runtime.InteropServices;
using DnSpy.Extensions;

namespace DnSpy.Extension.Debugger;

/// <summary>
/// Cross-platform process memory access used for debugger Memory window fallback reads/writes
/// when the adapter does not implement DAP readMemory/writeMemory. Linux uses
/// process_vm_readv/process_vm_writev (with /proc/PID/mem fallback); Windows uses
/// ReadProcessMemory/WriteProcessMemory. Never fabricates bytes.
/// </summary>
public static class ProcessMemoryAccess
{
	[StructLayout(LayoutKind.Sequential)]
	private struct IoVec
	{
		public IntPtr Base;
		public nuint Length;
	}

	[DllImport("libc", EntryPoint = "process_vm_readv", SetLastError = true)]
	private static extern nint ProcessVmReadV(int pid, IoVec[] local, nuint liovcnt, IoVec[] remote, nuint riovcnt, nuint flags);

	[DllImport("libc", EntryPoint = "process_vm_writev", SetLastError = true)]
	private static extern nint ProcessVmWriteV(int pid, IoVec[] local, nuint liovcnt, IoVec[] remote, nuint riovcnt, nuint flags);

	[DllImport("kernel32.dll", SetLastError = true, EntryPoint = "OpenProcess")]
	private static extern IntPtr OpenProcess(uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

	[DllImport("kernel32.dll", SetLastError = true, EntryPoint = "ReadProcessMemory")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool ReadProcessMemory(IntPtr process, IntPtr baseAddress, [Out] byte[] buffer, nuint size, out nuint bytesRead);

	[DllImport("kernel32.dll", SetLastError = true, EntryPoint = "WriteProcessMemory")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool WriteProcessMemory(IntPtr process, IntPtr baseAddress, byte[] buffer, nuint size, out nuint bytesWritten);

	[DllImport("kernel32.dll", SetLastError = true, EntryPoint = "CloseHandle")]
	[return: MarshalAs(UnmanagedType.Bool)]
	private static extern bool CloseHandle(IntPtr handle);

	private const uint ProcessVmWrite = 0x0020;
	private const uint ProcessVmOperation = 0x0008;
	private const uint ProcessVmRead = 0x0010;

	public static DebugMemoryReadResult Read(int processId, ulong address, int count)
	{
		if (processId <= 0)
			return new DebugMemoryReadResult(false, Array.Empty<byte>(), address, "No debuggee process id is available.", Source: "OS memory");
		if (count <= 0)
			return new DebugMemoryReadResult(false, Array.Empty<byte>(), address, "The memory read size must be greater than zero.", Source: "OS memory");
		count = Math.Min(count, 16 * 1024 * 1024);
		if (OperatingSystem.IsWindows())
			return ReadWindows(processId, address, count);
		if (OperatingSystem.IsLinux())
			return ReadLinux(processId, address, count);
		return new DebugMemoryReadResult(false, Array.Empty<byte>(), address, "Process memory reads are supported on Linux and Windows only.", Unsupported: true, Source: "OS memory");
	}

	public static DebugMemoryWriteResult Write(int processId, ulong address, byte[] bytes)
	{
		if (processId <= 0)
			return new DebugMemoryWriteResult(false, address, 0, "No debuggee process id is available.", Source: "OS memory");
		if (bytes is null)
			return new DebugMemoryWriteResult(false, address, 0, "No bytes to write.", Source: "OS memory");
		if (bytes.Length == 0)
			return new DebugMemoryWriteResult(true, address, 0, null, Source: "OS memory");
		if (OperatingSystem.IsWindows())
			return WriteWindows(processId, address, bytes);
		if (OperatingSystem.IsLinux())
			return WriteLinux(processId, address, bytes);
		return new DebugMemoryWriteResult(false, address, 0, "Process memory writes are supported on Linux and Windows only.", Unsupported: true, Source: "OS memory");
	}

	private static unsafe DebugMemoryReadResult ReadLinux(int processId, ulong address, int count)
	{
		try
		{
			var buffer = new byte[count];
			fixed (byte* ptr = buffer)
			{
				var local = new[] { new IoVec { Base = (IntPtr)ptr, Length = (nuint)count } };
				var remote = new[] { new IoVec { Base = (IntPtr)address, Length = (nuint)count } };
				nint read = ProcessVmReadV(processId, local, 1, remote, 1, 0);
				if (read > 0)
				{
					int n = (int)Math.Min(read, count);
					if (n != buffer.Length)
						Array.Resize(ref buffer, n);
					return new DebugMemoryReadResult(true, buffer, address, Source: "Linux process_vm_readv");
				}
			}
			int errno = Marshal.GetLastWin32Error();
			// /proc/PID/mem fallback if process_vm_readv is blocked (for example older kernels).
			string procPath = $"/proc/{processId}/mem";
			if (File.Exists(procPath))
			{
				try
				{
					using var fs = new FileStream(procPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
					fs.Seek((long)address, SeekOrigin.Begin);
					var data = new byte[count];
					int n = fs.Read(data, 0, count);
					if (n > 0)
					{
						if (n != data.Length)
							Array.Resize(ref data, n);
						return new DebugMemoryReadResult(true, data, address, Source: "/proc/PID/mem");
					}
				}
				catch
				{
				}
			}
			return new DebugMemoryReadResult(false, Array.Empty<byte>(), address,
				$"ReadProcessMemory/process_vm_readv failed for process {processId} at 0x{address:X} (errno {errno}).", Source: "OS memory");
		}
		catch (Exception ex)
		{
			return new DebugMemoryReadResult(false, Array.Empty<byte>(), address, ex.Message, Source: "OS memory");
		}
	}

	private static unsafe DebugMemoryWriteResult WriteLinux(int processId, ulong address, byte[] bytes)
	{
		try
		{
			fixed (byte* ptr = bytes)
			{
				var local = new[] { new IoVec { Base = (IntPtr)ptr, Length = (nuint)bytes.Length } };
				var remote = new[] { new IoVec { Base = (IntPtr)address, Length = (nuint)bytes.Length } };
				nint written = ProcessVmWriteV(processId, local, 1, remote, 1, 0);
				if (written > 0)
				{
					int n = (int)Math.Min(written, bytes.Length);
					if (n == bytes.Length)
						return new DebugMemoryWriteResult(true, address, n, null, Source: "Linux process_vm_writev");
					return new DebugMemoryWriteResult(false, address, n, $"Only {n} of {bytes.Length} byte(s) were written.", Source: "Linux process_vm_writev");
				}
			}
			int errno = Marshal.GetLastWin32Error();
			string procPath = $"/proc/{processId}/mem";
			if (File.Exists(procPath))
			{
				try
				{
					using var fs = new FileStream(procPath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
					fs.Seek((long)address, SeekOrigin.Begin);
					fs.Write(bytes, 0, bytes.Length);
					fs.Flush();
					return new DebugMemoryWriteResult(true, address, bytes.Length, null, Source: "/proc/PID/mem");
				}
				catch
				{
				}
			}
			return new DebugMemoryWriteResult(false, address, 0,
				$"process_vm_writev failed for process {processId} at 0x{address:X} (errno {errno}).", Source: "OS memory");
		}
		catch (Exception ex)
		{
			return new DebugMemoryWriteResult(false, address, 0, ex.Message, Source: "OS memory");
		}
	}

	private static DebugMemoryReadResult ReadWindows(int processId, ulong address, int count)
	{
		IntPtr handle = OpenProcess(ProcessVmRead | ProcessVmOperation, false, processId);
		if (handle == IntPtr.Zero)
			return new DebugMemoryReadResult(false, Array.Empty<byte>(), address,
				$"OpenProcess failed for process {processId} (Win32 error {Marshal.GetLastWin32Error()}).", Source: "ReadProcessMemory");
		try
		{
			var data = new byte[count];
			if (!ReadProcessMemory(handle, (IntPtr)(long)address, data, (nuint)count, out nuint read) || read == 0)
				return new DebugMemoryReadResult(false, Array.Empty<byte>(), address,
					$"ReadProcessMemory failed at 0x{address:X} (Win32 error {Marshal.GetLastWin32Error()}).", Source: "ReadProcessMemory");
			if ((int)read != data.Length)
				Array.Resize(ref data, (int)read);
			return new DebugMemoryReadResult(true, data, address, Source: "ReadProcessMemory");
		}
		finally
		{
			CloseHandle(handle);
		}
	}

	private static DebugMemoryWriteResult WriteWindows(int processId, ulong address, byte[] bytes)
	{
		IntPtr handle = OpenProcess(ProcessVmRead | ProcessVmWrite | ProcessVmOperation, false, processId);
		if (handle == IntPtr.Zero)
			return new DebugMemoryWriteResult(false, address, 0,
				$"OpenProcess failed for process {processId} (Win32 error {Marshal.GetLastWin32Error()}).", Source: "WriteProcessMemory");
		try
		{
			if (!WriteProcessMemory(handle, (IntPtr)(long)address, bytes, (nuint)bytes.Length, out nuint written) || written == 0)
				return new DebugMemoryWriteResult(false, address, 0,
					$"WriteProcessMemory failed at 0x{address:X} (Win32 error {Marshal.GetLastWin32Error()}).", Source: "WriteProcessMemory");
			int n = (int)written;
			return n == bytes.Length
				? new DebugMemoryWriteResult(true, address, n, null, Source: "WriteProcessMemory")
				: new DebugMemoryWriteResult(false, address, n, $"Only {n} of {bytes.Length} byte(s) were written.", Source: "WriteProcessMemory");
		}
		finally
		{
			CloseHandle(handle);
		}
	}
}
