using DnSpy.Core;
using DnSpy.Extensions;
using dnlib.DotNet;

namespace DnSpy.Extension.StringSearcher;

/// <summary>
/// Native replacement for dnSpy.StringSearcher. The legacy <see cref="SearchStrings"/> method
/// finds IL ldstr literals; <see cref="SearchReferences"/> also covers constants and custom
/// attribute string arguments using the rich <see cref="StringReferenceInfo"/> model.
/// </summary>
public sealed class StringSearcherExtension : IStringSearcherExtension
{
	private readonly AssemblySearchService _search = new();

	public string Id => "DnSpy.StringSearcher";
	public string Name => "String Searcher";
	public string Version => ProductInfo.Version;
	public string Category => "Search";
	public string Description => "Find string literals in IL method bodies, constants and custom attributes and jump directly to the containing member.";

	public void Initialize(IExtensionHost host)
	{
		host.RegisterFeature(new ExtensionFeature(
			"strings-il",
			"IL string literal search",
			"Find ldstr operands, constants and custom attribute values by substring, case-sensitive text, whole word or regular expression.",
			"Search"));
		host.RegisterFeature(new ExtensionFeature(
			"strings-jump",
			"Open hitting member",
			"Search hits carry the containing method token, IL offset and #US token so the editor can open the method in IL.",
			"Search"));
		host.Log("String Searcher extension ready.", ExtensionLogLevel.Info);
	}

	/// <summary>
	/// Rich string-reference search (IL, constant and attribute literals) with display formatting,
	/// metadata context and match highlight spans.
	/// </summary>
	public StringReferenceSearchResponse SearchReferences(
		AssemblyWorkspace workspace,
		StringReferenceSearchOptions options,
		CancellationToken cancellationToken = default) =>
		_search.SearchStringReferences(workspace, options, cancellationToken);

	/// <summary>Convenience overload for the rich string-reference search.</summary>
	public IReadOnlyList<StringReferenceInfo> SearchReferences(
		AssemblyWorkspace workspace,
		string query,
		bool matchCase = false,
		bool useRegex = false,
		bool wholeWord = false,
		bool matchFormattedString = false,
		StringReferenceKinds kinds = StringReferenceKinds.All,
		LoadedAssembly? assembly = null,
		int maxResults = int.MaxValue,
		CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrEmpty(query) && !matchFormattedString && !useRegex && !wholeWord)
			query ??= "";
		var options = new StringReferenceSearchOptions {
			Query = query,
			MatchCase = matchCase,
			UseRegex = useRegex,
			WholeWord = wholeWord,
			MatchFormattedString = matchFormattedString,
			Kinds = kinds,
			Assembly = assembly,
			MaxResults = maxResults,
		};
		var response = SearchReferences(workspace, options, cancellationToken);
		return response.Error is null ? response.References : Array.Empty<StringReferenceInfo>();
	}

	public IReadOnlyList<StringSearchHit> SearchStrings(
		AssemblyWorkspace workspace,
		string query,
		bool matchCase = false,
		bool useRegex = false,
		bool wholeWord = false,
		LoadedAssembly? assembly = null,
		int maxResults = 2000,
		CancellationToken cancellationToken = default)
	{
		if (string.IsNullOrEmpty(query))
			return Array.Empty<StringSearchHit>();

		var options = new StringReferenceSearchOptions {
			Query = query,
			MatchCase = matchCase,
			UseRegex = useRegex,
			WholeWord = wholeWord,
			Kinds = StringReferenceKinds.IL,
			Assembly = assembly,
			MaxResults = Math.Max(1, maxResults),
		};

		StringReferenceSearchResponse response;
		try {
			response = _search.SearchStringReferences(workspace, options, cancellationToken);
		}
		catch (OperationCanceledException) {
			throw;
		}
		catch {
			return Array.Empty<StringSearchHit>();
		}
		if (response.Error is not null)
			return Array.Empty<StringSearchHit>();

		var hits = new List<StringSearchHit>(response.References.Count);
		foreach (var reference in response.References) {
			cancellationToken.ThrowIfCancellationRequested();
			if (reference.Kind != StringReferenceKind.IL)
				continue;
			hits.Add(new StringSearchHit(
				reference.Assembly,
				reference.ContainerToken,
				reference.Literal,
				reference.UserStringToken,
				reference.ILOffset,
				reference.TypeFullName,
				reference.MemberName));
		}
		return hits;
	}
}
