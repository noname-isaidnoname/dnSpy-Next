using System.Diagnostics;
using System.Reflection;
using DnSpy.Extensions;

namespace DnSpy.Extension.Debugger;

internal readonly record struct ProcMapsSummary(bool Accessible, bool HasClr, string? RuntimeVersion);

internal readonly record struct ModuleSnapshot(List<string> Assemblies, string? RuntimeVersion);

/// <summary>
/// Linux /proc filesystem inspection helpers. Every method tolerates vanished, zombie or
/// permission-denied processes and never throws for them.
/// </summary>
internal static class ProcFs
{
	public const int MaxCommandLineLength = 200;

	private const string DeletedSuffix = " (deleted)";

	public static bool IsAvailable => OperatingSystem.IsLinux() && Directory.Exists("/proc");

	public static List<DebuggerProcessDetails> EnumerateProcessDetails()
	{
		var result = new List<DebuggerProcessDetails>();
		foreach (var summary in EnumerateProcesses())
		{
			string? fileName = TryGetExecutablePath(summary.Id) ?? TryGetFileNameFromCommandLine(summary.CommandLine);
			string? architecture = TryGetProcessArchitecture(summary.Id);
			// Linux /proc has no window title; the baseline Title column displays the /proc comm/status name.
			string? title = TryGetProcessTitle(summary.Id) ?? summary.Name;
			bool isMono = HasMonoRuntime(summary.Id) || summary.Name.Equals("mono", StringComparison.OrdinalIgnoreCase) ||
				summary.Name.StartsWith("mono-", StringComparison.OrdinalIgnoreCase) ||
				(summary.CommandLine?.Contains("mono ", StringComparison.OrdinalIgnoreCase) == true);
			bool isUnity = summary.Name.Contains("Unity", StringComparison.OrdinalIgnoreCase) ||
				(summary.CommandLine?.Contains("Unity", StringComparison.OrdinalIgnoreCase) == true) ||
				(fileName?.Contains("Unity", StringComparison.OrdinalIgnoreCase) == true);
			string? address = null;
			int? port = null;
			if (!string.IsNullOrWhiteSpace(summary.CommandLine))
			{
				var match = System.Text.RegularExpressions.Regex.Match(summary.CommandLine!, @"--debugger-agent=[^\s]*?address=([^,\s]+):(\d+)");
				if (match.Success)
				{
					address = match.Groups[1].Value;
					if (int.TryParse(match.Groups[2].Value, out int p))
						port = p;
				}
			}
			string? engineId = isUnity ? DebugProgramEngines.UnityConnect : isMono ? DebugProgramEngines.DotNetFramework : summary.IsDotNet ? DebugProgramEngines.DotNet : null;
			if (isUnity && port is null)
			{
				address ??= "127.0.0.1";
				port = 55555;
			}
			result.Add(new DebuggerProcessDetails(summary, Title: title, Architecture: architecture, FileName: fileName)
			{
				IsMono = isMono,
				IsUnity = isUnity,
				DetectedEngineId = engineId,
				DebuggerAgentAddress = address,
				DebuggerAgentPort = port,
			});
		}
		return result;
	}

	private static bool HasMonoRuntime(int pid)
	{
		try
		{
			using var reader = new StreamReader($"/proc/{pid}/maps");
			string? line;
			while ((line = reader.ReadLine()) is not null)
			{
				if (line.Contains("libmono", StringComparison.OrdinalIgnoreCase) ||
					line.Contains("mono-2.0", StringComparison.OrdinalIgnoreCase) ||
					line.Contains("libmonosgen", StringComparison.OrdinalIgnoreCase))
					return true;
			}
		}
		catch
		{
		}
		return false;
	}

