using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace DnSpy.Extension.Debugger;

/// <summary>
/// Resolves the method token and IL offset for a stack frame source location from a module's
/// portable PDB (sidecar .pdb or embedded portable PDB). Used by tracepoint
/// $CALLERTOKEN / $CALLEROFFSET formatting when the adapter stack frame only gives source line data.
/// </summary>
internal static class TracepointSymbolResolver
{
	public static bool TryResolveFromSource(
		string? modulePath,
		string? sourcePath,
		int sourceLine,
		out int methodToken,
		out int ilOffset)
	{
		methodToken = 0;
		ilOffset = 0;
		if (string.IsNullOrWhiteSpace(modulePath) || string.IsNullOrWhiteSpace(sourcePath) || sourceLine <= 0)
			return false;
		string targetFull = sourcePath!;
		try { targetFull = Path.GetFullPath(sourcePath!); } catch { }
		string targetFile = Path.GetFileName(targetFull);
		MetadataReaderProvider? provider = null;
		try
		{
			string pdbPath = Path.ChangeExtension(modulePath, ".pdb");
			if (File.Exists(pdbPath))
			{
				var pdbStream = new FileStream(pdbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
				provider = MetadataReaderProvider.FromPortablePdbStream(pdbStream);
				return Resolve(provider.GetMetadataReader(), targetFull, targetFile, sourceLine, out methodToken, out ilOffset);
			}
			if (!File.Exists(modulePath))
				return false;
			using var moduleStream = new FileStream(modulePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
			using var peReader = new PEReader(moduleStream);
			foreach (var entry in peReader.ReadDebugDirectory())
			{
				if (entry.Type != DebugDirectoryEntryType.EmbeddedPortablePdb)
					continue;
				provider = peReader.ReadEmbeddedPortablePdbDebugDirectoryData(entry);
				return Resolve(provider.GetMetadataReader(), targetFull, targetFile, sourceLine, out methodToken, out ilOffset);
			}
			return false;
		}
		catch
		{
			return false;
		}
		finally
		{
			try { provider?.Dispose(); } catch { }
		}
	}

	private static bool Resolve(
		MetadataReader reader,
		string targetFullPath,
		string targetFileName,
		int sourceLine,
		out int methodToken,
		out int ilOffset)
	{
		methodToken = 0;
		ilOffset = 0;
		bool foundExact = false;
		int exactOffset = int.MaxValue;
		int exactToken = 0;
		bool foundNear = false;
		int nearLine = -1;
		int nearOffset = 0;
		int nearToken = 0;

		foreach (var handle in reader.MethodDebugInformation)
		{
			MethodDebugInformation info;
			try
			{
				info = reader.GetMethodDebugInformation(handle);
			}
			catch
			{
				continue;
			}
			if (info.SequencePointsBlob.IsNil)
				continue;
			int token = 0x06000000 | MetadataTokens.GetRowNumber(handle);
			foreach (var point in info.GetSequencePoints())
			{
				if (point.IsHidden)
					continue;
				string? documentPath = null;
				try
				{
					if (!point.Document.IsNil)
					{
						var document = reader.GetDocument(point.Document);
						documentPath = reader.GetString(document.Name);
					}
				}
				catch
				{
					documentPath = null;
				}
				if (!DocumentMatches(documentPath, targetFullPath, targetFileName))
					continue;
				if (point.StartLine == sourceLine)
				{
					if (!foundExact || point.Offset < exactOffset)
					{
						foundExact = true;
						exactOffset = point.Offset;
						exactToken = token;
					}
				}
				else if (point.StartLine > 0 && point.StartLine < sourceLine &&
					(!foundNear || point.StartLine > nearLine || (point.StartLine == nearLine && point.Offset > nearOffset)))
				{
					foundNear = true;
					nearLine = point.StartLine;
					nearOffset = point.Offset;
					nearToken = token;
				}
			}
		}
		if (foundExact)
		{
			methodToken = exactToken;
			ilOffset = exactOffset;
			return true;
		}
		if (foundNear)
		{
			methodToken = nearToken;
			ilOffset = nearOffset;
			return true;
		}
		return false;
	}

	private static bool DocumentMatches(string? documentPath, string targetFullPath, string targetFileName)
	{
		if (string.IsNullOrWhiteSpace(documentPath))
			return false;
		string docPath = documentPath!;
		try { docPath = Path.GetFullPath(docPath); } catch { }
		if (string.Equals(docPath, targetFullPath, StringComparison.Ordinal))
			return true;
		string fileName = Path.GetFileName(docPath);
		return fileName.Length > 0 && string.Equals(fileName, targetFileName, StringComparison.Ordinal);
	}
}
