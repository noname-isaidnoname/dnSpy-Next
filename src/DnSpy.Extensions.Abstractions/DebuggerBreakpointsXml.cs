// XML breakpoint import/export matching the baseline dnSpy settings XML format.
// GPLv3 — adapted from dnSpy Breakpoints/Code/BreakpointsSerializer.cs and
// Breakpoints/Modules/BreakpointsSerializer.cs (GPLv3) while keeping file/line breakpoint
// details that the DAP adapter uses.

using System.Globalization;
using System.Xml.Linq;

namespace DnSpy.Extensions;

/// <summary>Result of importing a breakpoint XML document.</summary>
public sealed class DebugBreakpointImportResult
{
	public List<SavedDebugBreakpoint> CodeBreakpoints { get; } = new();
	public List<SavedDebuggerModuleBreakpoint> ModuleBreakpoints { get; } = new();
	public List<string> Errors { get; } = new();
	public int ImportedCount => CodeBreakpoints.Count + ModuleBreakpoints.Count;
	public bool Success => Errors.Count == 0 || ImportedCount > 0;
}

/// <summary>
/// Serializes and deserializes code and module breakpoints using the baseline dnSpy XML
/// <c>&lt;settings&gt;&lt;section _="GUID"&gt;</c> format. Both baseline token/offset locations and
/// dnSpy Next file/line/function locations are supported on import; extra FilePath/Line attributes
/// are written for lossless round-tripping of DAP breakpoints.
/// </summary>
public static class DebugBreakpointXml
{
	public const string CodeSectionGuid = "FBC6039C-8A7A-49DC-9C32-52C1B73DE0A3";
	public const string ModuleSectionGuid = "A7C5956E-593B-4B04-A237-F837CF17E44E";
	public const string DotNetCodeLocationType = "DotNet";
	public const string SettingsRootName = "settings";
	public const string SectionName = "section";
	public const string SectionAttributeName = "_";

	public static string SerializeCodeBreakpoints(IEnumerable<SavedDebugBreakpoint> breakpoints)
	{
		var root = new XElement(SettingsRootName);
		var section = new XElement(SectionName, new XAttribute(SectionAttributeName, CodeSectionGuid));
		root.Add(section);
		foreach (var bp in breakpoints ?? Array.Empty<SavedDebugBreakpoint>())
		{
			if (bp is null)
				continue;
			var bpSect = new XElement(SectionName, new XAttribute(SectionAttributeName, "Breakpoint"));
			bpSect.SetAttributeValue("IsEnabled", bp.Enabled);
			if (!string.IsNullOrWhiteSpace(bp.FilePath))
				bpSect.SetAttributeValue("FilePath", bp.FilePath);
			if (bp.Line > 0)
				bpSect.SetAttributeValue("Line", bp.Line);
			if (!string.IsNullOrWhiteSpace(bp.FunctionName))
				bpSect.SetAttributeValue("FunctionName", bp.FunctionName);
			if (!string.IsNullOrWhiteSpace(bp.Labels))
				bpSect.SetAttributeValue("Labels", bp.Labels);
			if (!string.IsNullOrWhiteSpace(bp.Filter))
				bpSect.SetAttributeValue("Filter", bp.Filter);
			if (bp.ConditionKind != 0)
				bpSect.SetAttributeValue("ConditionKind", bp.ConditionKind);
			bpSect.SetAttributeValue("ContinueOnHit", bp.ContinueOnHit);

			// Baseline BPL section (always present so baseline dnSpy can import the file).
			var bpl = new XElement(SectionName, new XAttribute(SectionAttributeName, "BPL"));
			bpl.SetAttributeValue("__BPT", DotNetCodeLocationType);
			if (!string.IsNullOrWhiteSpace(bp.FilePath))
			{
				bpl.SetAttributeValue("FilePath", bp.FilePath);
				bpl.SetAttributeValue("Line", bp.Line);
			}
			if (!string.IsNullOrWhiteSpace(bp.FunctionName))
				bpl.SetAttributeValue("FunctionName", bp.FunctionName);
			bpl.SetAttributeValue("Token", 0u);
			bpl.SetAttributeValue("Offset", 0u);
			bpl.SetAttributeValue("AssemblyFullName", "");
			bpl.SetAttributeValue("ModuleName", "");
			bpl.SetAttributeValue("ModuleNameOnly", false);
			bpSect.Add(bpl);

			if (!string.IsNullOrWhiteSpace(bp.Condition))
			{
				var condition = new XElement(SectionName, new XAttribute(SectionAttributeName, "Condition"));
				condition.SetAttributeValue("Kind", bp.ConditionKind == 1 ? "WhenChanged" : "IsTrue");
				condition.SetAttributeValue("Condition", bp.Condition);
				bpSect.Add(condition);
			}
			if (DapHitCount.TryParse(bp.HitCondition, out var hitKind, out int hitCount))
			{
				var hit = new XElement(SectionName, new XAttribute(SectionAttributeName, "HitCount"));
				hit.SetAttributeValue("Kind", hitKind switch
				{
					DapHitCountKind.MultipleOf => "MultipleOf",
					DapHitCountKind.GreaterOrEqual => "GreaterThanOrEquals",
					_ => "Equals",
				});
				hit.SetAttributeValue("Count", hitCount);
				bpSect.Add(hit);
			}
			else if (!string.IsNullOrWhiteSpace(bp.HitCondition))
			{
				bpSect.SetAttributeValue("HitCondition", bp.HitCondition);
			}
			if (!string.IsNullOrWhiteSpace(bp.Filter))
			{
				var filter = new XElement(SectionName, new XAttribute(SectionAttributeName, "Filter"));
				filter.SetAttributeValue("Filter", bp.Filter);
				bpSect.Add(filter);
			}
			if (!string.IsNullOrWhiteSpace(bp.LogMessage))
			{
				var trace = new XElement(SectionName, new XAttribute(SectionAttributeName, "Trace"));
				trace.SetAttributeValue("Message", bp.LogMessage);
				trace.SetAttributeValue("Continue", bp.ContinueOnHit);
				bpSect.Add(trace);
			}
			section.Add(bpSect);
		}
		return new XDocument(root).ToString(SaveOptions.None);
	}