	private static string? TryGetExecutablePath(int pid)
	{
		try
		{
			string linkPath = $"/proc/{pid}/exe";
			var info = new FileInfo(linkPath);
			string? target = info.LinkTarget;
			if (string.IsNullOrEmpty(target))
			{
				var resolved = File.ResolveLinkTarget(linkPath, returnFinalTarget: false);
				target = resolved?.FullName;
			}
			if (string.IsNullOrEmpty(target))
				return null;
			if (target.EndsWith(DeletedSuffix, StringComparison.Ordinal))
				target = target[..^DeletedSuffix.Length];
			return target;
		}
		catch
		{
			return null;
		}
	}

	private static string? TryGetFileNameFromCommandLine(string? commandLine)
	{
		if (string.IsNullOrWhiteSpace(commandLine))
			return null;
		int space = commandLine.IndexOf(' ');
		return space < 0 ? commandLine : commandLine[..space];
	}

	public static List<ProcessSummary> EnumerateProcesses()
	{
		var result = new List<ProcessSummary>();
		IEnumerable<string> directories;
		try
		{
			directories = Directory.EnumerateDirectories("/proc");
		}
		catch
		{
			return result;
		}

		foreach (var directory in directories)
		{
			var entryName = Path.GetFileName(directory);
			if (!int.TryParse(entryName, out int pid))
				continue;
			try
			{
				var summary = ReadProcess(pid);
				if (summary is not null)
					result.Add(summary);
			}
			catch
			{
				// The process disappeared while we were reading it, or access was denied.
			}
		}

		result.Sort(CompareProcesses);
		return result;
	}

	private static int CompareProcesses(ProcessSummary a, ProcessSummary b)
	{
		int compare = b.IsDotNet.CompareTo(a.IsDotNet);
		if (compare != 0)
			return compare;
		compare = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
		if (compare != 0)
			return compare;
		return a.Id.CompareTo(b.Id);
	}

	private static ProcessSummary? ReadProcess(int pid)
	{
		string basePath = $"/proc/{pid}";
		string? name = TryReadText($"{basePath}/comm");
		string? commandLine = TryReadCommandLine($"{basePath}/cmdline");
		if (name is null && commandLine is null)
			return null;
		name = name?.Trim();
		if (string.IsNullOrEmpty(name))
			name = commandLine is not null ? ExtractExecutableName(commandLine) : $"pid {pid}";

		var maps = InspectMaps(pid);
		string? exePath = TryGetExecutablePath(pid);
		bool exeIsDotNet = false;
		if (!string.IsNullOrWhiteSpace(exePath))
		{
			string exeName = Path.GetFileName(exePath);
			exeIsDotNet = exeName.Equals("dotnet", StringComparison.OrdinalIgnoreCase) ||
				exeName.StartsWith("dotnet-", StringComparison.OrdinalIgnoreCase) ||
				IsManagedAssembly(exePath);
		}
		bool isDotNet = maps.Accessible
			? (maps.HasClr || exeIsDotNet)
			: IsDotNetHeuristic(name, commandLine);

		return new ProcessSummary(pid, name, commandLine, isDotNet, maps.RuntimeVersion);
	}

	private static string ExtractExecutableName(string commandLine)
	{
		int space = commandLine.IndexOf(' ');
		string first = space < 0 ? commandLine : commandLine[..space];
		try
		{
			var fileName = Path.GetFileName(first);
			return string.IsNullOrEmpty(fileName) ? first : fileName;
		}
		catch
		{
			return first;
		}
	}

	private static bool IsDotNetHeuristic(string name, string? commandLine)
	{
		if (name.Equals("dotnet", StringComparison.OrdinalIgnoreCase))
			return true;
		return commandLine is not null && commandLine.Contains("dotnet", StringComparison.OrdinalIgnoreCase);
	}

	private static string? TryReadText(string path)
	{
		try
		{
			return File.ReadAllText(path);
		}
		catch
		{
			return null;
		}
	}

