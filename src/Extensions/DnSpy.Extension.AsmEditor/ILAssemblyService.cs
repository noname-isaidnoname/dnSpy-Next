using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using DnSpy.Extensions;

namespace DnSpy.Extension.AsmEditor;

/// <summary>
/// Assembles textual IL into a PE assembly using the Microsoft ILAsm 11 native tool shipped in the
/// platform-specific runtime.{rid}.Microsoft.NETCore.ILAsm package (ilasm on Linux, ilasm.exe on Windows).
/// </summary>
public sealed class ILAssemblyService : IILAssemblyService
{
	private const string ILAsmPackageVersion = "11.0.1";

	private static string PlatformRid
	{
		get
		{
			string arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
			return OperatingSystem.IsWindows() ? "win-" + arch : "linux-" + arch;
		}
	}

	private static string ILAsmExecutableName => OperatingSystem.IsWindows() ? "ilasm.exe" : "ilasm";
	private static string ILAsmPackageId => $"runtime.{PlatformRid}.microsoft.netcore.ilasm";
	private static string ILAsmRelativePath => Path.Combine("runtimes", PlatformRid, "native", ILAsmExecutableName);

	private static readonly string[] BaseDirectoryCandidates = BuildBaseDirectoryCandidates();

	private static string[] BuildBaseDirectoryCandidates()
	{
		var candidates = new List<string>();
		foreach (var name in new[] { ILAsmExecutableName, OperatingSystem.IsWindows() ? "ilasm" : "ilasm.exe" })
		{
			if (!candidates.Contains(name, StringComparer.OrdinalIgnoreCase))
				candidates.Add(name);
			var toolPath = Path.Combine("tools", name);
			if (!candidates.Contains(toolPath, StringComparer.OrdinalIgnoreCase))
				candidates.Add(toolPath);
		}
		candidates.Add(ILAsmRelativePath);
		return candidates.ToArray();
	}

	public string? FindILAsmPath()
	{
		foreach (var candidate in EnumerateCandidates())
		{
			if (string.IsNullOrWhiteSpace(candidate))
				continue;
			string fullPath;
			try
			{
				fullPath = Path.GetFullPath(candidate);
			}
			catch
			{
				continue;
			}
			if (!File.Exists(fullPath))
				continue;
			var ready = EnsureExecutable(fullPath);
			if (ready is not null)
				return ready;
		}
		return null;
	}

	private static IEnumerable<string> EnumerateCandidates()
	{
		var envPath = Environment.GetEnvironmentVariable("ILASM_PATH");
		if (!string.IsNullOrWhiteSpace(envPath))
		{
			if (Directory.Exists(envPath))
				yield return Path.Combine(envPath, ILAsmExecutableName);
			else
				yield return envPath;
		}

		var searchDirectories = new List<string>();
		AddDirectory(searchDirectories, AppContext.BaseDirectory);
		var assemblyDir = Path.GetDirectoryName(typeof(ILAssemblyService).Assembly.Location);
		AddDirectory(searchDirectories, assemblyDir);

		foreach (var dir in searchDirectories)
		{
			foreach (var relative in BaseDirectoryCandidates)
				yield return Path.Combine(dir, relative);
		}

		var nugetRoot = Environment.GetEnvironmentVariable("NUGET_PACKAGES");
		if (string.IsNullOrWhiteSpace(nugetRoot))
		{
			var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
			if (!string.IsNullOrWhiteSpace(home))
				nugetRoot = Path.Combine(home, ".nuget", "packages");
		}
		if (string.IsNullOrWhiteSpace(nugetRoot))
			yield break;

		var packageRoot = Path.Combine(nugetRoot, ILAsmPackageId);
		yield return Path.Combine(packageRoot, ILAsmPackageVersion, ILAsmRelativePath);
		// Fall back to any restored version if the pinned version is not present.
		string[] versionDirs;
		try
		{
			versionDirs = Directory.Exists(packageRoot)
				? Directory.GetDirectories(packageRoot)
				: [];
		}
		catch
		{
			versionDirs = [];
		}
		foreach (var versionDir in versionDirs)
			yield return Path.Combine(versionDir, ILAsmRelativePath);
	}

