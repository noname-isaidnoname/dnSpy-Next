using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.RegularExpressions;
using dnlib.DotNet;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.OutputVisitor;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.Metadata;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Services;

/// <summary>One source-mapped statement/instruction in a decompiled or IL document.</summary>
/// <param name="DocumentStartLine">1-based start line in the displayed document.</param>
/// <param name="DocumentStartColumn">1-based start column in the displayed document.</param>
/// <param name="DocumentEndLine">1-based end line in the displayed document.</param>
/// <param name="DocumentEndColumn">1-based end column in the displayed document.</param>
/// <param name="SourcePath">Full source file path from the portable PDB, or the PDB document name.</param>
/// <param name="SourceLine">1-based source line in the original source file.</param>
/// <param name="MethodToken">Metadata token of the IL method containing the statement (0 if unknown).</param>
/// <param name="ILOffset">IL offset of the statement/instruction (or -1 if unknown).</param>
public sealed record DebugMappingEntry(
	int DocumentStartLine,
	int DocumentStartColumn,
	int DocumentEndLine,
	int DocumentEndColumn,
	string SourcePath,
	int SourceLine,
	int MethodToken = 0,
	int ILOffset = -1);

/// <summary>
/// Source map for one open code document, built from the decompiler's AST sequence points
/// (<see cref="CSharpDecompiler.CreateSequencePoints"/>) plus the portable PDB sequence points
/// (or from the displayed IL instructions plus the PDB). Used for real breakpoint placement,
/// breakpoint glyphs and the current-statement marker; no synthetic/unmapped breakpoints are
/// produced.
/// </summary>
public sealed class DebugDocumentMap
{
	public DebugDocumentMap(CodeDocumentViewModel? document, IReadOnlyList<DebugMappingEntry> entries, string status, bool isSupported = true)
	{
		Document = document;
		Entries = entries ?? Array.Empty<DebugMappingEntry>();
		Status = status ?? "";
		IsSupported = isSupported;
	}

	public CodeDocumentViewModel? Document { get; }
	public IReadOnlyList<DebugMappingEntry> Entries { get; }
	public string Status { get; }
	public bool IsSupported { get; }

	public bool HasMappings => Entries.Count > 0;
	public int Count => Entries.Count;

	/// <summary>
	/// Finds the statement/instruction mapped at a 1-based document line (and optional column).
	/// Prefers an entry whose span contains the column, then one starting on the line, then the
	/// smallest span intersected by the line.
	/// </summary>
	public DebugMappingEntry? FindByDocumentLine(int line1Based, int? column1Based = null)
	{
		if (line1Based <= 0 || Entries.Count == 0)
			return null;
		List<DebugMappingEntry>? hits = null;
		foreach (var entry in Entries)
		{
			if (line1Based < entry.DocumentStartLine || line1Based > entry.DocumentEndLine)
				continue;
			(hits ??= new List<DebugMappingEntry>()).Add(entry);
		}
		if (hits is null || hits.Count == 0)
			return null;
		if (hits.Count == 1)
			return hits[0];

		if (column1Based is { } column)
		{
			DebugMappingEntry? bestColumn = null;
			int bestSpan = int.MaxValue;
			foreach (var entry in hits)
			{
				if (!ContainsColumn(entry, line1Based, column))
					continue;
				int span = SpanLength(entry);
				if (bestColumn is null || span < bestSpan)
				{
					bestColumn = entry;
					bestSpan = span;
				}
			}
			if (bestColumn is not null)
				return bestColumn;
		}

		DebugMappingEntry? bestStart = null;
		int bestStartSpan = int.MaxValue;
		foreach (var entry in hits)
		{
			if (entry.DocumentStartLine != line1Based)
				continue;
			int span = SpanLength(entry);
			if (bestStart is null || span < bestStartSpan ||
				(span == bestStartSpan && entry.DocumentStartColumn < bestStart.DocumentStartColumn))
			{
				bestStart = entry;
				bestStartSpan = span;
			}
		}
		if (bestStart is not null)
			return bestStart;

		DebugMappingEntry? smallest = null;
		int smallestSpan = int.MaxValue;
		foreach (var entry in hits)
		{
			int span = SpanLength(entry);
			if (smallest is null || span < smallestSpan)
			{
				smallest = entry;
				smallestSpan = span;
			}
		}
		return smallest;
	}