	public static string SerializeModuleBreakpoints(IEnumerable<SavedDebuggerModuleBreakpoint> breakpoints)
	{
		var root = new XElement(SettingsRootName);
		var section = new XElement(SectionName, new XAttribute(SectionAttributeName, ModuleSectionGuid));
		root.Add(section);
		foreach (var bp in breakpoints ?? Array.Empty<SavedDebuggerModuleBreakpoint>())
		{
			if (bp is null)
				continue;
			var bpSect = new XElement(SectionName, new XAttribute(SectionAttributeName, "Breakpoint"));
			bpSect.SetAttributeValue("IsEnabled", bp.Enabled);
			if (!string.IsNullOrEmpty(bp.NamePattern))
				bpSect.SetAttributeValue("ModuleName", bp.NamePattern);
			if (!string.IsNullOrEmpty(bp.PathPattern))
				bpSect.SetAttributeValue("PathPattern", bp.PathPattern);
			if (bp.IsDynamic is not null)
				bpSect.SetAttributeValue("IsDynamic", bp.IsDynamic.Value);
			if (bp.IsInMemory is not null)
				bpSect.SetAttributeValue("IsInMemory", bp.IsInMemory.Value);
			if (bp.IsLoaded is not null)
				bpSect.SetAttributeValue("IsLoaded", bp.IsLoaded.Value);
			if (bp.ModuleLoadOrder is not null)
				bpSect.SetAttributeValue("LoadOrder", bp.ModuleLoadOrder.Value);
			if (bp.Order != 0)
				bpSect.SetAttributeValue("Order", bp.Order);
			if (bp.Kind != 0)
				bpSect.SetAttributeValue("Kind", bp.Kind);
			if (!string.IsNullOrEmpty(bp.FunctionName))
				bpSect.SetAttributeValue("FunctionName", bp.FunctionName);
			if (!string.IsNullOrEmpty(bp.AppDomainName))
				bpSect.SetAttributeValue("AppDomainName", bp.AppDomainName);
			if (!string.IsNullOrEmpty(bp.ProcessName))
				bpSect.SetAttributeValue("ProcessName", bp.ProcessName);
			section.Add(bpSect);
		}
		return new XDocument(root).ToString(SaveOptions.None);
	}