	private static string? TryReadCommandLine(string path)
	{
		try
		{
			byte[] bytes = File.ReadAllBytes(path);
			if (bytes.Length == 0)
				return null;

			var parts = new List<string>();
			int start = 0;
			for (int i = 0; i <= bytes.Length; i++)
			{
				if (i == bytes.Length || bytes[i] == 0)
				{
					if (i > start)
						parts.Add(System.Text.Encoding.UTF8.GetString(bytes, start, i - start));
					start = i + 1;
				}
			}
			if (parts.Count == 0)
				return null;

			string commandLine = string.Join(' ', parts);
			if (commandLine.Length > MaxCommandLineLength)
				commandLine = commandLine[..(MaxCommandLineLength - 3)] + "...";
			return commandLine;
		}
		catch
		{
			return null;
		}
	}

	/// <summary>
	/// Streams /proc/&lt;pid&gt;/maps looking for the CoreCLR runtime libraries.
	/// Stops as soon as libcoreclr.so and its version directory have been found.
	/// </summary>
	public static ProcMapsSummary InspectMaps(int pid)
	{
		bool accessible = false;
		bool hasClr = false;
		string? runtimeVersion = null;
		try
		{
			using var reader = new StreamReader($"/proc/{pid}/maps");
			accessible = true;
			string? line;
			while ((line = reader.ReadLine()) is not null)
			{
				bool coreClr = line.Contains("libcoreclr.so", StringComparison.Ordinal);
				bool clrJit = !coreClr && line.Contains("libclrjit.so", StringComparison.Ordinal);
				if (!coreClr && !clrJit)
					continue;
				hasClr = true;
				if (coreClr)
				{
					var mapPath = ExtractMapsPath(line);
					if (mapPath is not null)
						runtimeVersion ??= TryGetRuntimeVersionFromRuntimeBinary(mapPath);
					break;
				}
			}
		}
		catch
		{
			// Access denied, or the process vanished.
		}
		return new ProcMapsSummary(accessible, hasClr, runtimeVersion);
	}