	/// <summary>Returns all entries mapped to a source file/line.</summary>
	public IReadOnlyList<DebugMappingEntry> FindBySource(string sourcePath, int sourceLine)
	{
		if (string.IsNullOrWhiteSpace(sourcePath) || sourceLine <= 0 || Entries.Count == 0)
			return Array.Empty<DebugMappingEntry>();
		List<DebugMappingEntry>? hits = null;
		foreach (var entry in Entries)
		{
			if (entry.SourceLine != sourceLine)
				continue;
			if (!DebugCodeMappingService.PathsEqual(entry.SourcePath, sourcePath))
				continue;
			(hits ??= new List<DebugMappingEntry>()).Add(entry);
		}
		return hits ?? (IReadOnlyList<DebugMappingEntry>)Array.Empty<DebugMappingEntry>();
	}

	/// <summary>Returns the first display line (1-based) mapped to a source file/line, or null.</summary>
	public int? FindDisplayLineForSource(string sourcePath, int sourceLine)
	{
		var hits = FindBySource(sourcePath, sourceLine);
		if (hits.Count == 0)
			return null;
		int best = int.MaxValue;
		foreach (var entry in hits)
		{
			if (entry.DocumentStartLine > 0 && entry.DocumentStartLine < best)
				best = entry.DocumentStartLine;
		}
		return best == int.MaxValue ? null : best;
	}

	/// <summary>Returns the entry mapped to a source location whose display span is closest to a column/line.</summary>
	public DebugMappingEntry? FindBySourceNearest(string sourcePath, int sourceLine, int? preferredDisplayLine = null)
	{
		var hits = FindBySource(sourcePath, sourceLine);
		if (hits.Count == 0)
			return null;
		if (hits.Count == 1 || preferredDisplayLine is null)
			return hits[0];
		DebugMappingEntry best = hits[0];
		int bestDistance = Math.Abs(best.DocumentStartLine - preferredDisplayLine.Value);
		for (int i = 1; i < hits.Count; i++)
		{
			int distance = Math.Abs(hits[i].DocumentStartLine - preferredDisplayLine.Value);
			if (distance < bestDistance)
			{
				best = hits[i];
				bestDistance = distance;
			}
		}
		return best;
	}

	private static bool ContainsColumn(DebugMappingEntry entry, int line, int column)
	{
		if (line == entry.DocumentStartLine && column < entry.DocumentStartColumn)
			return false;
		if (line == entry.DocumentEndLine && column > entry.DocumentEndColumn)
			return false;
		return true;
	}

	private static int SpanLength(DebugMappingEntry entry)
	{
		int lines = Math.Max(0, entry.DocumentEndLine - entry.DocumentStartLine);
		if (lines > 0)
			return lines * 10_000 + Math.Max(0, entry.DocumentEndColumn);
		return Math.Max(0, entry.DocumentEndColumn - entry.DocumentStartColumn);
	}
}

/// <summary>First source-mapped PDB entry point of one method.</summary>
public sealed record DebugMethodEntryLocation(int MethodToken, string SourcePath, int SourceLine);

