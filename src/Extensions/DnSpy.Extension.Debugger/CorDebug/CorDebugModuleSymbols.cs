#if WINDOWS
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using ClrDebug;

namespace DnSpy.Extension.Debugger;

/// <summary>
/// Symbol information for a single CLR module: sequence point mappings for source breakpoints and stack
/// locations, and local variable names from portable or Windows PDBs. Loaded from the module file's PDB
/// when the module is loaded by ICorDebug.
/// </summary>
internal sealed class CorDebugModuleSymbols
{
	public readonly record struct SequencePoint(int Offset, string DocumentPath, int Line, int Column);

	public readonly record struct LocalScope(int StartOffset, int EndOffset, IReadOnlyDictionary<int, string> Names);

	private readonly Dictionary<int, List<SequencePoint>> _byMethod = new();
	private readonly Dictionary<int, List<LocalScope>> _scopesByMethod = new();
	private readonly Dictionary<string, List<(int MethodToken, SequencePoint Point)>> _byDocument = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, List<(int MethodToken, SequencePoint Point)>> _byFileName = new(StringComparer.OrdinalIgnoreCase);
	private string _moduleDirectory = "";

	public bool HasSymbols { get; private set; }
	public string? SymbolFile { get; private set; }
	public string? Error { get; private set; }

	private CorDebugModuleSymbols()
	{
	}

	public static CorDebugModuleSymbols Load(CorDebugModule module)
	{
		var result = new CorDebugModuleSymbols();
		string? modulePath = null;
		try
		{
			modulePath = module.Name;
		}
		catch
		{
		}
		if (string.IsNullOrWhiteSpace(modulePath) || !File.Exists(modulePath))
		{
			result.Error = "Module has no on-disk image; symbols cannot be loaded.";
			return result;
		}

		string pdbPath = Path.ChangeExtension(modulePath!, ".pdb");
		if (File.Exists(pdbPath) && result.TryLoadPortable(modulePath!, pdbPath))
			return result;

		// Native Windows PDBs are read through the diasymreader symbol binder when COM activation is available.
		string? headerError = result.Error;
		if (result.TryLoadWindowsPdb(module, modulePath!, pdbPath))
			return result;

		result.Error = result.Error ?? headerError ?? (File.Exists(pdbPath)
			? "PDB exists but no supported symbol reader could read it."
			: "No PDB file next to the module.");
		return result;
	}

	private bool TryLoadPortable(string modulePath, string pdbPath)
	{
		try
		{
			using var peStream = File.OpenRead(modulePath);
			using var peReader = new PEReader(peStream);
			if (!peReader.HasMetadata)
			{
				Error = "Module has no metadata.";
				return false;
			}
			var metadata = peReader.GetMetadataReader();
			using var pdbStream = File.OpenRead(pdbPath);
			using var provider = MetadataReaderProvider.FromPortablePdbStream(pdbStream);
			var pdb = provider.GetMetadataReader();
			string moduleDirectory = Path.GetDirectoryName(modulePath) ?? "";
		_moduleDirectory = moduleDirectory;

			foreach (var methodHandle in metadata.MethodDefinitions)
			{
				int token = MetadataTokens.GetToken(methodHandle);
				int row = MetadataTokens.GetRowNumber(methodHandle);
				if (row <= 0 || row > pdb.MethodDebugInformation.Count)
					continue;
				var debugInfoHandle = MetadataTokens.MethodDebugInformationHandle(row);
				var debugInfo = pdb.GetMethodDebugInformation(debugInfoHandle);
				foreach (var sp in debugInfo.GetSequencePoints())
				{
					if (sp.IsHidden)
						continue;
					var document = pdb.GetDocument(sp.Document);
					string docPath = NormalizeDocumentPath(pdb.GetString(document.Name), moduleDirectory);
					if (string.IsNullOrWhiteSpace(docPath))
						continue;
					var point = new SequencePoint(sp.Offset, docPath, sp.StartLine, sp.StartColumn);
					AddPoint(token, point);
				}
				var scopes = new List<LocalScope>();
				foreach (var scopeHandle in pdb.GetLocalScopes(debugInfoHandle))
				{
					var scope = pdb.GetLocalScope(scopeHandle);
					var names = new Dictionary<int, string>();
					foreach (var variableHandle in scope.GetLocalVariables())
					{
						var variable = pdb.GetLocalVariable(variableHandle);
						string name = pdb.GetString(variable.Name);
						if (!string.IsNullOrEmpty(name))
							names[variable.Index] = name;
					}
					if (names.Count > 0)
						scopes.Add(new LocalScope(scope.StartOffset, scope.EndOffset, names));
				}
				if (scopes.Count > 0)
					_scopesByMethod[token] = scopes;
			}
			HasSymbols = _byMethod.Count > 0;
			SymbolFile = pdbPath;
			return HasSymbols;
		}
		catch (Exception ex)
		{
			Error = ex.Message;
			_byMethod.Clear();
			_scopesByMethod.Clear();
			_byDocument.Clear();
			_byFileName.Clear();
			return false;
		}
	}