	public static string Serialize(IEnumerable<SavedDebugBreakpoint> codeBreakpoints, IEnumerable<SavedDebuggerModuleBreakpoint> moduleBreakpoints)
	{
		var root = new XElement(SettingsRootName);
		AppendCodeSection(root, codeBreakpoints);
		AppendModuleSection(root, moduleBreakpoints);
		return new XDocument(root).ToString(SaveOptions.None);
	}

	private static void AppendCodeSection(XElement root, IEnumerable<SavedDebugBreakpoint> breakpoints)
	{
		var section = new XElement(SectionName, new XAttribute(SectionAttributeName, CodeSectionGuid));
		foreach (var bp in breakpoints ?? Array.Empty<SavedDebugBreakpoint>())
		{
			if (bp is null)
				continue;
			var bpSect = new XElement(SectionName, new XAttribute(SectionAttributeName, "Breakpoint"));
			bpSect.SetAttributeValue("IsEnabled", bp.Enabled);
			if (!string.IsNullOrWhiteSpace(bp.FilePath))
				bpSect.SetAttributeValue("FilePath", bp.FilePath);
			if (bp.Line > 0)
				bpSect.SetAttributeValue("Line", bp.Line);
			if (!string.IsNullOrWhiteSpace(bp.FunctionName))
				bpSect.SetAttributeValue("FunctionName", bp.FunctionName);
			if (!string.IsNullOrWhiteSpace(bp.Labels))
				bpSect.SetAttributeValue("Labels", bp.Labels);
			if (!string.IsNullOrWhiteSpace(bp.Filter))
				bpSect.SetAttributeValue("Filter", bp.Filter);
			if (bp.ConditionKind != 0)
				bpSect.SetAttributeValue("ConditionKind", bp.ConditionKind);
			bpSect.SetAttributeValue("ContinueOnHit", bp.ContinueOnHit);
			var bpl = new XElement(SectionName, new XAttribute(SectionAttributeName, "BPL"));
			bpl.SetAttributeValue("__BPT", DotNetCodeLocationType);
			if (!string.IsNullOrWhiteSpace(bp.FilePath))
			{
				bpl.SetAttributeValue("FilePath", bp.FilePath);
				bpl.SetAttributeValue("Line", bp.Line);
			}
			if (!string.IsNullOrWhiteSpace(bp.FunctionName))
				bpl.SetAttributeValue("FunctionName", bp.FunctionName);
			bpl.SetAttributeValue("Token", 0u);
			bpl.SetAttributeValue("Offset", 0u);
			bpl.SetAttributeValue("AssemblyFullName", "");
			bpl.SetAttributeValue("ModuleName", "");
			bpl.SetAttributeValue("ModuleNameOnly", false);
			bpSect.Add(bpl);
			if (!string.IsNullOrWhiteSpace(bp.Condition))
			{
				var condition = new XElement(SectionName, new XAttribute(SectionAttributeName, "Condition"));
				condition.SetAttributeValue("Kind", bp.ConditionKind == 1 ? "WhenChanged" : "IsTrue");
				condition.SetAttributeValue("Condition", bp.Condition);
				bpSect.Add(condition);
			}
			if (DapHitCount.TryParse(bp.HitCondition, out var hitKind, out int hitCount))
			{
				var hit = new XElement(SectionName, new XAttribute(SectionAttributeName, "HitCount"));
				hit.SetAttributeValue("Kind", hitKind switch
				{
					DapHitCountKind.MultipleOf => "MultipleOf",
					DapHitCountKind.GreaterOrEqual => "GreaterThanOrEquals",
					_ => "Equals",
				});
				hit.SetAttributeValue("Count", hitCount);
				bpSect.Add(hit);
			}
			else if (!string.IsNullOrWhiteSpace(bp.HitCondition))
			{
				bpSect.SetAttributeValue("HitCondition", bp.HitCondition);
			}
			if (!string.IsNullOrWhiteSpace(bp.Filter))
			{
				var filter = new XElement(SectionName, new XAttribute(SectionAttributeName, "Filter"));
				filter.SetAttributeValue("Filter", bp.Filter);
				bpSect.Add(filter);
			}
			if (!string.IsNullOrWhiteSpace(bp.LogMessage))
			{
				var trace = new XElement(SectionName, new XAttribute(SectionAttributeName, "Trace"));
				trace.SetAttributeValue("Message", bp.LogMessage);
				trace.SetAttributeValue("Continue", bp.ContinueOnHit);
				bpSect.Add(trace);
			}
			section.Add(bpSect);
		}
		root.Add(section);
	}