	public static List<string> GetLoadedManagedAssemblies(int pid)
	{
		var candidates = new HashSet<string>(StringComparer.Ordinal);
		try
		{
			using var reader = new StreamReader($"/proc/{pid}/maps");
			string? line;
			while ((line = reader.ReadLine()) is not null)
			{
				if (!line.Contains(".dll", StringComparison.OrdinalIgnoreCase))
					continue;
				var mapPath = ExtractMapsPath(line);
				if (mapPath is null || !mapPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
					continue;
				candidates.Add(mapPath);
			}
		}
		catch
		{
			// Access denied, or the process vanished.
		}
		return ValidateManagedAssemblies(candidates);
	}

	public static ModuleSnapshot GetLoadedManagedAssembliesFromModules(int pid)
	{
		var candidates = new HashSet<string>(StringComparer.Ordinal);
		string? runtimeVersion = null;
		try
		{
			using var process = pid == Environment.ProcessId
				? Process.GetCurrentProcess()
				: Process.GetProcessById(pid);
			foreach (ProcessModule module in process.Modules)
			{
				var file = module.FileName;
				if (string.IsNullOrEmpty(file))
					continue;
				var fileName = Path.GetFileName(file);
				if (runtimeVersion is null &&
					(fileName.Equals("coreclr.dll", StringComparison.OrdinalIgnoreCase) ||
					 fileName.Equals("libcoreclr.so", StringComparison.OrdinalIgnoreCase)))
				{
					runtimeVersion = TryGetRuntimeVersionFromRuntimeBinary(file);
				}
				if (file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
					candidates.Add(file);
			}
		}
		catch
		{
			// Process vanished or module enumeration is not permitted.
		}
		return new ModuleSnapshot(ValidateManagedAssemblies(candidates), runtimeVersion);
	}

	private static List<string> ValidateManagedAssemblies(HashSet<string> candidates)
	{
		var result = new List<string>();
		foreach (var path in candidates)
		{
			if (IsManagedAssembly(path))
				result.Add(path);
		}
		result.Sort(StringComparer.Ordinal);
		return result;
	}

	private static bool IsManagedAssembly(string path)
	{
		try
		{
			_ = AssemblyName.GetAssemblyName(path);
			return true;
		}
		catch
		{
			// Native library with a .dll extension, deleted file, or unreadable metadata.
			return false;
		}
	}

	/// <summary>Reads the ELF header of the process executable to report its architecture.</summary>
	public static string? TryGetProcessArchitecture(int pid)
	{
		try
		{
			Span<byte> header = stackalloc byte[20];
			using var stream = new FileStream($"/proc/{pid}/exe", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
			int read = 0;
			while (read < header.Length)
			{
				int n = stream.Read(header[read..]);
				if (n <= 0)
					break;
				read += n;
			}
			if (read < 20)
				return null;
			if (header[0] != 0x7F || header[1] != (byte)'E' || header[2] != (byte)'L' || header[3] != (byte)'F')
				return null;

			bool littleEndian = header[5] == 1;
			ushort machine = littleEndian
				? (ushort)(header[18] | (header[19] << 8))
				: (ushort)((header[18] << 8) | header[19]);
			return machine switch
			{
				0x03 => "x86",
				0x08 => "mips",
				0x14 => "ppc",
				0x15 => "ppc64",
				0x16 => "s390x",
				0x28 => "arm",
				0x3E => "x64",
				0xB7 => "arm64",
				0xF3 => "riscv64",
				0x102 => "loongarch64",
				_ => null,
			};
		}
		catch
		{
			return null;
		}
	}

	/// <summary>
	/// Extracts the pathname from a /proc/&lt;pid&gt;/maps line. The pathname starts at the first '/'
	/// (the preceding fields are hex ranges, permissions, offsets, device and inode) and may contain
	/// spaces.
	/// </summary>
	private static string? ExtractMapsPath(string line)
	{
		int slash = line.IndexOf('/');
		if (slash < 0)
			return null;
		string path = line[slash..].Trim();
		if (path.EndsWith(DeletedSuffix, StringComparison.Ordinal))
			path = path[..^DeletedSuffix.Length];
		return path.Length > 0 ? path : null;
	}

	/// <summary>
	/// Extracts a runtime version from a CoreCLR binary path such as
	/// <c>/usr/share/dotnet/shared/Microsoft.NETCore.App/11.0.1/libcoreclr.so</c>.
	/// Returns null when the parent directory is not a numeric version.
	/// </summary>
	/// <summary>Reads /proc/&lt;pid&gt;/comm (falling back to the Name: line in /proc/&lt;pid&gt;/status).</summary>
	public static string? TryGetProcessTitle(int pid)
	{
		string? comm = TryReadText($"/proc/{pid}/comm")?.Trim();
		if (!string.IsNullOrEmpty(comm))
			return comm;
		string? status = TryReadText($"/proc/{pid}/status");
		if (!string.IsNullOrEmpty(status))
		{
			foreach (string line in status.Split('\n'))
			{
				if (line.StartsWith("Name:", StringComparison.Ordinal))
				{
					string name = line["Name:".Length..].Trim();
					if (name.Length > 0)
						return name;
				}
			}
		}
		return null;
	}

	/// <summary>Real process comm name (used for tracepoint $PNAME and ProcessName breakpoint filters).</summary>
	public static string? TryGetProcessName(int pid)
	{
		if (pid <= 0)
			return null;
		if (IsAvailable)
			return TryGetProcessTitle(pid);
		try
		{
			using var process = Process.GetProcessById(pid);
			return process.ProcessName;
		}
		catch
		{
			return null;
		}
	}

	public static string? TryGetRuntimeVersionFromRuntimeBinary(string runtimeBinaryPath)
	{
		try
		{
			var directory = Path.GetDirectoryName(runtimeBinaryPath);
			if (string.IsNullOrEmpty(directory))
				return null;
			var candidate = Path.GetFileName(directory);
			if (string.IsNullOrEmpty(candidate))
				return null;
			if (char.IsDigit(candidate[0]) && candidate.Contains('.'))
				return candidate;
			return null;
		}
		catch
		{
			return null;
		}
	}
}