	private bool TryLoadWindowsPdb(CorDebugModule module, string modulePath, string pdbPath)
	{
		if (!File.Exists(pdbPath))
			return false;
		try
		{
			// ClrDebug's symbol interfaces use source-generated COM interop; CoCreateInstance plus
			// ClrDebug's StrategyBasedComWrappers factory is required instead of Activator casting
			// an RCW to GeneratedComInterface.
			var binderClsid = new Guid("0A29FF9E-7F9C-4437-8B11-F424491E3931");
			var binderIid = new Guid("AA544D42-28CB-11D3-BD22-0000F80849BD");
			int hr = CoCreateInstance(ref binderClsid, IntPtr.Zero, 1, ref binderIid, out IntPtr binderPtr);
			if (hr != 0 || binderPtr == IntPtr.Zero)
			{
				Error = "CoCreateInstance(CorSymBinder_SxS) failed: 0x" + hr.ToString("X8");
				return false;
			}
			ISymUnmanagedBinder rawBinder;
			try
			{
				rawBinder = ClrDebug.Extensions.GetObjectForIUnknown<ISymUnmanagedBinder>(binderPtr);
			}
			finally
			{
				Marshal.Release(binderPtr);
			}
			var binder = new SymUnmanagedBinder(rawBinder);
			var metaData = module.GetMetaDataInterface().MetaDataImport;
			var readerHr = binder.TryGetReaderForFile(metaData.Raw, modulePath, Path.GetDirectoryName(modulePath) ?? "", out var symReader);
			if (readerHr != HRESULT.S_OK || symReader is null)
			{
				Error = "SymUnmanagedBinder.GetReaderForFile failed: " + readerHr;
				return false;
			}
			var reader = symReader;

			foreach (int token in EnumerateMethodTokens(metaData))
			{
				SymUnmanagedMethod? method = null;
				if (reader.TryGetMethod(token, out var m) != HRESULT.S_OK || m is null)
					continue;
				method = m;
				int count = method.SequencePointCount;
				if (count <= 0)
					continue;
				var points = method.GetSequencePoints(count);
				for (int i = 0; i < points.offsets.Length; i++)
				{
					if (i >= points.lines.Length || i >= points.documents.Length)
						break;
					int line = points.lines[i];
					if (line == 0xFEefEE || line <= 0)
						continue;
					var doc = points.documents[i];
					if (doc is null)
						continue;
					string? docPath = null;
					try { docPath = new SymUnmanagedDocument(doc).URL; } catch { }
					if (string.IsNullOrWhiteSpace(docPath))
						continue;
					docPath = NormalizeDocumentPath(docPath!, Path.GetDirectoryName(modulePath) ?? "");
					var point = new SequencePoint(points.offsets[i], docPath, line, i < points.columns.Length ? points.columns[i] : 1);
					AddPoint(token, point);
				}
				try
				{
					var scopes = new List<LocalScope>();
					CollectWindowsPdbScopes(method.RootScope, scopes, 0);
					if (scopes.Count > 0)
						_scopesByMethod[token] = scopes;
				}
				catch
				{
				}
			}
			HasSymbols = _byMethod.Count > 0;
			SymbolFile = pdbPath;
			return HasSymbols;
		}
		catch (Exception ex)
		{
			Error = ex.Message;
			_byMethod.Clear();
			_scopesByMethod.Clear();
			_byDocument.Clear();
			_byFileName.Clear();
			return false;
		}
	}


	private static void CollectWindowsPdbScopes(SymUnmanagedScope? scope, List<LocalScope> scopes, int depth)
	{
		if (scope is null || depth > 32)
			return;
		try
		{
			var locals = scope.Locals;
			var names = new Dictionary<int, string>();
			for (int i = 0; i < locals.Length; i++)
			{
				try
				{
					string name = locals[i].Name;
					if (!string.IsNullOrEmpty(name))
						names[i] = name;
				}
				catch
				{
				}
			}
			if (names.Count > 0)
				scopes.Add(new LocalScope(scope.StartOffset, scope.EndOffset, names));
			foreach (var child in scope.Children)
				CollectWindowsPdbScopes(child, scopes, depth + 1);
		}
		catch
		{
		}
	}

