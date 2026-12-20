using dnlib.DotNet;
using DnSpy.Core;

namespace DnSpy.Cli;

internal static class Formatting
{
	/// <summary>
	/// Formats a method signature without dnlib's hidden-this parameter. Core's
	/// <see cref="DisplayFormatter.FormatMethodSignature"/> emits a leading empty parameter for
	/// instance methods; this helper keeps CLI output and target matching clean.
	/// </summary>
	public static string FormatMethodSignature(MethodDef method)
	{
		var name = DisplayFormatter.FormatMethodName(method);
		var parameters = method.Parameters
			.Where(p => !p.IsHiddenThisParameter)
			.Select(p => DisplayFormatter.FormatType(p.Type, p.IsHiddenThisParameter));
		return $"{name}({string.Join(", ", parameters)})";
	}

	/// <summary>Removes the hidden-this artifact from signature strings produced by Core services.</summary>
	public static string CleanSignature(string text)
	{
		if (string.IsNullOrEmpty(text) || !text.Contains("(, ", StringComparison.Ordinal))
			return text;
		return text.Replace("(, ", "(", StringComparison.Ordinal);
	}
}
