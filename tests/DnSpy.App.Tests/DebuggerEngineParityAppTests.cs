using Avalonia.Headless.XUnit;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class DebuggerEngineParityAppTests
{
	[AvaloniaFact]
	public void AttachToProcessDialog_PreservesEngineAgentMetadataForSelectedRows()
	{
		var details = new[]
		{
			new DebuggerProcessDetails(new ProcessSummary(101, "UnityPlayer", "--debugger-agent=transport=dt_socket,server=y,address=127.0.0.1:56234", true), "Unity", "x64", "/opt/Unity/UnityPlayer")
			{
				IsUnity = true,
				DetectedEngineId = DebugProgramEngines.UnityConnect,
				DebuggerAgentAddress = "127.0.0.1",
				DebuggerAgentPort = 56234,
			},
			new DebuggerProcessDetails(new ProcessSummary(202, "MyFrameworkApp", "MyFrameworkApp.exe", true), "MyFrameworkApp", "x64", "C:\\App\\MyFrameworkApp.exe")
			{
				DetectedEngineId = DebugProgramEngines.DotNetFramework,
			},
		};
		var vm = new AttachToProcessDialogViewModel(() => details);
		var unity = vm.Items.Single(i => i.Id == 101);
		var framework = vm.Items.Single(i => i.Id == 202);
		Assert.Equal(DebugProgramEngines.UnityConnect, unity.DetectedEngineId);
		Assert.Equal("127.0.0.1:56234", unity.RuntimeText.Split("@ ").Last());
		vm.SetSelectedItems(new[] { unity, framework });
		Assert.True(vm.TryAcceptAttachRequests(out var requests));
		Assert.Equal(2, requests.Count);
		var r0 = requests.Single(r => r.ProcessId == 101);
		Assert.Equal(DebugProgramEngines.UnityConnect, r0.EngineId);
		Assert.Equal("127.0.0.1", r0.ConnectionAddress);
		Assert.Equal(56234, r0.ConnectionPort);
		var r1 = requests.Single(r => r.ProcessId == 202);
		Assert.Equal(DebugProgramEngines.DotNetFramework, r1.EngineId);

		var dialog = new AttachToProcessDialog(vm);
		dialog.ViewModel.SetSelectedItems(new[] { unity });
		Assert.True(dialog.TryAccept());
		var accepted = Assert.Single(dialog.ResultAttachRequests);
		Assert.Equal(101, accepted.ProcessId);
		Assert.Equal(DebugProgramEngines.UnityConnect, accepted.EngineId);
		Assert.Equal(56234, accepted.ConnectionPort);
		Assert.Equal(101, dialog.ResultProcessId);
		Assert.Equal(101, Assert.Single(dialog.ResultProcessDetails).Id);
	}

	[Fact]
	public void DebugProgramDialog_UnityConnect_AllowsNoProgramPath_AndRoundTripsAgentOptions()
	{
		var cache = new DebugProgramOptionsCache();
		var vm = new DebugProgramDialogViewModel(optionsCache: cache, engineId: DebugProgramEngines.UnityConnect);
		vm.ConnectionAddress = "127.0.0.1";
		vm.ConnectionPortText = "55555";
		vm.ProcessIsSuspended = true;
		Assert.False(vm.RequiresProgramPath);
		Assert.True(vm.Validate(), vm.ErrorText);
		Assert.True(vm.TryBuildRequest(out var request, out string? error), error);
		Assert.Equal(DebugProgramEngines.UnityConnect, request.DebugEngine);
		Assert.Equal("127.0.0.1", request.ConnectionAddress);
		Assert.Equal(55555, request.ConnectionPort);
		Assert.True(request.ProcessIsSuspended);
		Assert.DoesNotContain("netcoredbg", vm.EngineNote, StringComparison.OrdinalIgnoreCase);

		// Cache retains the engine connection options for reconnect.
		Assert.True(cache.TryGet("process:" + DebugProgramEngines.UnityConnect, out var cached));
		Assert.Equal(DebugProgramEngines.UnityConnect, cached.EngineId);
		Assert.Equal("127.0.0.1", cached.ConnectionAddress);
		Assert.Equal(55555, cached.ConnectionPort);
		Assert.True(cached.ProcessIsSuspended);

		var reopened = new DebugProgramDialogViewModel(programPath: vm.ProgramPath, optionsCache: cache, engineId: DebugProgramEngines.UnityConnect);
		Assert.Equal("127.0.0.1", reopened.ConnectionAddress);
		Assert.Equal("55555", reopened.ConnectionPortText);
		Assert.True(reopened.ProcessIsSuspended);
		Assert.Equal(DebugProgramEngines.UnityConnect, reopened.SelectedEngine.Id);
	}

	[Fact]
	public void DebugProgramDialog_NetEngine_RequiresProgramPath_AndDoesNotHardcodeNetcoredbgInBreakCopy()
	{
		var vm = new DebugProgramDialogViewModel(engineId: DebugProgramEngines.DotNet);
		Assert.True(vm.RequiresProgramPath);
		Assert.False(vm.Validate());
		vm.ProgramPath = "/tmp/does-not-exist.dll";
		Assert.False(vm.Validate());
		Assert.NotNull(vm.ErrorText);
		Assert.DoesNotContain("netcoredbg", vm.BreakAtNote, StringComparison.OrdinalIgnoreCase);
	}
}
