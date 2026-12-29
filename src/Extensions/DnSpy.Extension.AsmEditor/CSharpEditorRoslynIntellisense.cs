using System.Collections.Immutable;
using System.Text;
using DnSpy.Extensions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Completion;
using Microsoft.CodeAnalysis.QuickInfo;
using Microsoft.CodeAnalysis.Text;

namespace DnSpy.Extension.AsmEditor;

public sealed partial class CSharpEditorService
{
	/// <summary>
	/// Builds a Roslyn AdhocWorkspace document mirroring the IntelliSense compilation (same
	/// references, parse/compilation options and syntax trees). Used to host the Roslyn
	/// CompletionService and QuickInfoService on top of the same reference snapshot as the
	/// manual symbol provider.
	/// </summary>
	private static async Task<(AdhocWorkspace Workspace, Document Document)?> TryCreateRoslynDocumentAsync(
		IntellisenseCompilation context,
		CancellationToken cancellationToken)
	{
		if (context is null || context.Compilation is null)
			return null;
		try
		{
			var workspace = new AdhocWorkspace();
			var projectId = ProjectId.CreateNewId();
			var assemblyName = string.IsNullOrWhiteSpace(context.Compilation.AssemblyName)
				? "DnSpyEdit"
				: context.Compilation.AssemblyName!;
			var projectInfo = ProjectInfo.Create(
				projectId,
				VersionStamp.Create(),
				"DnSpyIntellisense",
				assemblyName,
				LanguageNames.CSharp,
				compilationOptions: context.Compilation.Options,
				parseOptions: context.MainTree.Options,
				metadataReferences: context.Compilation.References);
			var project = workspace.AddProject(projectInfo);
			DocumentId? mainDocumentId = null;
			var index = 0;
			foreach (var tree in context.Compilation.SyntaxTrees)
			{
				cancellationToken.ThrowIfCancellationRequested();
				var text = await tree.GetTextAsync(cancellationToken).ConfigureAwait(false);
				var fileName = string.IsNullOrWhiteSpace(tree.FilePath)
					? (tree == context.MainTree ? "main.cs" : $"extra{index}.cs")
					: tree.FilePath;
				var name = $"{Path.GetFileName(fileName)}";
				if (project.Documents.Any(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)))
					name = $"{name}@{index}";
				var document = project.AddDocument(name, text, filePath: fileName);
				project = document.Project;
				if (tree == context.MainTree)
					mainDocumentId = document.Id;
				index++;
			}
			if (mainDocumentId is null)
			{
				workspace.Dispose();
				return null;
			}
			var mainDocument = project.Solution.GetDocument(mainDocumentId);
			if (mainDocument is null)
			{
				workspace.Dispose();
				return null;
			}
			return (workspace, mainDocument);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch
		{
			return null;
		}
	}

