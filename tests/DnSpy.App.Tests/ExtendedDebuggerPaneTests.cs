using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class ExtendedDebuggerPaneTests
{
	private static string FindRepoRoot()
	{
		var current = new DirectoryInfo(AppContext.BaseDirectory);
		while (current is not null)
		{
			if (File.Exists(Path.Combine(current.FullName, "samples", "DnSpy.SampleConsole", "Program.cs")) &&
				Directory.Exists(Path.Combine(current.FullName, "tools", "netcoredbg")))
				return current.FullName;
			current = current.Parent;
		}
		throw new InvalidOperationException($"Could not locate the dnSpy repository root from '{AppContext.BaseDirectory}'.");
	}

	private static string EnsureSampleConsole(out string sourcePath)
	{
		string sampleDirectory = Path.Combine(FindRepoRoot(), "samples", "DnSpy.SampleConsole");
		sourcePath = Path.Combine(sampleDirectory, "Program.cs");
		string dll = Path.Combine(sampleDirectory, "bin", "Debug", "net11.0", "DnSpy.SampleConsole.dll");
		if (File.Exists(dll))
			return dll;
		var psi = new ProcessStartInfo("dotnet", $"build \"{Path.Combine(sampleDirectory, "DnSpy.SampleConsole.csproj")}\" -c Debug --nologo -v q")
		{
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			UseShellExecute = false,
			WorkingDirectory = FindRepoRoot(),
		};
		using var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start 'dotnet build' for DnSpy.SampleConsole.");
		string stdout = process.StandardOutput.ReadToEnd();
		string stderr = process.StandardError.ReadToEnd();
		if (!process.WaitForExit(120_000) || !File.Exists(dll))
			throw new InvalidOperationException($"DnSpy.SampleConsole did not build to '{dll}'.{Environment.NewLine}{stdout}{Environment.NewLine}{stderr}");
		return dll;
	}

	private static async Task<bool> WaitForOutputAsync(DebuggerWindow window, string expected, int timeoutMs = 5000)
	{
		var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
		while (DateTime.UtcNow < deadline)
		{
			Dispatcher.UIThread.RunJobs();
			if (window.ViewModel.OutputText.Contains(expected, StringComparison.Ordinal))
				return true;
			await Task.Delay(10);
		}
		Dispatcher.UIThread.RunJobs();
		return window.ViewModel.OutputText.Contains(expected, StringComparison.Ordinal);
	}

	private static int FindCodeLine(string sourcePath, string marker)
	{
		string[] lines = File.ReadAllLines(sourcePath);
		for (int i = 0; i < lines.Length; i++)
		{
			if (lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal))
				continue;
			if (lines[i].Contains(marker, StringComparison.Ordinal))
				return i + 1;
		}
		throw new InvalidOperationException($"Marker '{marker}' was not found in '{sourcePath}'.");
	}

	[AvaloniaFact]
	public async Task DebuggerWindow_EditAndContinue_AppliesWorkspaceEditedIlLive()
	{
		string profile = Path.Combine(Path.GetTempPath(), "dnspy-next-ext-enc-" + Guid.NewGuid().ToString("N"));
		DebuggerWindow? window = null;
		try
		{
			string sample = EnsureSampleConsole(out string source);
			int startLine = FindCodeLine(source, "int sum = a + b;");
			var settings = new SettingsService(profile);
			var dialogs = new HeadlessDialogService();
			var main = new MainWindowViewModel(settings, dialogs);
			var assembly = main.Workspace.LoadAssembly(sample);
			var addMethod = assembly.AllTypeDefs
				.FirstOrDefault(t => string.Equals(t.FullName, "DnSpy.SampleConsole.Program", StringComparison.Ordinal))
				?.Methods.FirstOrDefault(m => string.Equals(m.Name?.String, "Add", StringComparison.Ordinal));
			Assert.NotNull(addMethod);
			int token = unchecked((int)addMethod!.MDToken.Raw);
			// This is the same IL-editor mutation path used by the IL Instructions dialog.
			var ilEdit = DnSpy.Core.MethodBodyCommands.ReplaceMethodBodyWithStub(assembly, token, DnSpy.Core.IlStubKind.ReturnDefault);
			Assert.True(ilEdit.Success, ilEdit.Error);

			window = new DebuggerWindow(main);
			window.Show();
			Dispatcher.UIThread.RunJobs();

			Assert.True(await window.SetBreakpointsAsync(source, new[] { startLine }));
			Assert.True(await window.LaunchAsync(sample, null, stopAtEntry: false));
			Assert.True(await window.WaitForStoppedAsync(20_000),
				$"Debugger did not stop. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}");
			Assert.Equal(startLine, window.ViewModel.SelectedFrame?.Line);
			Assert.True(window.ViewModel.SupportsEditAndContinue);

			// Invoke the existing EnC UI command with no explicit edits: it must read the edited IL
			// from the workspace, generate real Roslyn deltas, and send applyDeltas.
			Assert.True(await window.ViewModel.ApplyEditAndContinueAsync(),
				$"EnC failed: {window.ViewModel.CurrentStatus}");

			Assert.True(await window.ViewModel.ContinueAsync());
			Assert.True(await window.WaitForExitAsync(15_000));
			// Debuggee stdout can arrive on the UI dispatcher just after the exit signal; wait for
			// the captured output instead of asserting on the same dispatcher pass.
			Assert.True(await WaitForOutputAsync(window, "sum=0"), $"Missing 'sum=0' in debugger output:{Environment.NewLine}{window.ViewModel.OutputText}");
			Assert.True(await WaitForOutputAsync(window, "total=6"), $"Missing 'total=6' in debugger output:{Environment.NewLine}{window.ViewModel.OutputText}");
			Assert.Equal("Exited (code 0)", window.ViewModel.StateText);
		}
		finally
		{
			try { window?.CloseWindow(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try
			{
				if (Directory.Exists(profile))
					Directory.Delete(profile, recursive: true);
			}
			catch
			{
				// best effort
			}
		}
	}

	[AvaloniaFact]
	public async Task DebuggerWindow_SetNextStatement_MovesStoppedLineLive()
	{
		string profile = Path.Combine(Path.GetTempPath(), "dnspy-next-ext-goto-" + Guid.NewGuid().ToString("N"));
		DebuggerWindow? window = null;
		try
		{
			string sample = EnsureSampleConsole(out string source);
			int startLine = FindCodeLine(source, "int sum = a + b;");
			int targetLine = FindCodeLine(source, "return sum;");
			var settings = new SettingsService(profile);
			var dialogs = new HeadlessDialogService();
			var main = new MainWindowViewModel(settings, dialogs);
			window = new DebuggerWindow(main);
			window.Show();
			Dispatcher.UIThread.RunJobs();

			Assert.True(await window.SetBreakpointsAsync(source, new[] { startLine }));
			Assert.True(await window.LaunchAsync(sample, null, stopAtEntry: false));
			Assert.True(await window.WaitForStoppedAsync(20_000),
				$"Debugger did not stop. State={window.ViewModel.StateText}, Status={window.ViewModel.CurrentStatus}");
			Assert.Equal(startLine, window.ViewModel.SelectedFrame?.Line);

			var result = await window.ViewModel.SetNextStatementAsync(source, targetLine);
			Assert.True(result.Success, result.Error ?? result.AdapterError);
			Assert.True(result.Moved);
			Assert.Equal(targetLine, window.ViewModel.SelectedFrame?.Line);
			Assert.True(window.ViewModel.SupportsSetNextStatement);
		}
		finally
		{
			try { window?.CloseWindow(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try
			{
				if (Directory.Exists(profile))
					Directory.Delete(profile, recursive: true);
			}
			catch
			{
				// best effort
			}
		}
	}

	[AvaloniaFact]
	public async Task DebuggerWindow_MemoryAndDisassemblyPanes_OpenFocusAndReportHonestErrors()
	{
		string profile = Path.Combine(Path.GetTempPath(), "dnspy-next-ext-pane-" + Guid.NewGuid().ToString("N"));
		try
		{
			var settings = new SettingsService(profile);
			var dialogs = new HeadlessDialogService();
			var main = new MainWindowViewModel(settings, dialogs);
			var window = new DebuggerWindow(main);
			window.Show();
			Dispatcher.UIThread.RunJobs();

			Assert.False(window.ViewModel.ShowMemoryPane);
			Assert.False(window.ViewModel.ShowDisassemblyPane);
			Assert.True(window.OpenDebuggerToolWindow("Memory"));
			Assert.True(window.ViewModel.ShowMemoryPane);
			Assert.NotNull(window.FindControl<Control>("MemoryHexView"));
			Assert.True(window.OpenDebuggerToolWindow("Disassembly"));
			Assert.True(window.ViewModel.ShowDisassemblyPane);
			Assert.NotNull(window.FindControl<Control>("DisassemblyList"));
			Assert.True(window.FocusDebuggerPane("Memory"));
			Assert.True(window.FocusDebuggerPane("Disassembly"));
			Assert.True(window.FocusDebuggerPane("call stack"));
			Assert.False(window.OpenDebuggerToolWindow("DoesNotExist"));
			Assert.False(window.FocusDebuggerPane("DoesNotExist"));
			Dispatcher.UIThread.RunJobs();

			Assert.False(await window.ViewModel.ReadMemoryAsync(0x1000, 8));
			Assert.False(string.IsNullOrWhiteSpace(window.ViewModel.MemoryErrorText));
			Assert.True(window.ViewModel.HasMemoryError);
			Assert.False(await window.ViewModel.DisassembleAtAsync(0x1000));
			Assert.False(string.IsNullOrWhiteSpace(window.ViewModel.DisassemblyStatusText));
			if (!window.ViewModel.CanUseMemoryPanes)
			{
				Assert.Contains("IDapExtendedDebuggerService", window.ViewModel.MemoryErrorText);
				Assert.Contains("IDapExtendedDebuggerService", window.ViewModel.DisassemblyStatusText);
			}

			var withAddress = new VariableNodeViewModel(
				new DebugVariableInfo("ptr", "0x1000", "void*", 0, false, "0x1000"), null);
			var withoutAddress = new VariableNodeViewModel(
				new DebugVariableInfo("x", "1", "int", 0, false, null), null);
			Assert.True(window.ViewModel.CanShowInMemory(withAddress));
			Assert.True(withAddress.HasMemoryAddress);
			Assert.False(window.ViewModel.CanShowInMemory(withoutAddress));
			Assert.False(withoutAddress.HasMemoryAddress);
			Assert.False(await window.ViewModel.ShowInMemoryAsync(withoutAddress));
			Assert.Contains("no memory address", window.ViewModel.MemoryErrorText);

			window.CloseWindow();
		}
		finally
		{
			try
			{
				if (Directory.Exists(profile))
					Directory.Delete(profile, recursive: true);
			}
			catch
			{
				// best effort
			}
		}
	}
}
