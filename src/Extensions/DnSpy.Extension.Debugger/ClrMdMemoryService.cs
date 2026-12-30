using System.Reflection;
using System.Runtime.InteropServices;
using DnSpy.Extensions;
using Microsoft.Diagnostics.Runtime;

namespace DnSpy.Extension.Debugger;

/// <summary>
/// Read-only Windows-independent process memory reader backed by ClrMD
/// (Microsoft.Diagnostics.Runtime). Attaches to the debuggee process with
/// <see cref="DataTarget.AttachToProcess(int, bool)"/> using <c>suspend: false</c> so it does not
/// disturb a debuggee already traced by netcoredbg, and exposes real process memory reads, loaded
/// module base/size ranges and managed stack frame instruction pointers.
/// </summary>
public sealed class ClrMdMemoryService : IDisposable
{
	private static readonly object NativeLoadGate = new();
	private static bool _nativePreloaded;

	private readonly object _gate = new();
	private readonly DataTarget _target;
	private readonly ClrRuntime? _runtime;
	private readonly string? _runtimeError;
	private readonly List<DebugModuleRangeInfo> _modules;
	private bool _disposed;

	[DllImport("libc", EntryPoint = "dlopen", SetLastError = true)]
	private static extern IntPtr NativeDlOpen(string fileName, int flags);

	[DllImport("libc", EntryPoint = "dlerror", SetLastError = true)]
	private static extern IntPtr NativeDlError();

	/// <summary>
	/// netcoredbg on .NET 11 needs libunwind-x86_64.so.8 in the global scope because the runtime
	/// DAC (libmscordaccore.so) references unwind symbols without a DT_NEEDED entry. ClrMD loads the
	/// DAC with dlopen in this process, so preload the same library globally before attaching.
	/// </summary>
	public static void EnsureNativeDependencies()
	{
		if (!OperatingSystem.IsLinux())
			return;
		lock (NativeLoadGate)
		{
			if (_nativePreloaded)
				return;
			foreach (string candidate in new[] { "libunwind-x86_64.so.8", "libunwind-x86_64.so", "libunwind.so.8" })
			{
				try
				{
					if (NativeDlOpen(candidate, 0x101 /* RTLD_NOW | RTLD_GLOBAL */) != IntPtr.Zero)
					{
						_nativePreloaded = true;
						return;
					}
				}
				catch
				{
					// Try the next library name; a missing libunwind only matters if the target DAC
					// depends on it, in which case CreateRuntime reports the real error.
				}
			}
		}
	}

	/// <summary>Attaches read-only to <paramref name="processId"/> and snapshots module ranges.</summary>
	public ClrMdMemoryService(int processId)
	{
		if (processId <= 0)
			throw new ArgumentOutOfRangeException(nameof(processId));
		ProcessId = processId;
		EnsureNativeDependencies();
		try
		{
			try
			{
				_target = DataTarget.AttachToProcess(processId, suspend: false);
			}
			catch (InvalidOperationException ex) when (processId == Environment.ProcessId && OperatingSystem.IsLinux())
			{
				// ClrMD's public AttachToProcess rejects the current process; fall back to its
				// Linux live data reader so own-process reads (self-inspection/tests) still use
				// real ClrMD memory reads instead of fabricated bytes.
				try
				{
					_target = CreateSelfAttachTarget();
				}
				catch (Exception selfEx)
				{
					throw new InvalidOperationException(
						$"ClrMD could not attach to process {processId}: {ex.Message} (self-attach fallback failed: {selfEx.Message})", ex);
				}
			}
			Architecture = _target.DataReader.Architecture.ToString();
		}
		catch (Exception ex)
		{
			throw new InvalidOperationException($"ClrMD could not attach to process {processId}: {ex.Message}", ex);
		}

		try
		{
			_modules = EnumerateModuleRanges(_target);
		}
		catch (Exception ex)
		{
			_target.Dispose();
			throw new InvalidOperationException($"ClrMD attached to process {processId} but could not enumerate modules: {ex.Message}", ex);
		}

		// Runtime creation needs the matching DAC. If it fails, memory reads and module ranges are
		// still real data from DataTarget.DataReader; only stack-walk pointer resolution is degraded.
		try
		{
			ClrInfo? info = _target.ClrVersions.Length > 0 ? _target.ClrVersions[0] : null;
			if (info is null)
			{
				_runtimeError = "No .NET CLR version was found in the target process.";
			}
			else
			{
				// Pass the runtime directory's DAC explicitly. ClrMD's default DAC locator can
				// block indefinitely on Linux when the target is already traced by netcoredbg;
				// the matching libmscordaccore.so next to libcoreclr.so loads immediately.
				string? dacPath = FindMatchingDacPath(info);
				try
				{
					_runtime = dacPath is not null
						? info.CreateRuntime(dacPath, ignoreMismatch: true)
						: info.CreateRuntime();
				}
				catch (Exception first)
				{
					if (dacPath is null)
					{
						_runtimeError = first.Message;
					}
					else
					{
						try
						{
							_runtime = info.CreateRuntime(dacPath, ignoreMismatch: true);
						}
						catch (Exception second)
						{
							_runtimeError = second.Message;
						}
					}
				}
			}
		}
		catch (Exception ex)
		{
			_runtimeError = ex.Message;
		}
	}