	private static IEnumerable<int> EnumerateMethodTokens(MetaDataImport metaData)
	{
		var tokens = new List<int>();
		nint enumHandle = 0;
		var typeBuffer = new mdTypeDef[64];
		while (true)
		{
			int count = metaData.EnumTypeDefs(ref enumHandle, typeBuffer);
			for (int i = 0; i < count; i++)
			{
				nint methodEnum = 0;
				var methodBuffer = new mdMethodDef[64];
				while (true)
				{
					int methods = metaData.EnumMethods(ref methodEnum, typeBuffer[i], methodBuffer);
					for (int j = 0; j < methods; j++)
						tokens.Add(methodBuffer[j].Value > int.MaxValue ? (int)methodBuffer[j].Value : (int)methodBuffer[j].Value);
					if (methods < methodBuffer.Length)
						break;
				}
			}
			if (count < typeBuffer.Length)
				break;
		}
		return tokens;
	}

	private void AddPoint(int methodToken, SequencePoint point)
	{
		if (!_byMethod.TryGetValue(methodToken, out var list))
		{
			list = new List<SequencePoint>();
			_byMethod[methodToken] = list;
		}
		list.Add(point);
		AddDocumentPoint(methodToken, point);
	}

	/// <summary>
	/// Applies an Edit-and-Continue PDB delta and/or line-update payload to this module's source
	/// mapping so frames and breakpoints after ApplyChanges resolve against the edited sequence
	/// points. Portable PDB delta metadata is parsed when present; otherwise/also line updates in
	/// the textual format <c>token|offset|documentPath|line|column</c> (one per line) are applied.
	/// </summary>
	public void ApplyDelta(byte[]? pdbDelta, byte[]? lineUpdates)
	{
		bool changed = false;
		if (pdbDelta is { Length: > 0 })
		{
			try
			{
				using var provider = MetadataReaderProvider.FromPortablePdbImage(System.Collections.Immutable.ImmutableArray.Create(pdbDelta));
				var pdb = provider.GetMetadataReader();
				foreach (var handle in pdb.MethodDebugInformation)
				{
					int token = MetadataTokens.GetToken(handle.ToDefinitionHandle());
					var info = pdb.GetMethodDebugInformation(handle);
					var points = new List<SequencePoint>();
					foreach (var sp in info.GetSequencePoints())
					{
						if (sp.IsHidden)
							continue;
						var document = pdb.GetDocument(sp.Document);
						string docPath = NormalizeDocumentPath(pdb.GetString(document.Name), _moduleDirectory);
						if (string.IsNullOrWhiteSpace(docPath))
							continue;
						points.Add(new SequencePoint(sp.Offset, docPath, sp.StartLine, sp.StartColumn));
					}
					if (points.Count == 0)
						continue;
					ReplaceMethodPoints(token, points);
					changed = true;
				}
			}
			catch (BadImageFormatException)
			{
				// Delta PDBs in some Roslyn versions use the incremental EnC PDB layout; line updates
				// (or the existing mapping) remain available below.
			}
			catch (InvalidOperationException)
			{
			}
		}
		if (lineUpdates is { Length: > 0 })
		{
			foreach (var update in DebuggerEnCLineUpdateParser.Parse(lineUpdates, _moduleDirectory))
			{
				string docPath = NormalizeDocumentPath(update.DocumentPath, _moduleDirectory);
				AddOrUpdatePoint(update.MethodToken, new SequencePoint(update.Offset, docPath, update.Line, update.Column));
				changed = true;
			}
		}
		if (changed)
			HasSymbols = true;
	}

	private void ReplaceMethodPoints(int token, List<SequencePoint> points)
	{
		RemoveMethodPoints(token);
		foreach (var point in points)
			AddPoint(token, point);
	}

	private void AddOrUpdatePoint(int token, SequencePoint point)
	{
		if (!_byMethod.TryGetValue(token, out var list))
		{
			AddPoint(token, point);
			return;
		}
		int index = list.FindIndex(p => p.Offset == point.Offset);
		if (index < 0)
		{
			AddPoint(token, point);
			return;
		}
		var old = list[index];
		list[index] = point;
		RemoveDocumentPoint(old, token);
		AddDocumentPoint(token, point);
	}

	private void RemoveMethodPoints(int token)
	{
		if (!_byMethod.TryGetValue(token, out var oldPoints))
			return;
		foreach (var old in oldPoints)
			RemoveDocumentPoint(old, token);
		_byMethod.Remove(token);
	}