/// <summary>
/// Builds <see cref="DebugDocumentMap"/> instances for decompiled C# and IL documents.
/// C# mapping uses the decompiler's own AST sequence points (<c>CSharpDecompiler.CreateSequencePoints</c>)
/// combined with the portable PDB sequence points resolved through <see cref="IDebugInfoProvider"/>-
/// compatible metadata reading; IL mapping parses the shown IL instructions and resolves their
/// offsets through the PDB. Adapted from dnSpy's method-statement mapping (GPLv3, dnSpyEx) to the
/// ICSharpCode.Decompiler 11.3 public API.
/// </summary>
public sealed class DebugCodeMappingService
{
	private static readonly Regex IlMethodTokenRegex = new(@"\.method\s*/\*\s*([0-9A-Fa-f]{8})\s*\*/", RegexOptions.Compiled | RegexOptions.CultureInvariant);
	private static readonly Regex TokenCommentRegex = new(@"//\s*Token:\s*0x([0-9A-Fa-f]{8})", RegexOptions.Compiled | RegexOptions.CultureInvariant);
	private static readonly Regex IlOffsetRegex = new(@"\bIL_([0-9A-Fa-f]+):", RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly StringComparer PathComparer =
		OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

	public static bool PathsEqual(string? left, string? right)
	{
		if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
			return false;
		string a = NormalizeComparablePath(left!);
		string b = NormalizeComparablePath(right!);
		if (PathComparer.Equals(a, b))
			return true;
		// A PDB may contain a relative document name or an old build-machine path; fall back to the
		// file name only when one side is not an existing rooted path.
		bool aExists = SafeFileExists(a);
		bool bExists = SafeFileExists(b);
		if (aExists && bExists)
			return false;
		string fa = SafeFileName(a);
		string fb = SafeFileName(b);
		return fa.Length > 0 && PathComparer.Equals(fa, fb);
	}

	public static string NormalizeComparablePath(string path)
	{
		if (string.IsNullOrWhiteSpace(path))
			return "";
		string trimmed = path.Trim();
		if (trimmed.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
		{
			try { trimmed = new Uri(trimmed).LocalPath; }
			catch { }
		}
		try { return Path.GetFullPath(trimmed); }
		catch { return trimmed; }
	}

	private static bool SafeFileExists(string path)
	{
		try { return path.Length > 0 && File.Exists(path); }
		catch { return false; }
	}

	private static string SafeFileName(string path)
	{
		try { return Path.GetFileName(path) ?? ""; }
		catch { return ""; }
	}

	/// <summary>
	/// Returns the first source-mapped PDB sequence point for each supplied method token (used by
	/// class breakpoints, which map to real method-entry source lines rather than synthetic locations).
	/// </summary>
	public IReadOnlyList<DebugMethodEntryLocation> GetMethodEntryLocations(LoadedAssembly assembly, IEnumerable<int> methodTokens)
	{
		var result = new List<DebugMethodEntryLocation>();
		string? pdbPath = FindPdbPath(assembly.Path);
		if (pdbPath is null)
			return result;
		using var pdb = PortablePdbSymbols.TryOpen(pdbPath);
		if (pdb is null)
			return result;
		string assemblyDirectory = Path.GetDirectoryName(assembly.Path) ?? "";
		var seen = new HashSet<int>();
		foreach (int token in methodTokens)
		{
			if (token == 0 || !seen.Add(token))
				continue;
			var point = pdb.GetFirstVisiblePoint(token);
			if (point is null)
				continue;
			string sourcePath = NormalizeSourcePath(point.DocumentPath, assemblyDirectory);
			if (string.IsNullOrWhiteSpace(sourcePath) || point.Line <= 0)
				continue;
			result.Add(new DebugMethodEntryLocation(token, sourcePath, point.Line));
		}
		return result;
	}

	/// <summary>
	/// Builds the source map for <paramref name="document"/>. Safe to call from a background thread;
	/// exceptions are converted into an unsupported/empty map with a diagnostic status.
	/// </summary>
	public DebugDocumentMap Build(CodeDocumentViewModel document, DecompilerPreferences? preferences = null)
	{
		ArgumentNullException.ThrowIfNull(document);
		if (document.Kind is not (CodeDocumentKind.CSharp or CodeDocumentKind.IL))
		{
			return new DebugDocumentMap(
				document,
				Array.Empty<DebugMappingEntry>(),
				string.Format(Localization.T("No debug source mapping for {0} documents."), document.DisplayLanguage),
				isSupported: false);
		}
		try
		{
			return document.Kind == CodeDocumentKind.CSharp
				? BuildCSharpMap(document, preferences ?? new DecompilerPreferences())
				: BuildIlMap(document);
		}
		catch (Exception ex)
		{
			return new DebugDocumentMap(
				document,
				Array.Empty<DebugMappingEntry>(),
				string.Format(Localization.T("Could not build source map: {0}"), ex.Message),
				isSupported: true);
		}
	}

	// ---------------------------------------------------------------------
	// C# decompiled document mapping
	// ---------------------------------------------------------------------

	private static DebugDocumentMap BuildCSharpMap(CodeDocumentViewModel document, DecompilerPreferences preferences)
	{
		var assembly = document.Assembly;
		var settings = DecompilerService.CreateSettings(preferences);
		settings.ThrowOnAssemblyResolveErrors = false;

		using var peFile = CreatePEFile(assembly);
		var resolver = CreateAssemblyResolver(assembly);
		var decompiler = new CSharpDecompiler(peFile, resolver, settings);
		DecompilerService.ConfigureDecompiler(decompiler, preferences);

		SyntaxTree tree;
		if (document.EntityToken != 0)
		{
			var handle = MetadataTokens.EntityHandle(document.EntityToken);
			tree = decompiler.Decompile(handle);
		}
		else
		{
			tree = decompiler.DecompileWholeModuleAsSingleFile();
		}
		DecompilerAstPostProcessor.Apply(tree, preferences, settings);

		// Print with the location-recording token writer. This emits the same transformed tree as
		// DecompilerService while storing StartLocation/EndLocation on every AST node, which
		// CreateSequencePoints needs to map AST statements back to IL offsets.
		var writer = new StringWriter(CultureInfo.InvariantCulture);
		var tokenWriter = TokenWriter.CreateWriterThatSetsLocationsInAST(writer, settings.CSharpFormattingOptions.IndentationString);
		var outputVisitor = new CSharpOutputVisitor(tokenWriter, settings.CSharpFormattingOptions);
		tree.AcceptVisitor(outputVisitor);
		string rawText = NormalizeNewlines(writer.ToString());

		// Apply the same token/RVA comment injection as DecompilerService and use its line map.
		string finalText = rawText;
		TokenCommentApplication? tokenComments = null;
		if (preferences.ShowTokenAndRvaComments)
		{
			IMDTokenProvider? fallback = null;
			if (document.EntityToken != 0)
			{
				try { fallback = assembly.Module.ResolveToken(document.EntityToken); }
				catch { }
			}
			tokenComments = DecompilerTokenComments.InjectCSharp(rawText, assembly.Module, fallback);
			finalText = tokenComments.Text;
		}

		var rawLines = rawText.Split('\n');
		var displayLines = NormalizeNewlines(document.Text).Split('\n');
		var rawToDisplay = BuildLineMap(rawLines, NormalizeNewlines(finalText).Split('\n'), displayLines, tokenComments);

		string? pdbPath = FindPdbPath(assembly.Path);
		if (pdbPath is null)
		{
			return new DebugDocumentMap(
				document,
				Array.Empty<DebugMappingEntry>(),
				string.Format(Localization.T("No portable PDB found for {0}; source breakpoints are unavailable."), Path.GetFileName(assembly.Path)));
		}

		using var pdb = PortablePdbSymbols.TryOpen(pdbPath);
		if (pdb is null)
		{
			return new DebugDocumentMap(
				document,
				Array.Empty<DebugMappingEntry>(),
				string.Format(Localization.T("Could not read portable PDB '{0}'; source breakpoints are unavailable."), Path.GetFileName(pdbPath)));
		}

		var pointsByFunction = decompiler.CreateSequencePoints(tree);
		var entries = new List<DebugMappingEntry>();
		string assemblyDirectory = Path.GetDirectoryName(assembly.Path) ?? "";
		foreach (var pair in pointsByFunction)
		{
			var function = pair.Key;
			var generatedPoints = pair.Value;
			var methodHandle = function.Method?.MetadataToken ?? default;
			if (methodHandle.IsNil)
				continue;
			int methodToken = MetadataTokens.GetToken(methodHandle);
			if (methodToken == 0 || generatedPoints is null)
				continue;
			(int StartLine, int EndLine, int StartColumn, int EndColumn)? previousVisibleSpan = null;
			foreach (var generated in generatedPoints.OrderBy(point => point.Offset))
			{
				if (generated.IsHidden)
				{
					// A hidden decompiler sequence point can represent folded continuation code from the
					// previous visible statement (for example "int sum = a + b; return sum;" folded to
					// "return a + b;"). When the hidden range starts exactly at a real PDB sequence point,
					// associate that source line with the previous visible displayed statement so
					// breakpoints/current-statement markers set on the folded source line still map.
					if (previousVisibleSpan is { } previous)
					{
						var hiddenPoint = pdb.FindAtOffset(methodToken, generated.Offset);
						if (hiddenPoint is not null && hiddenPoint.Offset == generated.Offset && hiddenPoint.Line > 0)
						{
							string hiddenSourcePath = NormalizeSourcePath(hiddenPoint.DocumentPath, assemblyDirectory);
							if (!string.IsNullOrWhiteSpace(hiddenSourcePath))
							{
								entries.Add(new DebugMappingEntry(
									previous.StartLine,
									previous.StartColumn,
									previous.EndLine,
									previous.EndColumn,
									hiddenSourcePath,
									hiddenPoint.Line,
									methodToken,
									generated.Offset));
							}
						}
					}
					continue;
				}
				int startRawLine = generated.StartLine;
				int endRawLine = generated.EndLine > 0 ? generated.EndLine : generated.StartLine;
				if (startRawLine <= 0 || startRawLine > rawToDisplay.Length)
					continue;
				int displayStart = rawToDisplay[startRawLine - 1];
				if (displayStart < 0)
					continue;
				int displayEnd = displayStart;
				if (endRawLine >= startRawLine && endRawLine <= rawToDisplay.Length)
				{
					int mappedEnd = rawToDisplay[endRawLine - 1];
					if (mappedEnd >= displayStart)
						displayEnd = mappedEnd;
				}
				if (displayStart >= displayLines.Length)
					continue;
				if (displayEnd >= displayLines.Length)
					displayEnd = displayLines.Length - 1;
				int startColumn = Math.Max(1, generated.StartColumn);
				int endColumn = Math.Max(startColumn, generated.EndColumn);
				previousVisibleSpan = (displayStart + 1, displayEnd + 1, startColumn, endColumn);

				var pdbPoint = pdb.FindInRange(methodToken, generated.Offset, generated.EndOffset);
				if (pdbPoint is null)
					continue;
				string sourcePath = NormalizeSourcePath(pdbPoint.DocumentPath, assemblyDirectory);
				if (string.IsNullOrWhiteSpace(sourcePath) || pdbPoint.Line <= 0)
					continue;
				entries.Add(new DebugMappingEntry(
					displayStart + 1,
					startColumn,
					displayEnd + 1,
					endColumn,
					sourcePath,
					pdbPoint.Line,
					methodToken,
					generated.Offset));
			}
		}

		entries.Sort(static (a, b) =>
		{
			int c = a.DocumentStartLine.CompareTo(b.DocumentStartLine);
			if (c != 0)
				return c;
			c = a.DocumentStartColumn.CompareTo(b.DocumentStartColumn);
			if (c != 0)
				return c;
			c = a.DocumentEndLine.CompareTo(b.DocumentEndLine);
			if (c != 0)
				return c;
			return a.ILOffset.CompareTo(b.ILOffset);
		});

		string status = entries.Count > 0
			? string.Format(Localization.T("{0} source-mapped statement(s)"), entries.Count)
			: Localization.T("No source-mapped statements (the method has no PDB sequence points).");
		return new DebugDocumentMap(document, entries, status);
	}

	private static int[] BuildLineMap(
		string[] rawLines,
		string[] injectedLines,
		string[] displayLines,
		TokenCommentApplication? tokenComments)
	{
		var result = new int[rawLines.Length];
		Array.Fill(result, -1);
		if (rawLines.Length == 0 || displayLines.Length == 0)
			return result;

		// Fast path: the injected output (or raw output when token comments are off) matches the
		// displayed document line-for-line.
		bool fastPath = injectedLines.Length == displayLines.Length;
		if (fastPath)
		{
			for (int i = 0; i < injectedLines.Length; i++)
			{
				if (!string.Equals(injectedLines[i], displayLines[i], StringComparison.Ordinal))
				{
					fastPath = false;
					break;
				}
			}
		}
		if (fastPath)
		{
			for (int i = 0; i < rawLines.Length; i++)
			{
				int displayIndex = tokenComments is not null ? tokenComments.MapLine(i + 1) - 1 : i;
				if (displayIndex >= 0 && displayIndex < displayLines.Length &&
					string.Equals(rawLines[i], displayLines[displayIndex], StringComparison.Ordinal))
					result[i] = displayIndex;
			}
			return result;
		}

		// Fallback for documents whose displayed text was re-decompiled with different settings or
		// edited in the viewer: align raw lines in order against the displayed text.
		int searchFrom = 0;
		int provisionalDelta = displayLines.Length - rawLines.Length;
		for (int i = 0; i < rawLines.Length; i++)
		{
			string line = rawLines[i];
			if (line.Length == 0)
			{
				int preferred = Math.Clamp(i + provisionalDelta, 0, displayLines.Length - 1);
				if (preferred >= searchFrom && preferred < displayLines.Length && displayLines[preferred].Length == 0)
				{
					result[i] = preferred;
					searchFrom = preferred + 1;
				}
				continue;
			}
			for (int j = searchFrom; j < displayLines.Length; j++)
			{
				if (string.Equals(displayLines[j], line, StringComparison.Ordinal))
				{
					result[i] = j;
					searchFrom = j + 1;
					break;
				}
			}
		}
		return result;
	}

	// ---------------------------------------------------------------------
	// IL document mapping
	// ---------------------------------------------------------------------

	private static DebugDocumentMap BuildIlMap(CodeDocumentViewModel document)
	{
		var assembly = document.Assembly;
		string? pdbPath = FindPdbPath(assembly.Path);
		if (pdbPath is null)
		{
			return new DebugDocumentMap(
				document,
				Array.Empty<DebugMappingEntry>(),
				string.Format(Localization.T("No portable PDB found for {0}; source breakpoints are unavailable."), Path.GetFileName(assembly.Path)));
		}
		using var pdb = PortablePdbSymbols.TryOpen(pdbPath);
		if (pdb is null)
		{
			return new DebugDocumentMap(
				document,
				Array.Empty<DebugMappingEntry>(),
				string.Format(Localization.T("Could not read portable PDB '{0}'; source breakpoints are unavailable."), Path.GetFileName(pdbPath)));
		}

		string assemblyDirectory = Path.GetDirectoryName(assembly.Path) ?? "";
		var entries = new List<DebugMappingEntry>();
		IReadOnlyList<string> lines = document.IsEditableIl
			? NormalizeNewlines(document.EditableText).Split('\n')
			: document.Highlighted.Lines;
		int currentMethodToken = 0;
		for (int i = 0; i < lines.Count; i++)
		{
			string line = lines[i] ?? "";
			if (line.Contains(".method", StringComparison.Ordinal))
			{
				currentMethodToken = ParseMethodToken(lines, i);
				if (currentMethodToken != 0)
				{
					var first = pdb.GetFirstVisiblePoint(currentMethodToken);
					if (first is not null)
					{
						string sourcePath = NormalizeSourcePath(first.DocumentPath, assemblyDirectory);
						if (!string.IsNullOrWhiteSpace(sourcePath) && first.Line > 0)
						{
							int column = Math.Max(1, line.IndexOf(".method", StringComparison.Ordinal) + 1);
							entries.Add(new DebugMappingEntry(
								i + 1,
								column,
								i + 1,
								Math.Max(column + 1, line.Length + 1),
								sourcePath,
								first.Line,
								currentMethodToken,
								first.Offset));
						}
					}
				}
				continue;
			}
			if (line.Contains("// end of method", StringComparison.Ordinal))
			{
				currentMethodToken = 0;
				continue;
			}
			if (currentMethodToken == 0)
				continue;
			var match = IlOffsetRegex.Match(line);
			if (!match.Success)
				continue;
			if (!int.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int offset))
				continue;
			var point = pdb.FindAtOffset(currentMethodToken, offset);
			if (point is null)
				continue;
			string path = NormalizeSourcePath(point.DocumentPath, assemblyDirectory);
			if (string.IsNullOrWhiteSpace(path) || point.Line <= 0)
				continue;
			int ilColumn = Math.Max(1, match.Index + 1);
			entries.Add(new DebugMappingEntry(
				i + 1,
				ilColumn,
				i + 1,
				Math.Max(ilColumn + 1, line.Length + 1),
				path,
				point.Line,
				currentMethodToken,
				offset));
		}

		string status = entries.Count > 0
			? string.Format(Localization.T("{0} source-mapped IL instruction(s)"), entries.Count)
			: Localization.T("No source-mapped IL instructions (metadata tokens are hidden or the method has no PDB sequence points).");
		return new DebugDocumentMap(document, entries, status);
	}

	private static int ParseMethodToken(IReadOnlyList<string> lines, int methodLineIndex)
	{
		string line = lines[methodLineIndex] ?? "";
		var match = IlMethodTokenRegex.Match(line);
		if (match.Success &&
			int.TryParse(match.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int token) &&
			token != 0)
			return token;
		// If metadata token printing inside ".method /* ... */" is disabled, token/RVA comment
		// injection may still have emitted "// Token: 0x..." immediately before the declaration.
		for (int i = methodLineIndex; i >= Math.Max(0, methodLineIndex - 4); i--)
		{
			var commentMatch = TokenCommentRegex.Match(lines[i] ?? "");
			if (!commentMatch.Success)
				continue;
			if (int.TryParse(commentMatch.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int commentToken) &&
				(commentToken >> 24) == 0x06)
				return commentToken;
		}
		return 0;
	}

	// ---------------------------------------------------------------------
	// Assembly / PDB helpers
	// ---------------------------------------------------------------------

	private static PEFile CreatePEFile(LoadedAssembly assembly)
	{
		var bytes = assembly.GetInMemoryModuleBytes();
		return bytes is null
			? new PEFile(assembly.Path)
			: new PEFile(assembly.Path, new MemoryStream(bytes), PEStreamOptions.PrefetchEntireImage);
	}

	private static UniversalAssemblyResolver CreateAssemblyResolver(LoadedAssembly assembly)
	{
		var resolver = new UniversalAssemblyResolver(assembly.Path, false, targetFramework: null, runtimePack: null);
		foreach (var dir in assembly.SearchDirectories)
		{
			try
			{
				if (Directory.Exists(dir))
					resolver.AddSearchDirectory(dir);
			}
			catch
			{
				// Ignore malformed search directories.
			}
		}
		string? assemblyDirectory = Path.GetDirectoryName(assembly.Path);
		if (!string.IsNullOrEmpty(assemblyDirectory))
			resolver.AddSearchDirectory(assemblyDirectory);
		return resolver;
	}

	private static string? FindPdbPath(string assemblyPath)
	{
		try
		{
			string sidecar = Path.ChangeExtension(assemblyPath, ".pdb");
			if (File.Exists(sidecar))
				return sidecar;
			string alternate = assemblyPath + ".pdb";
			if (File.Exists(alternate))
				return alternate;
		}
		catch
		{
			// Invalid paths simply have no PDB.
		}
		return null;
	}

	private static string NormalizeSourcePath(string? documentPath, string assemblyDirectory)
	{
		if (string.IsNullOrWhiteSpace(documentPath))
			return "";
		string path = documentPath!.Trim();
		if (path.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
		{
			try { path = new Uri(path).LocalPath; }
			catch { }
		}
		if (!Path.IsPathRooted(path) && !string.IsNullOrEmpty(assemblyDirectory))
		{
			try { path = Path.Combine(assemblyDirectory, path); }
			catch { }
		}
		try { return Path.GetFullPath(path); }
		catch { return path; }
	}

	private static string NormalizeNewlines(string text) =>
		(text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

	private sealed record PdbSequencePointRecord(int Offset, bool IsHidden, string DocumentPath, int Line);

	private sealed class PortablePdbSymbols : IDisposable
	{
		private readonly MemoryStream _stream;
		private readonly MetadataReaderProvider _provider;
		private readonly MetadataReader _reader;
		private readonly Dictionary<int, List<PdbSequencePointRecord>> _cache = new();

		private PortablePdbSymbols(MemoryStream stream, MetadataReaderProvider provider, MetadataReader reader)
		{
			_stream = stream;
			_provider = provider;
			_reader = reader;
		}

		public static PortablePdbSymbols? TryOpen(string pdbPath)
		{
			try
			{
				var bytes = File.ReadAllBytes(pdbPath);
				var stream = new MemoryStream(bytes, writable: false);
				var provider = MetadataReaderProvider.FromPortablePdbStream(stream);
				var reader = provider.GetMetadataReader();
				return new PortablePdbSymbols(stream, provider, reader);
			}
			catch
			{
				return null;
			}
		}

		/// <summary>
		/// Finds the first non-hidden PDB sequence point starting inside a generated sequence point's
		/// IL range (preferred), falling back to the sequence point active at the range start.
		/// </summary>
		public PdbSequencePointRecord? FindInRange(int methodToken, int startOffset, int endOffset)
		{
			if ((methodToken >> 24) != 0x06)
				return null;
			var points = GetPoints(methodToken);
			if (points.Count == 0)
				return null;
			if (endOffset > startOffset)
			{
				foreach (var point in points)
				{
					if (point.Offset < startOffset)
						continue;
					if (point.Offset >= endOffset)
						break;
					if (!point.IsHidden && point.Line > 0)
						return point;
				}
			}
			return FindAtOffset(methodToken, startOffset);
		}

		public PdbSequencePointRecord? FindAtOffset(int methodToken, int ilOffset)
		{
			if ((methodToken >> 24) != 0x06)
				return null;
			var points = GetPoints(methodToken);
			if (points.Count == 0)
				return null;
			PdbSequencePointRecord? active = null;
			foreach (var point in points)
			{
				if (point.Offset > ilOffset)
					break;
				active = point;
			}
			if (active is null || active.IsHidden || active.Line <= 0)
				return null;
			return active;
		}

		public PdbSequencePointRecord? GetFirstVisiblePoint(int methodToken)
		{
			if ((methodToken >> 24) != 0x06)
				return null;
			foreach (var point in GetPoints(methodToken))
			{
				if (!point.IsHidden && point.Line > 0 && !string.IsNullOrWhiteSpace(point.DocumentPath))
					return point;
			}
			return null;
		}

		private List<PdbSequencePointRecord> GetPoints(int methodToken)
		{
			if (_cache.TryGetValue(methodToken, out var cached))
				return cached;
			var list = new List<PdbSequencePointRecord>();
			try
			{
				int rid = methodToken & 0x00FFFFFF;
				if (rid <= 0 || rid > _reader.MethodDebugInformation.Count)
				{
					_cache[methodToken] = list;
					return list;
				}
				var methodHandle = MetadataTokens.MethodDefinitionHandle(rid);
				var debugHandle = methodHandle.ToDebugInformationHandle();
				var info = _reader.GetMethodDebugInformation(debugHandle);
				foreach (var sp in info.GetSequencePoints())
				{
					string docPath = "";
					if (!sp.Document.IsNil)
					{
						var doc = _reader.GetDocument(sp.Document);
						docPath = _reader.GetString(doc.Name);
					}
					list.Add(new PdbSequencePointRecord(sp.Offset, sp.IsHidden, docPath, sp.StartLine));
				}
				list.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));
			}
			catch
			{
				list.Clear();
			}
			_cache[methodToken] = list;
			return list;
		}

		public void Dispose()
		{
			_provider.Dispose();
			_stream.Dispose();
		}
	}
}