	private static void AppendModuleSection(XElement root, IEnumerable<SavedDebuggerModuleBreakpoint> breakpoints)
	{
		var section = new XElement(SectionName, new XAttribute(SectionAttributeName, ModuleSectionGuid));
		foreach (var bp in breakpoints ?? Array.Empty<SavedDebuggerModuleBreakpoint>())
		{
			if (bp is null)
				continue;
			var bpSect = new XElement(SectionName, new XAttribute(SectionAttributeName, "Breakpoint"));
			bpSect.SetAttributeValue("IsEnabled", bp.Enabled);
			if (!string.IsNullOrEmpty(bp.NamePattern))
				bpSect.SetAttributeValue("ModuleName", bp.NamePattern);
			if (!string.IsNullOrEmpty(bp.PathPattern))
				bpSect.SetAttributeValue("PathPattern", bp.PathPattern);
			if (bp.IsDynamic is not null)
				bpSect.SetAttributeValue("IsDynamic", bp.IsDynamic.Value);
			if (bp.IsInMemory is not null)
				bpSect.SetAttributeValue("IsInMemory", bp.IsInMemory.Value);
			if (bp.IsLoaded is not null)
				bpSect.SetAttributeValue("IsLoaded", bp.IsLoaded.Value);
			if (bp.ModuleLoadOrder is not null)
				bpSect.SetAttributeValue("LoadOrder", bp.ModuleLoadOrder.Value);
			if (bp.Order != 0)
				bpSect.SetAttributeValue("Order", bp.Order);
			if (bp.Kind != 0)
				bpSect.SetAttributeValue("Kind", bp.Kind);
			if (!string.IsNullOrEmpty(bp.FunctionName))
				bpSect.SetAttributeValue("FunctionName", bp.FunctionName);
			if (!string.IsNullOrEmpty(bp.AppDomainName))
				bpSect.SetAttributeValue("AppDomainName", bp.AppDomainName);
			if (!string.IsNullOrEmpty(bp.ProcessName))
				bpSect.SetAttributeValue("ProcessName", bp.ProcessName);
			section.Add(bpSect);
		}
		root.Add(section);
	}

	/// <summary>
	/// Deserializes baseline/settings XML. <paramref name="legacyLocationResolver"/> resolves a
	/// baseline <c>BPL</c> token/offset location (and optional module name) to a source-file
	/// breakpoint when the XML has no FilePath/Line.
	/// </summary>
	public static DebugBreakpointImportResult Deserialize(
		string xml,
		Func<string?, string?, uint, uint, SavedDebugBreakpoint?>? legacyLocationResolver = null)
	{
		var result = new DebugBreakpointImportResult();
		if (string.IsNullOrWhiteSpace(xml))
		{
			result.Errors.Add("The breakpoint file is empty.");
			return result;
		}
		XDocument doc;
		try
		{
			doc = XDocument.Parse(xml, LoadOptions.None);
		}
		catch (Exception ex)
		{
			result.Errors.Add("Invalid XML: " + ex.Message);
			return result;
		}
		var root = doc.Root;
		if (root is null)
		{
			result.Errors.Add("Invalid XML: missing root element.");
			return result;
		}
		if (!string.Equals(root.Name.LocalName, SettingsRootName, StringComparison.Ordinal))
		{
			result.Errors.Add("Unsupported breakpoint XML root element.");
			return result;
		}
		foreach (var section in root.Elements(SectionName))
		{
			string guid = Unescape(section.Attribute(SectionAttributeName)?.Value ?? "");
			if (string.Equals(guid, CodeSectionGuid, StringComparison.OrdinalIgnoreCase))
				ReadCodeSection(section, result, legacyLocationResolver);
			else if (string.Equals(guid, ModuleSectionGuid, StringComparison.OrdinalIgnoreCase))
				ReadModuleSection(section, result);
		}
		if (result.ImportedCount == 0 && result.Errors.Count == 0)
			result.Errors.Add("The XML file contains no breakpoints.");
		return result;
	}