	private void RemoveDocumentPoint(SequencePoint point, int token)
	{
		if (_byDocument.TryGetValue(point.DocumentPath, out var docList))
			docList.RemoveAll(e => e.MethodToken == token && e.Point.Offset == point.Offset && e.Point.Line == point.Line);
		string fileName = Path.GetFileName(point.DocumentPath);
		if (!string.IsNullOrEmpty(fileName) && _byFileName.TryGetValue(fileName, out var fileList))
			fileList.RemoveAll(e => e.MethodToken == token && e.Point.Offset == point.Offset && e.Point.Line == point.Line);
	}

	private void AddDocumentPoint(int token, SequencePoint point)
	{
		if (!_byDocument.TryGetValue(point.DocumentPath, out var docList))
		{
			docList = new List<(int, SequencePoint)>();
			_byDocument[point.DocumentPath] = docList;
		}
		docList.Add((token, point));
		string fileName = Path.GetFileName(point.DocumentPath);
		if (!string.IsNullOrEmpty(fileName))
		{
			if (!_byFileName.TryGetValue(fileName, out var fileList))
			{
				fileList = new List<(int, SequencePoint)>();
				_byFileName[fileName] = fileList;
			}
			fileList.Add((token, point));
		}
	}

	public IReadOnlyList<(int MethodToken, int Offset)> FindLineOffsets(string filePath, int line)
	{
		string normalized = NormalizePath(filePath);
		List<(int MethodToken, SequencePoint Point)>? list = null;
		if (!_byDocument.TryGetValue(normalized, out list))
		{
			// Source paths in PDBs can differ from the path the user opened (different drive/case/symlink);
			// fall back to matching by file name.
			_byFileName.TryGetValue(Path.GetFileName(filePath), out list);
		}
		if (list is null)
			return Array.Empty<(int, int)>();
		var results = new List<(int MethodToken, int Offset)>();
		var seen = new HashSet<(int, int)>();
		foreach (var entry in list)
		{
			if (entry.Point.Line != line)
				continue;
			if (seen.Add((entry.MethodToken, entry.Point.Offset)))
				results.Add((entry.MethodToken, entry.Point.Offset));
		}
		return results;
	}

	public IReadOnlyList<(int MethodToken, int Offset, string DocumentPath, int Line)> FindAllLineOffsets(string filePath, int line)
	{
		string normalized = NormalizePath(filePath);
		if (!_byDocument.TryGetValue(normalized, out var list))
			_byFileName.TryGetValue(Path.GetFileName(filePath), out list);
		if (list is null)
			return Array.Empty<(int, int, string, int)>();
		return list.Where(e => e.Point.Line == line)
			.Select(e => (e.MethodToken, e.Point.Offset, e.Point.DocumentPath, e.Point.Line))
			.ToList();
	}

	public bool TryGetSourceLocation(int methodToken, int ilOffset, out string documentPath, out int line, out int column)
	{
		documentPath = "";
		line = 0;
		column = 0;
		if (!_byMethod.TryGetValue(methodToken, out var points) || points.Count == 0)
			return false;
		SequencePoint best = default;
		int bestOffset = int.MinValue;
		foreach (var point in points)
		{
			if (point.Offset <= ilOffset && point.Offset >= bestOffset)
			{
				best = point;
				bestOffset = point.Offset;
			}
		}
		if (bestOffset == int.MinValue)
		{
			// Before the first sequence point: use the first point.
			best = points.OrderBy(p => p.Offset).First();
		}
		documentPath = best.DocumentPath;
		line = best.Line;
		column = best.Column;
		return true;
	}

	public string? GetLocalName(int methodToken, int ilOffset, int index)
	{
		if (_scopesByMethod.TryGetValue(methodToken, out var scopes))
		{
			LocalScope? match = null;
			foreach (var scope in scopes)
			{
				if (ilOffset >= scope.StartOffset && ilOffset <= scope.EndOffset)
				{
					if (scope.Names.ContainsKey(index))
						return scope.Names[index];
					match ??= scope;
				}
			}
		}
		return null;
	}

	[DllImport("ole32.dll")]
	private static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

	public static string NormalizePath(string path)
	{
		if (string.IsNullOrWhiteSpace(path))
			return "";
		try
		{
			return Path.GetFullPath(path).Replace('/', '\\').TrimEnd('\\');
		}
		catch
		{
			return path.Replace('/', '\\').TrimEnd('\\');
		}
	}

	public static string NormalizeDocumentPath(string documentPath, string moduleDirectory)
	{
		if (string.IsNullOrWhiteSpace(documentPath))
			return "";
		string path = documentPath;
		if (!Path.IsPathRooted(path) && !string.IsNullOrEmpty(moduleDirectory))
		{
			try { path = Path.GetFullPath(Path.Combine(moduleDirectory, path)); } catch { }
		}
		return NormalizePath(path);
	}
}
#endif
