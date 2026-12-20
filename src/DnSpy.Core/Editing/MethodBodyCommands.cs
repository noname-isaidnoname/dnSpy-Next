namespace DnSpy.Core;

/// <summary>A menu/command descriptor for "Replace Method Body with Stub" variants.</summary>
public sealed record IlStubCommand(IlStubKind Kind, string Header, string Description);

/// <summary>
/// Convenience command helpers for the lead UI wiring: method body stub replacement, copying
/// IL bytes and listing the baseline stub menu entries. All operations return results and leave
/// the live assembly untouched on failure.
/// </summary>
public static class MethodBodyCommands
{
	/// <summary>
	/// Baseline dnSpy's "Replace Method Body with stub..." command builds a default CIL body
	/// (base constructor call / value-type field init / out parameter defaults / default return).
	/// The other entries are additive convenience variants.
	/// </summary>
	public static IReadOnlyList<IlStubCommand> StubCommands { get; } = new[]
	{
		new IlStubCommand(IlStubKind.Default, "Replace Method Body with Stub", "Default CIL stub (base constructor / out params / default return)"),
		new IlStubCommand(IlStubKind.ReturnDefault, "Return Default Value", "Return the default value for the method's return type"),
		new IlStubCommand(IlStubKind.ReturnTrue, "Return True", "Push 1 / true and return"),
		new IlStubCommand(IlStubKind.ReturnFalse, "Return False", "Push 0 / false and return"),
		new IlStubCommand(IlStubKind.ReturnNull, "Return Null", "Push null and return"),
		new IlStubCommand(IlStubKind.ThrowNull, "Throw Null", "Push null and throw"),
	};

	public static IlEditResult ReplaceMethodBodyWithStub(LoadedAssembly assembly, int methodToken, IlStubKind kind = IlStubKind.Default) =>
		new IlMethodEditor().ApplyStub(assembly, methodToken, kind);

	public static IlBytesResult CopyILBytes(LoadedAssembly assembly, int methodToken, IReadOnlyList<int>? instructionIndices = null) =>
		IlMethodEditor.GetILBytes(assembly, methodToken, instructionIndices);

	public static string CopyILBytesHex(LoadedAssembly assembly, int methodToken, IReadOnlyList<int>? instructionIndices = null) =>
		IlMethodEditor.GetILBytesHex(assembly, methodToken, instructionIndices);

	public static bool CanEditMethodBody(LoadedAssembly? assembly, int methodToken)
	{
		if (assembly is null)
			return false;
		var method = IlMethodEditor.FindMethodByToken(assembly.Module, methodToken);
		return method?.Body is dnlib.DotNet.Emit.CilBody;
	}
}