	private static void ReadCodeSection(XElement section, DebugBreakpointImportResult result,
		Func<string?, string?, uint, uint, SavedDebugBreakpoint?>? legacyLocationResolver)
	{
		foreach (var bpSect in section.Elements(SectionName))
		{
			if (!string.Equals(bpSect.Attribute(SectionAttributeName)?.Value, "Breakpoint", StringComparison.Ordinal))
				continue;
			bool enabled = ParseBool(bpSect.Attribute("IsEnabled")?.Value, defaultValue: true);
			var bpl = FindChild(bpSect, "BPL");
			string? filePath = bpl?.Attribute("FilePath")?.Value ?? bpSect.Attribute("FilePath")?.Value;
			int line = ParseInt(bpl?.Attribute("Line")?.Value ?? bpSect.Attribute("Line")?.Value, 0);
			string? functionName = bpl?.Attribute("FunctionName")?.Value ?? bpSect.Attribute("FunctionName")?.Value;
			if (string.IsNullOrWhiteSpace(filePath) && string.IsNullOrWhiteSpace(functionName) && bpl is not null)
			{
				uint token = ParseUInt(bpl.Attribute("Token")?.Value, 0);
				uint offset = ParseUInt(bpl.Attribute("Offset")?.Value, 0);
				string? moduleName = bpl.Attribute("ModuleName")?.Value;
				var resolved = legacyLocationResolver?.Invoke(moduleName, bpl.Attribute("AssemblyFullName")?.Value, token, offset);
				if (resolved is not null)
				{
					filePath = resolved.FilePath;
					line = resolved.Line;
					functionName = resolved.FunctionName;
				}
				else if (token != 0 || !string.IsNullOrEmpty(moduleName))
				{
					// Preserve token/offset metadata in the function name area so it is not silently lost.
					functionName = string.IsNullOrEmpty(moduleName) ? null : moduleName + "!0x" + token.ToString("X8", CultureInfo.InvariantCulture);
				}
			}
			if (string.IsNullOrWhiteSpace(filePath) && string.IsNullOrWhiteSpace(functionName))
			{
				result.Errors.Add("Skipped a code breakpoint without a source location or function name.");
				continue;
			}
			var saved = new SavedDebugBreakpoint
			{
				FilePath = filePath ?? "",
				Line = Math.Max(0, line),
				FunctionName = string.IsNullOrWhiteSpace(functionName) ? null : functionName,
				Enabled = enabled,
				Labels = bpSect.Attribute("Labels")?.Value ?? FindChild(bpSect, "Labels")?.Attribute("Labels")?.Value,
			};
			var condition = FindChild(bpSect, "Condition");
			if (condition is not null)
			{
				saved.Condition = condition.Attribute("Condition")?.Value ?? bpSect.Attribute("Condition")?.Value;
				string kind = condition.Attribute("Kind")?.Value ?? "";
				saved.ConditionKind = string.Equals(kind, "WhenChanged", StringComparison.OrdinalIgnoreCase) ||
					string.Equals(kind, "1", StringComparison.Ordinal) ? 1 : 0;
			}
			else if (!string.IsNullOrWhiteSpace(bpSect.Attribute("Condition")?.Value))
			{
				saved.Condition = bpSect.Attribute("Condition")?.Value;
			}
			if (int.TryParse(bpSect.Attribute("ConditionKind")?.Value, out int legacyKind))
				saved.ConditionKind = legacyKind == 1 ? 1 : 0;
			var hit = FindChild(bpSect, "HitCount");
			if (hit is not null)
			{
				string kind = hit.Attribute("Kind")?.Value ?? "Equals";
				int count = ParseInt(hit.Attribute("Count")?.Value, 0);
				if (count > 0)
				{
					var hitKind = string.Equals(kind, "MultipleOf", StringComparison.OrdinalIgnoreCase) ? DapHitCountKind.MultipleOf
						: string.Equals(kind, "GreaterThanOrEquals", StringComparison.OrdinalIgnoreCase) ? DapHitCountKind.GreaterOrEqual
						: DapHitCountKind.Equal;
					saved.HitCondition = DapHitCount.Format(hitKind, count);
				}
			}
			else if (!string.IsNullOrWhiteSpace(bpSect.Attribute("HitCondition")?.Value))
			{
				saved.HitCondition = bpSect.Attribute("HitCondition")?.Value;
			}
			var filter = FindChild(bpSect, "Filter");
			if (filter is not null)
				saved.Filter = filter.Attribute("Filter")?.Value;
			else if (!string.IsNullOrWhiteSpace(bpSect.Attribute("Filter")?.Value))
				saved.Filter = bpSect.Attribute("Filter")?.Value;
			var trace = FindChild(bpSect, "Trace");
			if (trace is not null)
			{
				saved.LogMessage = trace.Attribute("Message")?.Value;
				saved.ContinueOnHit = ParseBool(trace.Attribute("Continue")?.Value, defaultValue: true);
			}
			else if (bpSect.Attribute("ContinueOnHit")?.Value is { } continueText)
			{
				saved.ContinueOnHit = ParseBool(continueText, defaultValue: true);
			}
			result.CodeBreakpoints.Add(saved);
		}
	}

