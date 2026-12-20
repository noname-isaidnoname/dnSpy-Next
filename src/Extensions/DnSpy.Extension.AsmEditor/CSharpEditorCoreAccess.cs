using System.Reflection;
using DnSpy.Core;

namespace DnSpy.Extension.AsmEditor;

/// <summary>
/// Bridges to the internal edit-state mutation helpers on <see cref="LoadedAssembly"/>.
/// The AsmEditor extension owns only its own files, so rather than editing Core we invoke the
/// existing internal <c>MarkInMemoryEdits</c> method and <c>IsDirty</c> setter reflectively.
/// </summary>
internal static class CSharpEditorCoreAccess
{
	private static readonly MethodInfo MarkInMemoryEditsMethod =
		typeof(LoadedAssembly).GetMethod("MarkInMemoryEdits", BindingFlags.Instance | BindingFlags.NonPublic)
		?? throw new InvalidOperationException("LoadedAssembly.MarkInMemoryEdits could not be located.");

	private static readonly MethodInfo IsDirtySetter =
		typeof(LoadedAssembly).GetProperty("IsDirty", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetSetMethod(nonPublic: true)
		?? throw new InvalidOperationException("LoadedAssembly.IsDirty setter could not be located.");

	internal static void MarkEdited(LoadedAssembly assembly)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		MarkInMemoryEditsMethod.Invoke(assembly, null);
		IsDirtySetter.Invoke(assembly, [true]);
		assembly.RefreshTree();
	}
}
