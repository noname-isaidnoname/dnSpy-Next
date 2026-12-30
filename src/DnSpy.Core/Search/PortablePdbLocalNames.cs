// Reads local variable names from portable PDBs (embedded or external) for the Search Locals/Parameter-or-local kinds.
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DnSpy.Core;

internal static class PortablePdbLocalNames
{
	/// <summary>Returns a map of method metadata token -> (local slot index -> name), or null when no PDB exists.</summary>
	public static Dictionary<int, Dictionary<int, string>>? TryRead(LoadedAssembly assembly)
	{
		try
		{
			var assemblyPath = assembly.Path;
			if (string.IsNullOrWhiteSpace(assemblyPath))
				return null;
			using var pdb = PortablePdbFile.TryOpen(assemblyPath);
			if (pdb is null)
				return null;
			var reader = pdb.Reader;
			var result = new Dictionary<int, Dictionary<int, string>>();
			foreach (var methodHandle in reader.MethodDebugInformation)
			{
				Dictionary<int, string>? slots = null;
				foreach (var scopeHandle in reader.GetLocalScopes(methodHandle))
				{
					var scope = reader.GetLocalScope(scopeHandle);
					foreach (var variableHandle in scope.GetLocalVariables())
					{
						var variable = reader.GetLocalVariable(variableHandle);
						if (variable.Name.IsNil)
							continue;
						var name = reader.GetString(variable.Name);
						if (string.IsNullOrEmpty(name))
							continue;
						slots ??= new Dictionary<int, string>();
						// Inner scopes override outer scopes with the same slot.
						slots[variable.Index] = name;
					}
				}
				if (slots is null)
					continue;
				var rid = MetadataTokens.GetRowNumber(methodHandle);
				// dnlib MethodDef tokens use the 0x06 table; build the same raw token key.
				result[unchecked((int)(0x06000000u | (uint)rid))] = slots;
			}
			return result;
		}
		catch
		{
			return null;
		}
	}
}