	private static void AddDirectory(List<string> directories, string? directory)
	{
		if (string.IsNullOrWhiteSpace(directory))
			return;
		try
		{
			var full = Path.GetFullPath(directory);
			if (Directory.Exists(full) && !directories.Contains(full, StringComparer.OrdinalIgnoreCase))
				directories.Add(full);
		}
		catch
		{
			// ignore invalid directories
		}
	}

	private static string? EnsureExecutable(string filePath)
	{
		if (OperatingSystem.IsWindows())
			return filePath;

		try
		{
			if (IsExecutable(filePath))
				return filePath;
		}
		catch
		{
			// fall through to copying
		}

		try
		{
			var cacheDir = Path.Combine(Path.GetTempPath(), "dnspy-next-tools");
			Directory.CreateDirectory(cacheDir);
			var destination = Path.Combine(cacheDir, "ilasm");
			File.Copy(filePath, destination, overwrite: true);
			if (!TryMakeExecutable(destination))
				return null;
			return IsExecutable(destination) ? destination : null;
		}
		catch
		{
			return null;
		}
	}

	private static bool IsExecutable(string filePath)
	{
		if (!File.Exists(filePath))
			return false;
		if (OperatingSystem.IsWindows())
			return true;
		var mode = File.GetUnixFileMode(filePath);
		const UnixFileMode executeBits = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
		return (mode & executeBits) != 0;
	}

	private static bool TryMakeExecutable(string filePath)
	{
		if (OperatingSystem.IsWindows())
			return false;
		try
		{
			const UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
				UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
				UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
			File.SetUnixFileMode(filePath, mode);
			return true;
		}
		catch
		{
			try
			{
				using var chmod = new Process
				{
					StartInfo = new ProcessStartInfo
					{
						FileName = "chmod",
						UseShellExecute = false,
						RedirectStandardError = true,
						RedirectStandardOutput = true,
					},
				};
				chmod.StartInfo.ArgumentList.Add("+x");
				chmod.StartInfo.ArgumentList.Add(filePath);
				if (!chmod.Start())
					return false;
				chmod.WaitForExit(10_000);
				return chmod.ExitCode == 0;
			}
			catch
			{
				return false;
			}
		}
	}

	public async Task<ILAssembleResult> AssembleAsync(string ilSource, string outputPath, bool dll = true, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var sw = Stopwatch.StartNew();

		if (string.IsNullOrWhiteSpace(ilSource))
			return Failure("IL source is required.", sw, null);
		if (string.IsNullOrWhiteSpace(outputPath))
			return Failure("Output path is required.", sw, null);

		string fullOutputPath;
		try
		{
			fullOutputPath = Path.GetFullPath(outputPath);
		}
		catch (Exception ex)
		{
			return Failure($"Invalid output path '{outputPath}': {ex.Message}", sw, null);
		}

		var ilasmPath = FindILAsmPath();
		if (ilasmPath is null)
			return Failure($"Microsoft ILAsm (ilasm) was not found. Ensure the {ILAsmPackageId} package is restored or set ILASM_PATH.", sw, null);

		string? tempDir = null;
		try
		{
			var outputDirectory = Path.GetDirectoryName(fullOutputPath);
			if (!string.IsNullOrEmpty(outputDirectory))
				Directory.CreateDirectory(outputDirectory);

			tempDir = Path.Combine(Path.GetTempPath(), "dnspy-ilasm-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(tempDir);

			var tempIlPath = Path.Combine(tempDir, "input.il");
			var normalized = ilSource.Replace("\r\n", "\n").Replace('\r', '\n');
			await File.WriteAllTextAsync(tempIlPath, normalized, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), cancellationToken).ConfigureAwait(false);

			var tempOutputPath = Path.Combine(tempDir, dll ? "output.dll" : "output.exe");

			var startInfo = new ProcessStartInfo
			{
				FileName = ilasmPath,
				WorkingDirectory = tempDir,
				UseShellExecute = false,
				CreateNoWindow = true,
				RedirectStandardOutput = true,
				RedirectStandardError = true,
			};
			startInfo.ArgumentList.Add(dll ? "-dll" : "-exe");
			startInfo.ArgumentList.Add("-quiet");
			startInfo.ArgumentList.Add("-nologo");
			startInfo.ArgumentList.Add($"-output={tempOutputPath}");
			startInfo.ArgumentList.Add(tempIlPath);

			using var process = new Process { StartInfo = startInfo };
			try
			{
				if (!process.Start())
					return Failure("Failed to start ilasm.", sw, null);

				var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
				var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

				try
				{
					await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
				}
				catch (OperationCanceledException)
				{
					TryKillProcessTree(process);
					throw;
				}

				var stdout = await stdoutTask.ConfigureAwait(false);
				var stderr = await stderrTask.ConfigureAwait(false);
				var combined = CombineOutput(stdout, stderr);
				var exitCode = process.ExitCode;

				cancellationToken.ThrowIfCancellationRequested();

				if (exitCode != 0 || !File.Exists(tempOutputPath))
				{
					var error = BuildError(stderr, stdout, combined, exitCode);
					return new ILAssembleResult(false, combined, error, null, sw.Elapsed);
				}

				try
				{
					File.Move(tempOutputPath, fullOutputPath, overwrite: true);
				}
				catch (Exception ex)
				{
					return new ILAssembleResult(false, combined, $"Failed to write output '{fullOutputPath}': {ex.Message}", null, sw.Elapsed);
				}

				return new ILAssembleResult(true, combined, null, fullOutputPath, sw.Elapsed);
			}
			catch (OperationCanceledException)
			{
				TryKillProcessTree(process);
				throw;
			}
			catch (Exception ex)
			{
				TryKillProcessTree(process);
				return new ILAssembleResult(false, string.Empty, $"Failed to run ilasm: {ex.Message}", null, sw.Elapsed);
			}
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			return new ILAssembleResult(false, string.Empty, $"Failed to assemble IL: {ex.Message}", null, sw.Elapsed);
		}
		finally
		{
			if (tempDir is not null)
				TryDeleteDirectory(tempDir);
		}
	}