	private static void ReadModuleSection(XElement section, DebugBreakpointImportResult result)
	{
		foreach (var bpSect in section.Elements(SectionName))
		{
			if (!string.Equals(bpSect.Attribute(SectionAttributeName)?.Value, "Breakpoint", StringComparison.Ordinal))
				continue;
			bool? enabled = ParseNullableBool(bpSect.Attribute("IsEnabled")?.Value);
			if (enabled is null)
			{
				result.Errors.Add("Skipped a module breakpoint without IsEnabled.");
				continue;
			}
			var saved = new SavedDebuggerModuleBreakpoint
			{
				Enabled = enabled.Value,
				NamePattern = bpSect.Attribute("ModuleName")?.Value ?? bpSect.Attribute("NamePattern")?.Value ?? "",
				PathPattern = bpSect.Attribute("PathPattern")?.Value,
				IsDynamic = ParseNullableBool(bpSect.Attribute("IsDynamic")?.Value),
				IsInMemory = ParseNullableBool(bpSect.Attribute("IsInMemory")?.Value),
				IsLoaded = ParseNullableBool(bpSect.Attribute("IsLoaded")?.Value),
				ModuleLoadOrder = int.TryParse(bpSect.Attribute("LoadOrder")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int loadOrder) ? loadOrder : null,
				Order = ParseInt(bpSect.Attribute("Order")?.Value, 0),
				Kind = ParseInt(bpSect.Attribute("Kind")?.Value, 0),
				FunctionName = bpSect.Attribute("FunctionName")?.Value,
				AppDomainName = bpSect.Attribute("AppDomainName")?.Value,
				ProcessName = bpSect.Attribute("ProcessName")?.Value,
			};
			if (string.IsNullOrWhiteSpace(saved.NamePattern) && string.IsNullOrWhiteSpace(saved.PathPattern) &&
				saved.IsDynamic is null && saved.IsInMemory is null && saved.IsLoaded is null &&
				string.IsNullOrWhiteSpace(saved.AppDomainName) && string.IsNullOrWhiteSpace(saved.ProcessName) &&
				saved.ModuleLoadOrder is null)
			{
				result.Errors.Add("Skipped a module breakpoint without patterns or filters.");
				continue;
			}
			result.ModuleBreakpoints.Add(saved);
		}
	}

	private static XElement? FindChild(XElement parent, string name) =>
		parent.Elements(SectionName).FirstOrDefault(e => string.Equals(e.Attribute(SectionAttributeName)?.Value, name, StringComparison.Ordinal));

	private static bool ParseBool(string? text, bool defaultValue)
	{
		if (string.IsNullOrWhiteSpace(text))
			return defaultValue;
		return bool.TryParse(text, out bool value) ? value : defaultValue;
	}

	private static bool? ParseNullableBool(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
			return null;
		return bool.TryParse(text, out bool value) ? value : null;
	}

	private static int ParseInt(string? text, int defaultValue) =>
		int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : defaultValue;

	private static uint ParseUInt(string? text, uint defaultValue) =>
		uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out uint value) ? value : defaultValue;

	private static string Unescape(string text) => text
		.Replace("&lt;", "<", StringComparison.Ordinal)
		.Replace("&gt;", ">", StringComparison.Ordinal)
		.Replace("&amp;", "&", StringComparison.Ordinal);
}
