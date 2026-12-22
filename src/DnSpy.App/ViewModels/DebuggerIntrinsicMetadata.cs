using dnlib.DotNet;

namespace DnSpy.App.ViewModels;

/// <summary>
/// Resolves intrinsic keywords for a call-stack frame from MethodDef metadata:
/// custom attributes named <c>*IntrinsicAttribute</c> (including
/// <c>System.Runtime.CompilerServices.IntrinsicAttribute</c>) and MethodImpl intrinsic flags
/// (<c>InternalCall</c>, <c>Runtime</c> code type). Used by the Call Stack window display option
/// "Intrinsic keywords".
/// </summary>
public static class DebuggerIntrinsicMetadata
{
	public static string GetIntrinsicKeywords(MethodDef? method)
	{
		if (method is null)
			return "";
		var keywords = new List<string>();
		void Add(string value)
		{
			if (string.IsNullOrWhiteSpace(value))
				return;
			if (!keywords.Any(k => string.Equals(k, value, StringComparison.OrdinalIgnoreCase)))
				keywords.Add(value);
		}

		foreach (var attribute in method.CustomAttributes)
		{
			string fullName = attribute.TypeFullName ?? "";
			if (fullName.Contains("Intrinsic", StringComparison.OrdinalIgnoreCase))
			{
				string shortName = GetShortAttributeName(fullName);
				// Prefer an explicit constructor string argument when present, otherwise the short attribute name.
				string? value = null;
				try
				{
					foreach (var arg in attribute.ConstructorArguments)
					{
						if (arg.Value is UTF8String utf8 && !string.IsNullOrWhiteSpace(utf8.String))
							value = utf8.String;
						else if (arg.Value is string s && !string.IsNullOrWhiteSpace(s))
							value = s;
					}
				}
				catch
				{
				}
				Add(value ?? shortName);
			}
			else if (string.Equals(fullName, "System.Runtime.CompilerServices.MethodImplAttribute", StringComparison.Ordinal))
			{
				try
				{
					foreach (var arg in attribute.ConstructorArguments)
					{
						if (arg.Value is null)
							continue;
						int options;
						try { options = Convert.ToInt32(arg.Value, System.Globalization.CultureInfo.InvariantCulture); }
						catch { continue; }
						if ((options & 0x1000) != 0) // InternalCall
							Add("InternalCall");
						if ((options & 0x0003) == 0x0003) // Runtime code type
							Add("Runtime");
					}
				}
				catch
				{
				}
			}
		}

		var impl = method.ImplAttributes;
		if ((impl & MethodImplAttributes.InternalCall) != 0)
			Add("InternalCall");
		if ((impl & MethodImplAttributes.CodeTypeMask) == MethodImplAttributes.Runtime)
			Add("Runtime");
		return string.Join(" ", keywords);
	}

	private static string GetShortAttributeName(string fullName)
	{
		int dot = fullName.LastIndexOf('.');
		string name = dot >= 0 ? fullName[(dot + 1)..] : fullName;
		if (name.EndsWith("Attribute", StringComparison.Ordinal) && name.Length > "Attribute".Length)
			name = name[..^"Attribute".Length];
		return string.IsNullOrWhiteSpace(name) ? "Intrinsic" : name;
	}
}
