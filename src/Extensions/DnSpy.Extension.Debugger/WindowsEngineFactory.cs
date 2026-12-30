using DnSpy.Extensions;

namespace DnSpy.Extension.Debugger;

/// <summary>Creates the platform-appropriate .NET Framework debugger engine.</summary>
internal static class WindowsEngineFactory
{
	public static IDapDebuggerService CreateFrameworkService()
	{
#if WINDOWS
		return new CorDebugDebuggerService();
#else
		// On Unix, .NET Framework assemblies run on Mono; the Mono soft debugger is the real engine.
		return new MonoDebuggerService();
#endif
	}
}