	public int ProcessId { get; }
	public string? RuntimeError => _runtimeError;
	public bool HasRuntime => _runtime is not null;
	public string Architecture { get; private set; } = string.Empty;
	public IReadOnlyList<DebugModuleRangeInfo> Modules => _modules;

	/// <summary>
	/// Reads up to <paramref name="count"/> bytes of live process memory at <paramref name="address"/>.
	/// The returned array contains only the bytes the OS actually returned; a read that yields no
	/// bytes is reported as an error.
	/// </summary>
	public DebugMemoryReadResult ReadMemory(ulong address, int count)
	{
		if (count <= 0)
			return new DebugMemoryReadResult(false, Array.Empty<byte>(), address, "The memory read size must be greater than zero.", Source: "ClrMD");
		ObjectDisposedException.ThrowIf(_disposed, this);
		// Cap a single read to keep a typo from allocating huge buffers.
		int capped = Math.Min(count, 16 * 1024 * 1024);

		var output = new List<byte>(Math.Min(capped, 64 * 1024));
		byte[] chunk = new byte[Math.Min(capped, 64 * 1024)];
		lock (_gate)
		{
			try
			{
				ulong cursor = address;
				int remaining = capped;
				while (remaining > 0)
				{
					int want = Math.Min(remaining, chunk.Length);
					Span<byte> span = chunk.AsSpan(0, want);
					int read = _target.DataReader.Read(cursor, span);
					if (read <= 0)
						break;
					for (int i = 0; i < read; i++)
						output.Add(span[i]);
					if (read < want)
						break;
					cursor += (ulong)read;
					remaining -= read;
				}
			}
			catch (Exception ex)
			{
				if (output.Count == 0)
					return new DebugMemoryReadResult(false, Array.Empty<byte>(), address,
						$"ClrMD could not read process {ProcessId} memory at 0x{address:X}: {ex.Message}", Source: "ClrMD");
			}
		}

		if (output.Count == 0)
		{
			return new DebugMemoryReadResult(false, Array.Empty<byte>(), address,
				$"ClrMD could not read process {ProcessId} memory at 0x{address:X}: the address is unmapped or the process refused the read (ptrace permissions).",
				Source: "ClrMD");
		}
		return new DebugMemoryReadResult(true, output.ToArray(), address, Source: "ClrMD");
	}

