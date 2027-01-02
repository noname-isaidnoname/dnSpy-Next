using System.Collections.Immutable;
using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.App.Services;

/// <summary>
/// Adapts <see cref="IVisualBasicEditorService"/> to the editor service contract used by
/// <see cref="ViewModels.EditCodeWindowViewModel"/> so the Edit Code window shares its
/// diagnostics, completion, compile and merge flow for both C# and Visual Basic.
/// </summary>
public sealed class VisualBasicEditorAdapter : ICSharpEditorService
{
	private readonly IVisualBasicEditorService _vb;
	private readonly VisualBasicCompileOptions _options;

	public VisualBasicEditorAdapter(IVisualBasicEditorService vb, VisualBasicCompileOptions? options = null)
	{
		_vb = vb ?? throw new ArgumentNullException(nameof(vb));
		_options = options ?? vb.DefaultCompileOptions ?? VisualBasicCompileOptions.Default;
	}

	/// <summary>Returns an adapter for the same service carrying a new immutable VB options snapshot.</summary>
	public VisualBasicEditorAdapter WithOptions(VisualBasicCompileOptions options)
	{
		ArgumentNullException.ThrowIfNull(options);
		return new VisualBasicEditorAdapter(_vb, options);
	}

	public VisualBasicCompileOptions VisualBasicOptions => _options;

	public CSharpCompileOptions DefaultCompileOptions { get; set; } = CSharpCompileOptions.Default;
	public DecompilerPreferences DecompilerPreferences
	{
		get => _vb.DecompilerPreferences;
		set => _vb.DecompilerPreferences = value;
	}

	private VisualBasicCompileOptions MapOptions(CSharpCompileOptions? options)
	{
		if (options?.AdditionalReferencePaths is null)
			return _options;
		return _options with
		{
			AdditionalReferencePaths = options.AdditionalReferencePaths,
		};
	}

	public CSharpSourceDocument CreateTypeSource(LoadedAssembly assembly, int typeToken, int? focusMemberToken = null, int memberLineOffset = 0) =>
		_vb.CreateTypeSource(assembly, typeToken, focusMemberToken, memberLineOffset);

	public CSharpSourceDocument CreateNewTypeSource(string @namespace, string? suggestedName = null) =>
		_vb.CreateNewTypeSource(@namespace, suggestedName);

	public CSharpSourceDocument CreateNewTypeSource(NewTypeOptions options) => _vb.CreateNewTypeSource(options);
	public CSharpSourceDocument CreateAddMembersSource(LoadedAssembly assembly, int typeToken) => _vb.CreateAddMembersSource(assembly, typeToken);
	public CSharpSourceDocument CreateAssemblySource(LoadedAssembly assembly) => _vb.CreateAssemblySource(assembly);

	public Task<CSharpCompileResult> CompileAsync(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, CSharpCompileOptions? options = null) =>
		_vb.CompileAsync(assembly, typeToken, documents, cancellationToken, MapOptions(options));

	public Task<CSharpCompileResult> CompileAndApplyAsync(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, CSharpCompileOptions? options = null) =>
		_vb.CompileAndApplyAsync(assembly, typeToken, documents, cancellationToken, MapOptions(options));

	public Task<CSharpCompileResult> CompileAndAddTypesAsync(LoadedAssembly assembly, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, CSharpCompileOptions? options = null) =>
		_vb.CompileAndAddTypesAsync(assembly, documents, cancellationToken, MapOptions(options));

	public Task<CSharpCompileResult> CompileAndApplyAssemblyAsync(LoadedAssembly assembly, IReadOnlyList<CSharpSourceDocument> documents, CancellationToken cancellationToken = default, CSharpCompileOptions? options = null) =>
		_vb.CompileAndApplyAssemblyAsync(assembly, documents, cancellationToken, MapOptions(options));

	public Task<IReadOnlyList<CSharpCompletionItem>> GetCompletionsAsync(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, int line, int column, CancellationToken cancellationToken = default, CSharpCompileOptions? options = null) =>
		_vb.GetCompletionsAsync(assembly, typeToken, documents, line, column, cancellationToken, MapOptions(options));

	public Task<CSharpSignatureHelp?> GetSignatureHelpAsync(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, int line, int column, CancellationToken cancellationToken = default, CSharpCompileOptions? options = null) =>
		_vb.GetSignatureHelpAsync(assembly, typeToken, documents, line, column, cancellationToken, MapOptions(options));

	public Task<CSharpQuickInfo?> GetQuickInfoAsync(LoadedAssembly assembly, int typeToken, IReadOnlyList<CSharpSourceDocument> documents, int line, int column, CancellationToken cancellationToken = default, CSharpCompileOptions? options = null) =>
		_vb.GetQuickInfoAsync(assembly, typeToken, documents, line, column, cancellationToken, MapOptions(options));
}
