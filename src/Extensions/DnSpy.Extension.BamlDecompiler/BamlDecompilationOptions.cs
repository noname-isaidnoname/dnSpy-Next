namespace DnSpy.Extension.BamlDecompiler;

/// <summary>
/// Options mirroring baseline dnSpy.BamlDecompiler's BamlSettings. The settings dialog UI is
/// wired separately; callers can set these on the extension or pass them to the option overloads.
/// </summary>
public sealed class BamlDecompilationOptions
{
	/// <summary>When true, emit a readable BAML record listing instead of XAML.</summary>
	public bool DisassembleBaml { get; set; }

	/// <summary>Use tabs for XAML indentation (baseline default true).</summary>
	public bool UseTabs { get; set; } = true;

	/// <summary>Put each XAML attribute on its own line (baseline default true).</summary>
	public bool NewLineOnAttributes { get; set; } = true;

	/// <summary>When false, diagnostics are reported in Warnings only and no BAML error comments are added to XAML.</summary>
	public bool EmitErrorComments { get; set; } = true;

	public BamlDecompilationOptions Clone() => CopyTo(new BamlDecompilationOptions());

	public BamlDecompilationOptions CopyTo(BamlDecompilationOptions other)
	{
		other.DisassembleBaml = DisassembleBaml;
		other.UseTabs = UseTabs;
		other.NewLineOnAttributes = NewLineOnAttributes;
		other.EmitErrorComments = EmitErrorComments;
		return other;
	}
}