	/// <summary>
	/// Returns the managed stack frames of the OS thread matching <paramref name="threadId"/> (DAP
	/// thread ids on netcoredbg are OS thread ids). Returns an error when the runtime/DAC is
	/// unavailable or the thread has no managed frames.
	/// </summary>
	public (IReadOnlyList<ClrMdStackFrameInfo> Frames, string? Error) GetManagedStackFrames(int threadId)
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (_runtime is null)
			return (Array.Empty<ClrMdStackFrameInfo>(), _runtimeError ?? "ClrMD runtime is unavailable for this process.");
		try
		{
			ClrThread? thread = null;
			foreach (ClrThread candidate in _runtime.Threads)
			{
				if (candidate.OSThreadId == (uint)threadId)
				{
					thread = candidate;
					break;
				}
			}
			thread ??= _runtime.Threads.FirstOrDefault(t => t.ManagedThreadId == threadId);
			if (thread is null)
				return (Array.Empty<ClrMdStackFrameInfo>(), $"ClrMD found no thread {threadId} in process {ProcessId}.");
			var frames = new List<ClrMdStackFrameInfo>();
			foreach (ClrStackFrame frame in thread.EnumerateStackTrace())
			{
				string? typeName = null;
				string? methodName = null;
				try
				{
					typeName = frame.Method?.Type?.Name;
					methodName = frame.Method?.Name;
				}
				catch
				{
					// Some runtime frames have no method metadata; keep the real frame IP/name.
				}
				frames.Add(new ClrMdStackFrameInfo(
					frame.InstructionPointer,
					frame.FrameName ?? string.Empty,
					typeName,
					methodName,
					frame.Kind.ToString()));
			}
			if (frames.Count == 0)
				return (frames, $"ClrMD returned no stack frames for thread {threadId}.");
			return (frames, null);
		}
		catch (Exception ex)
		{
			return (Array.Empty<ClrMdStackFrameInfo>(), $"ClrMD stack walk failed for thread {threadId}: {ex.Message}");
		}
	}

	/// <summary>
	/// Resolves a native instruction pointer for a DAP frame. Managed frames are matched by index
	/// among managed stack frames, with function-name matching as a fallback; only real
	/// ClrStackFrame.InstructionPointer values are returned.
	/// </summary>
	public DebugInstructionPointerResult ResolveInstructionPointer(
		int threadId,
		int frameIndex,
		string? dapFunctionName,
		string? moduleName = null)
	{
		var (frames, error) = GetManagedStackFrames(threadId);
		if (error is not null)
			return new DebugInstructionPointerResult(false, 0, null, error);
		var managed = frames
			.Where(f => f.InstructionPointer != 0 && (f.Kind == "ManagedMethod" || !string.IsNullOrWhiteSpace(f.MethodName)))
			.ToList();
		if (managed.Count == 0)
			return new DebugInstructionPointerResult(false, 0, null,
				$"ClrMD found no managed stack frames with an instruction pointer on thread {threadId}.");

		// Try matching the DAP function name first (type + method), then fall back to frame index.
		if (!string.IsNullOrWhiteSpace(dapFunctionName))
		{
			string? normalized = NormalizeDapFunctionName(dapFunctionName!);
			if (!string.IsNullOrWhiteSpace(normalized))
			{
				foreach (var frame in managed)
				{
					string full = string.IsNullOrWhiteSpace(frame.TypeName)
						? frame.MethodName ?? ""
						: $"{frame.TypeName}.{frame.MethodName}";
					if (full.EndsWith(normalized!, StringComparison.OrdinalIgnoreCase) ||
						normalized!.EndsWith(full, StringComparison.OrdinalIgnoreCase))
					{
						return new DebugInstructionPointerResult(true, frame.InstructionPointer, "ClrMD stack walk", null);
					}
				}
			}
		}

		if (frameIndex >= 0 && frameIndex < managed.Count)
			return new DebugInstructionPointerResult(true, managed[frameIndex].InstructionPointer, "ClrMD stack walk", null);
		return new DebugInstructionPointerResult(true, managed[0].InstructionPointer, "ClrMD stack walk", null);
	}

	private static string? NormalizeDapFunctionName(string name)
	{
		int paren = name.IndexOf('(');
		if (paren >= 0)
			name = name[..paren];
		// DAP names omit parameter types and generic arity; keep namespace/type/method text.
		name = name.Trim();
		return name.Length == 0 ? null : name;
	}

	private static List<DebugModuleRangeInfo> EnumerateModuleRanges(DataTarget target)
	{
		var result = new List<DebugModuleRangeInfo>();
		foreach (ModuleInfo module in target.EnumerateModules())
		{
			if (module.ImageBase == 0 || module.ImageSize <= 0)
				continue;
			if (string.IsNullOrWhiteSpace(module.FileName))
				continue;
			result.Add(new DebugModuleRangeInfo(module.ImageBase, (ulong)module.ImageSize, module.FileName));
		}
		return result;
	}

	private static DataTarget CreateSelfAttachTarget()
	{
		// ClrMD 4.2 has a public LinuxLiveDataReader constructor on an internal type; construct
		// it through reflection and wrap it in the public DataTarget(IDataReader, options) ctor.
		Type? readerType = typeof(DataTarget).Assembly.GetType("Microsoft.Diagnostics.Runtime.Utilities.LinuxLiveDataReader");
		if (readerType is null)
			throw new InvalidOperationException("ClrMD does not expose LinuxLiveDataReader in this version.");
		object? instance = Activator.CreateInstance(
			readerType,
			BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
			binder: null,
			args: new object[] { Environment.ProcessId, false, new DataTargetLimits() },
			culture: null);
		if (instance is not IDataReader reader)
			throw new InvalidOperationException("ClrMD LinuxLiveDataReader is not an IDataReader.");
		return new DataTarget(reader, new DataTargetOptions());
	}

	private static string? FindMatchingDacPath(ClrInfo info)
	{
		string? runtimeModulePath = info.ModuleInfo?.FileName;
		if (!string.IsNullOrWhiteSpace(runtimeModulePath))
		{
			string? dir = Path.GetDirectoryName(runtimeModulePath);
			if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
			{
				foreach (string fileName in new[]
				{
					"libmscordaccore.so",
					"libmscordaccore.dylib",
					"mscordaccore.dll",
				})
				{
					string candidate = Path.Combine(dir, fileName);
					if (File.Exists(candidate))
						return candidate;
				}
			}
		}
		return null;
	}


	/// <summary>Enumerates the target runtime's real managed threads with ids, state, kind and top frame.</summary>
	public IReadOnlyList<ClrMdThreadInfo> GetThreadInfos()
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
		if (_runtime is null)
			return Array.Empty<ClrMdThreadInfo>();
		var result = new List<ClrMdThreadInfo>();
		try
		{
			foreach (ClrThread thread in _runtime.Threads)
			{
				try
				{
					string? category = null;
					if (thread.IsFinalizer)
						category = "Finalizer";
					else if (thread.IsGc)
						category = "GC";
					else if (thread.ManagedThreadId == 1)
						category = "Main";
					else
					{
						bool tp = false;
						try
						{
							var prop = typeof(ClrThread).GetProperty("IsThreadPoolWorker") ?? typeof(ClrThread).GetProperty("IsThreadpoolWorker");
							if (prop?.GetValue(thread) is bool b)
								tp = b;
						}
						catch
						{
						}
						if (tp)
							category = "ThreadPool";
						else if (!thread.IsAlive)
							category = "Terminated";
						else
						{
							string? frameName = null;
							try
							{
								var frame = thread.EnumerateStackTrace().FirstOrDefault();
								if (frame is not null)
									frameName = frame.Method is null ? frame.FrameName : (frame.Method.Type?.Name ?? "") + "." + frame.Method.Name;
							}
							catch
							{
							}
							if (!string.IsNullOrWhiteSpace(frameName) && frameName!.Contains("ThreadPool", StringComparison.OrdinalIgnoreCase))
								category = "ThreadPool";
							else
								category = "Worker";
						}
					}
					string? state = null;
					try { state = thread.State.ToString(); } catch { }
					string? location = null;
					try
					{
						var frame = thread.EnumerateStackTrace().FirstOrDefault();
						if (frame is not null)
						{
							location = frame.Method is null ? frame.FrameName : (frame.Method.Type?.Name ?? "") + "." + frame.Method.Name;
							try
							{
								var method = frame.Method;
								if (method is not null && frame.InstructionPointer != 0)
									location += " (0x" + frame.InstructionPointer.ToString("X", System.Globalization.CultureInfo.InvariantCulture) + ")";
							}
							catch
							{
							}
						}
					}
					catch
					{
					}
					string? appDomain = null;
					try { appDomain = thread.CurrentAppDomain?.Name; } catch { }
					result.Add(new ClrMdThreadInfo(
						(int)thread.OSThreadId,
						thread.ManagedThreadId,
						thread.IsAlive,
						thread.IsFinalizer,
						thread.IsGc,
						category,
						state,
						location,
						appDomain));
				}
				catch
				{
				}
			}
		}
		catch
		{
		}
		return result;
	}

	public void Dispose()
	{
		if (_disposed)
			return;
		_disposed = true;
		try { _runtime?.Dispose(); } catch { }
		try { _target.Dispose(); } catch { }
	}
}

/// <summary>One ClrMD stack frame, including its real native instruction pointer.</summary>
public sealed record ClrMdStackFrameInfo(
	ulong InstructionPointer,
	string FrameName,
	string? TypeName,
	string? MethodName,
	string Kind);


/// <summary>Managed thread information read from the target runtime through ClrMD.</summary>
public sealed record ClrMdThreadInfo(
	int OsThreadId,
	int ManagedThreadId,
	bool IsAlive,
	bool IsFinalizer,
	bool IsGc,
	string? Category,
	string? State,
	string? Location,
	string? AppDomain);