	private async Task<IReadOnlyList<CSharpCompletionItem>?> TryGetRoslynCompletionItemsAsync(
		IntellisenseCompilation context,
		CompletionPrefix prefix,
		CancellationToken cancellationToken)
	{
		if (context is null || !RoslynCompletionHostAvailable)
			return null;
		AdhocWorkspace? workspace = null;
		try
		{
			var built = await TryCreateRoslynDocumentAsync(context, cancellationToken).ConfigureAwait(false);
			if (built is null)
				return null;
			workspace = built.Value.Workspace;
			var document = built.Value.Document;
			var service = CompletionService.GetService(document);
			if (service is null)
				return null;
			var completionList = await service.GetCompletionsAsync(
				document,
				Math.Clamp(context.CaretOffset, 0, context.Text.Length),
				CompletionTrigger.Invoke,
				cancellationToken: cancellationToken).ConfigureAwait(false);
			if (completionList is null || completionList.ItemsList.Count == 0)
				return null;

			IReadOnlyList<CompletionItem> sourceItems = completionList.ItemsList;
			if (!string.IsNullOrEmpty(prefix.Name))
			{
				var filtered = service.FilterItems(document, completionList.ItemsList.ToImmutableArray(), prefix.Name);
				var combined = filtered.Where(item =>
				{
					var filter = string.IsNullOrEmpty(item.FilterText) ? item.DisplayText : item.FilterText;
					return filter.StartsWith(prefix.Name, StringComparison.OrdinalIgnoreCase) ||
						item.DisplayText.StartsWith(prefix.Name, StringComparison.OrdinalIgnoreCase);
				}).ToList();
				// FilterItems intentionally drops snippet items; keep matching snippets from the
				// unfiltered list so snippet completion works for typed shortcuts (for/cw/prop/...).
				foreach (var item in completionList.ItemsList)
				{
					if (!item.Tags.Contains("Snippet"))
						continue;
					var filter = string.IsNullOrEmpty(item.FilterText) ? item.DisplayText : item.FilterText;
					if (filter.StartsWith(prefix.Name, StringComparison.OrdinalIgnoreCase) && !combined.Contains(item))
						combined.Add(item);
				}
				sourceItems = combined;
			}

			// Roslyn returns insertion snippets for CompletionTrigger.Invoke even at empty
			// prefixes. Keep them only when the user has typed a prefix (or a snippet trigger);
			// the regular keyword/symbol item stays available in the general scope.
			sourceItems = sourceItems.Where(item =>
			{
				if (!item.Tags.Contains("Snippet"))
					return true;
				if (prefix.Name.Length == 0)
					return false;
				var filter = string.IsNullOrEmpty(item.FilterText) ? item.DisplayText : item.FilterText;
				return filter.StartsWith(prefix.Name, StringComparison.OrdinalIgnoreCase) ||
					prefix.Name.StartsWith("?", StringComparison.Ordinal);
			}).ToList();

			if (sourceItems.Count == 0)
			{
				// A completion list that only contains a suggestion-mode item still signals
				// suggestion mode to the UI, but there is nothing to display.
				return null;
			}

			var suggestionMode = completionList.SuggestionModeItem is not null;
			var listRules = completionList.Rules;
			var mapped = new List<CSharpCompletionItem>(sourceItems.Count);
			foreach (var item in sourceItems)
			{
				cancellationToken.ThrowIfCancellationRequested();
				var mappedItem = await MapRoslynCompletionItemAsync(
					document,
					service,
					item,
					completionList,
					prefix,
					suggestionMode,
					context.Text.Length,
					cancellationToken).ConfigureAwait(false);
				if (mappedItem is not null)
					mapped.Add(mappedItem);
			}
			return mapped.Count > 0 ? mapped : null;
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch
		{
			return null;
		}
		finally
		{
			workspace?.Dispose();
		}
	}

	private static readonly bool RoslynCompletionHostAvailable = ProbeRoslynCompletionHost();

	private static bool ProbeRoslynCompletionHost()
	{
		try
		{
			var _ = typeof(CompletionService).Assembly;
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static async Task<CSharpCompletionItem?> MapRoslynCompletionItemAsync(
		Document document,
		CompletionService service,
		CompletionItem item,
		CompletionList completionList,
		CompletionPrefix prefix,
		bool suggestionMode,
		int documentLength,
		CancellationToken cancellationToken)
	{
		if (string.IsNullOrWhiteSpace(item.DisplayText))
			return null;
		var tags = item.Tags;
		var kind = MapRoslynKind(tags);
		var displayText = BuildRoslynDisplayText(item, kind);
		var filterText = string.IsNullOrWhiteSpace(item.FilterText) ? item.DisplayText : item.FilterText;

		int replaceStart = prefix.Start;
		int replaceLength = prefix.Length;
		string insertion = item.DisplayText;
		int caretOffset = 0;
		bool complex = item.IsComplexTextEdit || TagsNeedChange(item);
		if (complex)
		{
			try
			{
				var change = await service.GetChangeAsync(document, item, cancellationToken: cancellationToken).ConfigureAwait(false);
				var textChange = change.TextChange;
				if (textChange is { } tc && (tc.NewText is not null || tc.Span.Length > 0))
				{
					replaceStart = Math.Max(0, tc.Span.Start);
					replaceLength = Math.Max(0, tc.Span.Length);
					insertion = tc.NewText ?? string.Empty;
					if (change.NewPosition is { } newPosition)
						caretOffset = newPosition - (replaceStart + insertion.Length);
				}
				else if (change.TextChanges.Length > 0)
				{
					var first = change.TextChanges[0];
					replaceStart = Math.Max(0, first.Span.Start);
					replaceLength = Math.Max(0, first.Span.Length);
					insertion = first.NewText ?? string.Empty;
				}
			}
			catch
			{
				// Fall back to the simple item replacement when the change cannot be computed.
			}
			if (string.IsNullOrEmpty(insertion))
			{
				replaceStart = prefix.Start;
				replaceLength = prefix.Length;
				insertion = item.DisplayText;
				caretOffset = 0;
			}
			// Skip Roslyn's "add using + insert unimported type" complex edits; the manual
			// provider and import-free completion stay authoritative for general scope.
			if (insertion.Contains("using ", StringComparison.Ordinal) &&
				insertion.Contains('\n') &&
				replaceStart < prefix.Start)
				return null;
			if (replaceStart != prefix.Start || replaceLength != prefix.Length)
			{
				// Roslyn can report a stale mid-file span for complex unimported-type edits; keep
				// Roslyn's replacement text but map the span back to the typed prefix.
				replaceStart = prefix.Start;
				replaceLength = prefix.Length;
				caretOffset = 0;
			}
		}
		else
		{
			// The typed prefix is authoritative for simple insertions. Roslyn's CompletionItem.Span
			// can point elsewhere in the document (for example a stale span with an empty prefix).
			replaceStart = prefix.Start;
			replaceLength = prefix.Length;
			insertion = item.DisplayText;
		}

		string? descriptionText = null;
		IReadOnlyList<CSharpTaggedText>? descriptionParts = null;
		try
		{
			var description = await service.GetDescriptionAsync(document, item, cancellationToken).ConfigureAwait(false);
			if (description is not null && !string.IsNullOrWhiteSpace(description.Text))
			{
				descriptionText = description.Text;
				if (description.TaggedParts.Length > 0)
				{
					var parts = new List<CSharpTaggedText>(description.TaggedParts.Length);
					foreach (var part in description.TaggedParts)
					{
						if (!string.IsNullOrEmpty(part.Text))
							parts.Add(new CSharpTaggedText(part.Text, part.Tag));
					}
					if (parts.Count > 0)
						descriptionParts = parts;
				}
			}
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch
		{
			// Descriptions are best-effort.
		}

		string? signature = null;
		string? documentation = null;
		if (!string.IsNullOrWhiteSpace(descriptionText))
		{
			var split = descriptionText!.Replace("\r\n", "\n").Split("\n\n", 2, StringSplitOptions.None);
			signature = split[0].Trim();
			if (split.Length > 1 && !string.IsNullOrWhiteSpace(split[1]))
				documentation = split[1].Trim();
		}
		if (string.IsNullOrWhiteSpace(signature))
			signature = displayText;
		if (string.IsNullOrWhiteSpace(documentation))
		{
			var firstLineEnd = descriptionText?.IndexOfAny(new[] { '\r', '\n' }) ?? -1;
			if (firstLineEnd > 0 && firstLineEnd + 1 < descriptionText!.Length)
			{
				var rest = descriptionText[(firstLineEnd + 1)..].Trim();
				if (rest.Length > 0)
					documentation = rest;
			}
		}

		var commitRules = BuildRoslynCommitRules(completionList, item);
		var enterRule = MapRoslynEnterRule(item.Rules.EnterKeyRule, completionList.Rules.DefaultEnterKeyRule);
		var itemTags = MapRoslynTags(tags, kind);
		var returnType = item.InlineDescription;
		return new CSharpCompletionItem(
			displayText,
			insertion,
			kind,
			Description: null,
			ReplaceStart: replaceStart,
			ReplaceLength: replaceLength,
			CaretOffset: caretOffset,
			FilterText: filterText,
			Signature: signature,
			ReturnType: string.IsNullOrWhiteSpace(returnType) ? null : returnType,
			XmlDocumentation: documentation,
			IsSuggestionMode: suggestionMode,
			EnterKeyRule: enterRule,
			CommitCharacterRules: commitRules,
			Tags: itemTags,
			DescriptionParts: descriptionParts);
	}

	private static bool TagsNeedChange(CompletionItem item)
	{
		foreach (var tag in item.Tags)
		{
			if (tag is "MethodBody" or "Override" or "Snippet" or "Preprocessor" or "Directive" or "NamedArgument" or "Using" or "Attribute")
				return true;
		}
		if (item.Properties.TryGetValue("IsComplexTextEdit", out var complex) &&
			string.Equals(complex, "True", StringComparison.OrdinalIgnoreCase))
			return true;
		return false;
	}

	private static string BuildRoslynDisplayText(CompletionItem item, string kind)
	{
		var text = item.DisplayText;
		var prefix = item.DisplayTextPrefix ?? string.Empty;
		var suffix = item.DisplayTextSuffix ?? string.Empty;
		var display = prefix + text + suffix;
		if (kind is "Method" or "ExtensionMethod" && !display.Contains('(') && !string.IsNullOrEmpty(suffix) == false)
		{
			// Match the manual provider's display convention (method parameter list is shown in
			// the description, the list row shows the bare name).
			if (!display.EndsWith("()", StringComparison.Ordinal) && !display.Contains(' '))
				display += "()";
		}
		return display;
	}

	private static string MapRoslynKind(ImmutableArray<string> tags)
	{
		bool Has(string tag) => tags.Contains(tag);
		if (Has("Snippet"))
			return "Snippet";
		if (Has("ExtensionMethod"))
			return "ExtensionMethod";
		if (Has("Method"))
			return "Method";
		if (Has("Property"))
			return "Property";
		if (Has("Event"))
			return "Event";
		if (Has("Field") || Has("EnumMember"))
			return "Field";
		if (Has("Constant"))
			return "Constant";
		if (Has("Local"))
			return "Local";
		if (Has("Parameter") || Has("NamedArgument"))
			return "Parameter";
		if (Has("TypeParameter"))
			return "TypeParameter";
		if (Has("Interface"))
			return "Interface";
		if (Has("Enum"))
			return "Enum";
		if (Has("Delegate"))
			return "Delegate";
		if (Has("Structure") || Has("Struct"))
			return "Struct";
		if (Has("Class"))
			return "Class";
		if (Has("Module"))
			return "Module";
		if (Has("Namespace"))
			return "Namespace";
		if (Has("Alias"))
			return "Alias";
		if (Has("Keyword") || Has("Preprocessor") || Has("Directive"))
			return "Keyword";
		return "Class";
	}

	private static IReadOnlyList<string> MapRoslynTags(ImmutableArray<string> tags, string kind)
	{
		var result = new List<string>();
		foreach (var tag in tags)
		{
			var mapped = tag switch
			{
				"Structure" or "Struct" => "Structure",
				"NamedArgument" or "Parameter" => "Parameter",
				"Preprocessor" or "Directive" => "Keyword",
				"EnumMember" => "Field",
				_ => tag,
			};
			if (!result.Contains(mapped))
				result.Add(mapped);
		}
		if (result.Count == 0)
		{
			var fallback = kind switch
			{
				"Struct" => "Structure",
				_ => kind,
			};
			result.Add(fallback);
		}
		return result;
	}

	private static IReadOnlyList<CSharpCommitCharacterRule>? BuildRoslynCommitRules(CompletionList completionList, CompletionItem item)
	{
		var rules = new List<CSharpCommitCharacterRule>();
		var defaults = completionList.Rules.DefaultCommitCharacters;
		if (defaults.Length > 0)
			rules.Add(new CSharpCommitCharacterRule(CSharpCommitCharacterModificationKind.Replace, defaults.ToArray()));
		foreach (var rule in item.Rules.CommitCharacterRules)
		{
			var kind = rule.Kind switch
			{
				CharacterSetModificationKind.Add => CSharpCommitCharacterModificationKind.Add,
				CharacterSetModificationKind.Remove => CSharpCommitCharacterModificationKind.Remove,
				_ => CSharpCommitCharacterModificationKind.Replace,
			};
			rules.Add(new CSharpCommitCharacterRule(kind, rule.Characters.ToArray()));
		}
		return rules.Count > 0 ? rules : null;
	}

	private static CSharpEnterKeyRule MapRoslynEnterRule(EnterKeyRule itemRule, EnterKeyRule defaultRule)
	{
		var rule = itemRule == EnterKeyRule.Default ? defaultRule : itemRule;
		return rule switch
		{
			EnterKeyRule.Always => CSharpEnterKeyRule.Always,
			EnterKeyRule.Never => CSharpEnterKeyRule.Never,
			EnterKeyRule.AfterFullyTypedWord => CSharpEnterKeyRule.AfterFullyTypedWord,
			_ => CSharpEnterKeyRule.Default,
		};
	}

	/// <summary>
	/// Merges Roslyn completion items into the manual provider output. Manual items encode the
	/// project's richer signature/description format and stay authoritative when the same item is
	/// present in both lists; Roslyn-only items (snippets, overrides, usings, directives, named
	/// arguments, object initializer members, ...) are appended with Roslyn's commit/Enter rules.
	/// </summary>
	private static List<CSharpCompletionItem> MergeRoslynCompletionItems(
		List<CSharpCompletionItem> manualItems,
		IReadOnlyList<CSharpCompletionItem>? roslynItems)
	{
		if (roslynItems is null || roslynItems.Count == 0)
			return manualItems;
		var result = new List<CSharpCompletionItem>(manualItems.Count + roslynItems.Count);
		var indexByKey = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
		foreach (var item in manualItems)
		{
			var key = CompletionMergeKey(item);
			if (indexByKey.TryGetValue(key, out var existing))
			{
				// Manual provider already deduped by DisplayText+InsertionText; keep the first.
				_ = existing;
				continue;
			}
			indexByKey[key] = result.Count;
			result.Add(item);
		}
		foreach (var roslyn in roslynItems)
		{
			var key = CompletionMergeKey(roslyn);
			if (indexByKey.TryGetValue(key, out var existing))
			{
				var manual = result[existing];
				bool allowRichReplacement = manual.Kind is not ("Keyword" or "Namespace") &&
					(manual.Kind is "Method" or "ExtensionMethod" or "Parameter" or "Snippet" ||
					 roslyn.Tags is { Count: > 0 } && roslyn.Tags.Any(t => t is "Override" or "MethodBody" or "Snippet" or "NamedArgument" or "Using" or "Attribute" or "Preprocessor"));
				bool richInsertion = allowRichReplacement &&
					!string.Equals(roslyn.InsertionText, manual.InsertionText, StringComparison.Ordinal) &&
					(roslyn.ReplaceLength != manual.ReplaceLength ||
					 roslyn.ReplaceStart != manual.ReplaceStart ||
					 roslyn.InsertionText.Length > (roslyn.FilterText?.Length ?? roslyn.DisplayText.Length));
				var merged = manual with
				{
					IsSuggestionMode = manual.IsSuggestionMode || roslyn.IsSuggestionMode,
					EnterKeyRule = roslyn.EnterKeyRule != CSharpEnterKeyRule.Default ? roslyn.EnterKeyRule : manual.EnterKeyRule,
					CommitCharacterRules = roslyn.CommitCharacterRules ?? manual.CommitCharacterRules,
					DescriptionParts = roslyn.DescriptionParts ?? manual.DescriptionParts,
					Tags = manual.Tags is { Count: > 0 } ? manual.Tags : roslyn.Tags,
					XmlDocumentation = manual.XmlDocumentation ?? roslyn.XmlDocumentation,
					Signature = manual.Signature ?? roslyn.Signature,
				};
				if (richInsertion)
				{
					merged = merged with
					{
						InsertionText = roslyn.InsertionText,
						ReplaceStart = roslyn.ReplaceStart,
						ReplaceLength = roslyn.ReplaceLength,
						CaretOffset = roslyn.CaretOffset,
					};
				}
				result[existing] = merged;
				continue;
			}
			indexByKey[key] = result.Count;
			result.Add(roslyn);
		}
		return result;
	}

	private static string CompletionMergeKey(CSharpCompletionItem item)
	{
		var name = item.FilterText;
		if (string.IsNullOrWhiteSpace(name))
			name = item.InsertionText;
		if (string.IsNullOrWhiteSpace(name))
			name = item.DisplayText;
		var kind = item.Kind switch
		{
			"Struct" => "Structure",
			"Parameter" or "Local" => item.Kind,
			_ => item.Kind,
		};
		return kind + "\u0000" + name;
	}

	private async Task<CSharpQuickInfo?> TryGetRoslynQuickInfoAsync(
		IntellisenseCompilation context,
		CancellationToken cancellationToken)
	{
		if (context is null || !RoslynCompletionHostAvailable)
			return null;
		AdhocWorkspace? workspace = null;
		try
		{
			var built = await TryCreateRoslynDocumentAsync(context, cancellationToken).ConfigureAwait(false);
			if (built is null)
				return null;
			workspace = built.Value.Workspace;
			var document = built.Value.Document;
			var service = QuickInfoService.GetService(document);
			if (service is null)
				return null;
			var item = await service.GetQuickInfoAsync(
				document,
				Math.Clamp(context.CaretOffset, 0, context.Text.Length),
				cancellationToken).ConfigureAwait(false);
			if (item is null || item.Sections.Length == 0)
				return null;
			var sections = new List<CSharpQuickInfoPart>();
			string? signature = null;
			var documentation = new List<string>();
			foreach (var section in item.Sections)
			{
				if (string.IsNullOrWhiteSpace(section.Text))
					continue;
				var kind = MapQuickInfoSectionKind(section.Kind);
				var parts = new List<CSharpTaggedText>();
				foreach (var tagged in section.TaggedParts)
				{
					if (!string.IsNullOrEmpty(tagged.Text))
						parts.Add(new CSharpTaggedText(tagged.Text, tagged.Tag));
				}
				var part = new CSharpQuickInfoPart(section.Text.Trim(), kind, parts.Count > 0 ? parts : null);
				sections.Add(part);
				if (signature is null && kind is "Signature" or "Text" or "Usage")
					signature = part.Text;
				if (kind is "Documentation" or "Remarks" or "Returns" or "Value" or "Exception" or "TypeParameters")
					documentation.Add(part.Text);
			}
			if (sections.Count == 0)
				return null;
			var text = string.Join("\n", sections.Select(s => s.Text));
			var kindLabel = MapQuickInfoTagKind(item.Tags);
			return new CSharpQuickInfo(
				text,
				documentation.Count > 0 ? string.Join("\n", documentation) : null,
				kindLabel,
				signature ?? text,
				sections);
		}
		catch (OperationCanceledException)
		{
			throw;
		}
		catch
		{
			return null;
		}
		finally
		{
			workspace?.Dispose();
		}
	}

	private static string MapQuickInfoSectionKind(string? kind) => kind switch
	{
		QuickInfoSectionKinds.Description => "Signature",
		QuickInfoSectionKinds.Usage => "Usage",
		QuickInfoSectionKinds.DocumentationComments => "Documentation",
		QuickInfoSectionKinds.RemarksDocumentationComments => "Remarks",
		QuickInfoSectionKinds.ReturnsDocumentationComments => "Returns",
		QuickInfoSectionKinds.ValueDocumentationComments => "Value",
		QuickInfoSectionKinds.Exception => "Exception",
		QuickInfoSectionKinds.TypeParameters => "TypeParameters",
		QuickInfoSectionKinds.Captures => "Captures",
		QuickInfoSectionKinds.AnonymousTypes => "AnonymousTypes",
		QuickInfoSectionKinds.Text => "Text",
		_ => "Text",
	};

	private static string MapQuickInfoTagKind(ImmutableArray<string> tags)
	{
		foreach (var tag in tags)
		{
			switch (tag)
			{
				case "Method":
					return "Method";
				case "Class":
					return "Class";
				case "Structure":
					return "Struct";
				case "Interface":
					return "Interface";
				case "Enum":
					return "Enum";
				case "Delegate":
					return "Delegate";
				case "Property":
					return "Property";
				case "Field":
					return "Field";
				case "Event":
					return "Event";
				case "Local":
					return "Local";
				case "Parameter":
					return "Parameter";
				case "Namespace":
					return "Namespace";
				case "Keyword":
					return "Keyword";
				case "Constant":
					return "Constant";
			}
		}
		return "QuickInfo";
	}
}
