using System.Collections.Concurrent;
using DnSpy.Extension.Debugger;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class DebuggerExtensionTests
{
	private sealed class FakeExtensionHost : IExtensionHost
	{
		public string AppVersion => "test";

		public List<ExtensionFeature> Features { get; } = new();

		public List<(string Message, ExtensionLogLevel Level)> Logs { get; } = new();

		public void RegisterFeature(ExtensionFeature feature) => Features.Add(feature);

		public void Log(string message, ExtensionLogLevel level = ExtensionLogLevel.Info) => Logs.Add((message, level));
	}

	private static string FindDotNet()
	{
		if (File.Exists("/usr/bin/dotnet"))
			return "/usr/bin/dotnet";
		return "dotnet";
	}

	private static async Task<DebugSessionInfo> WaitForExitAsync(
		IDebuggerExtension extension,
		DebugSessionInfo session,
		int timeoutSeconds = 10)
	{
		var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(timeoutSeconds);
		DebugSessionInfo current = session;
		while (DateTime.UtcNow < deadline)
		{
			current = extension.Sessions.Single(s => s.Id == session.Id);
			if (current.State == "Exited" && current.ExitCode is not null)
				return current;
			await Task.Delay(10);
		}
		return current;
	}

	[Fact]
	public void Metadata_And_Initialize_ExposesFeatures()
	{
		IDebuggerExtension extension = new DebuggerExtension();

		Assert.Equal("DnSpy.Debugger", extension.Id);
		Assert.Equal("Debugger & Diagnostics", extension.Name);
		Assert.Equal("0.1.0", extension.Version);
		Assert.Equal("Debugging", extension.Category);
		Assert.False(string.IsNullOrWhiteSpace(extension.Description));

		var host = new FakeExtensionHost();
		extension.Initialize(host);

		Assert.True(host.Features.Count >= 3);
		Assert.Contains(host.Features, f => f.Id == "debug-processes");
		Assert.Contains(host.Features, f => f.Id == "debug-launch");
		Assert.Contains(host.Features, f => f.Id == "debug-diagnostics");
		Assert.DoesNotContain(host.Features, f => f.Id == "debug-breakpoints");
		Assert.All(host.Features, f => Assert.Equal("Debugging", f.Category));

		var log = Assert.Single(host.Logs);
		Assert.Equal(ExtensionLogLevel.Info, log.Level);
		Assert.False(string.IsNullOrWhiteSpace(log.Message));
	}

	[Fact]
	public void GetProcesses_ContainsCurrentProcess_AndDoesNotThrow()
	{
		IDebuggerExtension extension = new DebuggerExtension();

		var processes = extension.GetProcesses();

		Assert.NotEmpty(processes);
		var self = Assert.Single(processes, p => p.Id == Environment.ProcessId);
		Assert.False(string.IsNullOrWhiteSpace(self.Name));
		if (OperatingSystem.IsLinux())
			Assert.True(self.IsDotNet);

		// Dotnet processes sort ahead of non-dotnet ones.
		bool seenNonDotNet = false;
		foreach (var process in processes)
		{
			if (process.IsDotNet && seenNonDotNet)
				Assert.Fail("A .NET process appeared after a non-.NET process in the sorted list.");
			if (!process.IsDotNet)
				seenNonDotNet = true;
		}
	}

	[Fact]
	public async Task LaunchAsync_DotNetVersion_CapturesOutputExitCodeAndEvents()
	{
		IDebuggerExtension extension = new DebuggerExtension();
		var outputEvents = new ConcurrentQueue<string>();
		var changedEvents = new ConcurrentQueue<DebugSessionInfo>();
		extension.SessionOutputReceived += (_, chunk) => outputEvents.Enqueue(chunk);
		extension.SessionChanged += (_, info) => changedEvents.Enqueue(info);

		var session = await extension.LaunchAsync(new DebugLaunchOptions(FindDotNet(), "--version"));
		try
		{
			Assert.False(string.IsNullOrWhiteSpace(session.Id));
			Assert.True(session.ProcessId > 0);
			Assert.True(session.State is "Running" or "Exited");
			Assert.Contains(extension.Sessions, s => s.Id == session.Id);

			var exited = await WaitForExitAsync(extension, session);
			Assert.Equal("Exited", exited.State);
			Assert.Equal(0, exited.ExitCode);

			var output = await extension.GetOutputAsync(session.Id);
			Assert.NotNull(output);
			Assert.Contains("11.", output);
			Assert.Contains(outputEvents, chunk => chunk.Contains("11."));
			Assert.Contains(changedEvents, info => info.Id == session.Id && info.State == "Exited" && info.ExitCode == 0);

			// clear: true returns the buffered text and empties the buffer.
			var cleared = await extension.GetOutputAsync(session.Id, clear: true);
			Assert.Equal(output, cleared);
			Assert.Equal(string.Empty, await extension.GetOutputAsync(session.Id));

			// Stopping an already exited session is safe and keeps its state.
			await extension.StopAsync(session.Id);
			Assert.Equal("Exited", extension.Sessions.Single(s => s.Id == session.Id).State);
			Assert.Null(extension.GetLastError(session.Id));
		}
		finally
		{
			if (extension.Sessions.Any(s => s.Id == session.Id && s.State == "Running"))
				await extension.StopAsync(session.Id);
		}
	}

	[Fact]
	public async Task LaunchAsync_ShellScript_CapturesStdoutAndPrefixedStderr()
	{
		if (!File.Exists("/bin/sh"))
			return;

		IDebuggerExtension extension = new DebuggerExtension();
		var session = await extension.LaunchAsync(new DebugLaunchOptions(
			"/bin/sh",
			"-c \"echo hello-out; echo hello-err 1>&2\""));
		try
		{
			var exited = await WaitForExitAsync(extension, session);
			Assert.Equal("Exited", exited.State);
			Assert.Equal(0, exited.ExitCode);

			var output = await extension.GetOutputAsync(session.Id);
			Assert.NotNull(output);
			Assert.Contains("hello-out", output);
			Assert.Contains("[stderr] hello-err", output);
		}
		finally
		{
			if (extension.Sessions.Any(s => s.Id == session.Id && s.State == "Running"))
				await extension.StopAsync(session.Id);
		}
	}

	[Fact]
	public async Task StopAsync_KillsRunningProcessTree_AndMissingSessionThrows()
	{
		IDebuggerExtension extension = new DebuggerExtension();

		await Assert.ThrowsAsync<KeyNotFoundException>(() => extension.StopAsync("does-not-exist"));
		Assert.Null(await extension.GetOutputAsync("does-not-exist"));
		Assert.Null(extension.GetLastError("does-not-exist"));

		string sleepPath = File.Exists("/usr/bin/sleep") ? "/usr/bin/sleep" : "sleep";
		if (!File.Exists("/usr/bin/sleep"))
		{
			// Only run the kill test where the sleep utility is available on PATH.
			var resolved = Environment.GetEnvironmentVariable("PATH")?
				.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
				.Select(d => Path.Combine(d, "sleep"))
				.FirstOrDefault(File.Exists);
			if (resolved is null)
				return;
			sleepPath = resolved;
		}

		var session = await extension.LaunchAsync(new DebugLaunchOptions(sleepPath, "30"));
		Assert.Equal("Running", session.State);

		await extension.StopAsync(session.Id);

		var exited = await WaitForExitAsync(extension, session, timeoutSeconds: 5);
		Assert.Equal("Exited", exited.State);
		Assert.NotNull(exited.ExitCode);
		Assert.NotEqual(0, exited.ExitCode);

		// Safe to call again after exit.
		await extension.StopAsync(session.Id);
	}

	[Fact]
	public async Task LaunchAsync_InvalidPaths_ThrowFileNotFoundException()
	{
		IDebuggerExtension extension = new DebuggerExtension();
		string missing = Path.Combine(Path.GetTempPath(), "dnspy-debugger-tests", Guid.NewGuid().ToString("N"));

		await Assert.ThrowsAsync<FileNotFoundException>(() =>
			extension.LaunchAsync(new DebugLaunchOptions($"{missing}-native")));
		await Assert.ThrowsAsync<FileNotFoundException>(() =>
			extension.LaunchAsync(new DebugLaunchOptions($"{missing}.dll")));
		await Assert.ThrowsAsync<FileNotFoundException>(() =>
			extension.LaunchAsync(new DebugLaunchOptions($"definitely-not-on-path-{Guid.NewGuid():N}")));
		await Assert.ThrowsAsync<ArgumentException>(() =>
			extension.LaunchAsync(new DebugLaunchOptions("   ")));

		Assert.Empty(extension.Sessions);
	}

	[Fact]
	public async Task CaptureSnapshotAsync_CurrentProcess_ReportsRuntimeAndAssemblies()
	{
		IDebuggerExtension extension = new DebuggerExtension();

		var snapshot = await extension.CaptureSnapshotAsync(Environment.ProcessId);

		Assert.Equal(Environment.ProcessId, snapshot.ProcessId);
		Assert.True(snapshot.Success, snapshot.Error);
		Assert.Null(snapshot.Error);
		Assert.False(string.IsNullOrWhiteSpace(snapshot.RuntimeVersion));
		Assert.False(string.IsNullOrWhiteSpace(snapshot.ProcessArchitecture));
		Assert.False(string.IsNullOrWhiteSpace(snapshot.OsDescription));
		Assert.NotEmpty(snapshot.LoadedAssemblies);
		Assert.Contains(snapshot.LoadedAssemblies, path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
		Assert.All(snapshot.LoadedAssemblies, path => Assert.True(Path.IsPathRooted(path)));
		// Distinct sorted list.
		Assert.Equal(snapshot.LoadedAssemblies.Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal), snapshot.LoadedAssemblies);
	}

	[Fact]
	public async Task CaptureSnapshotAsync_UnknownProcess_ReturnsFailureSnapshot()
	{
		IDebuggerExtension extension = new DebuggerExtension();
		int bogusPid = int.MaxValue;

		var snapshot = await extension.CaptureSnapshotAsync(bogusPid);

		Assert.Equal(bogusPid, snapshot.ProcessId);
		Assert.False(snapshot.Success);
		Assert.False(string.IsNullOrWhiteSpace(snapshot.Error));
		Assert.Empty(snapshot.LoadedAssemblies);
		Assert.Null(snapshot.RuntimeVersion);
	}
}