	public async Task<ILAssembleResult> AssembleFileAsync(string ilFilePath, string outputPath, bool dll = true, CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var sw = Stopwatch.StartNew();

		if (string.IsNullOrWhiteSpace(ilFilePath))
			return Failure("IL file path is required.", sw, null);
		if (string.IsNullOrWhiteSpace(outputPath))
			return Failure("Output path is required.", sw, null);

		string ilSource;
		try
		{
			if (!File.Exists(ilFilePath))
				return Failure($"IL file not found: {ilFilePath}", sw, null);
			ilSource = await File.ReadAllTextAsync(ilFilePath, cancellationToken).ConfigureAwait(false);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch (Exception ex)
		{
			return Failure($"Failed to read IL file '{ilFilePath}': {ex.Message}", sw, null);
		}

		return await AssembleAsync(ilSource, outputPath, dll, cancellationToken).ConfigureAwait(false);
	}

	private static ILAssembleResult Failure(string error, Stopwatch sw, string? output) =>
		new(false, output ?? string.Empty, error, null, sw.Elapsed);

	private static string CombineOutput(string stdout, string stderr)
	{
		var outText = (stdout ?? string.Empty).Trim();
		var errText = (stderr ?? string.Empty).Trim();
		if (outText.Length == 0)
			return errText;
		if (errText.Length == 0)
			return outText;
		return outText + Environment.NewLine + errText;
	}

	private static string BuildError(string stderr, string stdout, string combined, int exitCode)
	{
		var errText = (stderr ?? string.Empty).Trim();
		if (errText.Length > 0)
			return errText;
		var outText = (stdout ?? string.Empty).Trim();
		if (outText.Length > 0)
		{
			// Keep the tail so the actual ilasm diagnostic is not buried in noise.
			var lines = outText.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
			if (lines.Length > 20)
				return string.Join(Environment.NewLine, lines[^20..]);
			return outText;
		}
		if (combined.Length > 0)
			return combined;
		return $"ilasm exited with code {exitCode}.";
	}

	private static void TryKillProcessTree(Process process)
	{
		try
		{
			if (!process.HasExited)
				process.Kill(entireProcessTree: true);
		}
		catch
		{
			// process may have already exited
		}
	}

	private static void TryDeleteDirectory(string path)
	{
		try
		{
			if (Directory.Exists(path))
				Directory.Delete(path, recursive: true);
		}
		catch
		{
			// best-effort cleanup
		}
	}
}
