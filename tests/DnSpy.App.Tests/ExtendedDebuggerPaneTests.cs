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
