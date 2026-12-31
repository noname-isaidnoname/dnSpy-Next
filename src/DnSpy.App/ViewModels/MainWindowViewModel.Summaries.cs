using System.Text;
using dnlib.DotNet;
using DnSpy.App.Services;
using DnSpy.Core;
using DnSpy.Core.Text;

namespace DnSpy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private async Task<CodeDocumentViewModel?> OpenSummaryAsync(LoadedAssembly assembly, AssemblyTreeNode node, bool forceNewTab = false, bool recordHistory = true)
    {
        var key = SummaryKey(assembly, node);
        if (!forceNewTab && FindOpenDocumentByCanonicalKey(key) is { } existing)
        {
            ActivateDocument(existing);
            return existing;
        }

        var previous = CaptureNavigation();
        int requestGeneration = ++_openGeneration;
        SetBusy(true, string.Format(Localization.T("Reading {0}…"), node.DisplayName));
        try
        {
            var text = await Task.Run(() => BuildNodeSummary(assembly, node));
            var highlighted = await Task.Run(() => HighlightedDocument.Create(text, CodeLanguage.Text));
            var title = SummaryTitle(node, assembly);
            var doc = new CodeDocumentViewModel(
                assembly, node, 0, CodeDocumentKind.Resource, title, "TextFile", highlighted,
                TimeSpan.Zero, toolTip: string.Format(Localization.T("Summary — {0}"), node.DisplayName));

            bool isLatest = requestGeneration == _openGeneration;
            if (!forceNewTab && !isLatest)
                return null;

            int replaceIndex = -1;
            CodeDocumentViewModel? replacedActive = null;
            var targetGroup = ActiveTabGroup;
            if (!forceNewTab && ActiveDocument is { } active && IsReplaceableDocument(active))
            {
                replaceIndex = targetGroup.Documents.IndexOf(active);
                if (replaceIndex >= 0)
                {
                    replacedActive = active;
                    RemoveDocumentFromCollections(active, addToClosed: false, activateNext: false);
                }
                else
                    replaceIndex = -1;
            }

            var uniqueKey = forceNewTab ? key + $"|newtab|{Guid.NewGuid():N}" : key;
            if (replaceIndex >= 0 && replaceIndex <= targetGroup.Documents.Count)
                InsertDocument(doc, uniqueKey, replaceIndex, targetGroup);
            else
                InsertDocument(doc, uniqueKey, targetGroup.Documents.Count, targetGroup);

            SeedHistoryForNewDocument(doc, previous, recordHistory, replacedActive, isLatest);
            if (isLatest)
            {
                Explorer.SelectNodeIfLoaded(node);
                ActivateDocument(doc);
            }
            StatusMessage = string.Format(Localization.T("Opened {0} summary"), node.DisplayName);
            return doc;
        }
        finally
        {
            SetBusy(false, "");
        }
    }

    private static string SummaryKey(LoadedAssembly assembly, AssemblyTreeNode node) =>
        $"{assembly.Id}|summary|{node.Kind}:{node.Category}:{node.FullName ?? node.Name}";

    private static string SummaryTitle(AssemblyTreeNode node, LoadedAssembly assembly) => node.Kind switch
    {
        AssemblyNodeKind.Assembly => assembly.Name + ".txt",
        AssemblyNodeKind.Namespace => (string.IsNullOrEmpty(node.FullName) ? "GlobalNamespace" : node.FullName) + ".txt",
        AssemblyNodeKind.Folder when node.Category == AssemblyNodeCategory.Module => assembly.ModuleName + ".module.txt",
        _ => node.Name + ".txt",
    };

    private static string BuildNodeSummary(LoadedAssembly assembly, AssemblyTreeNode node)
    {
        var sb = new StringBuilder();
        switch (node.Kind)
        {
            case AssemblyNodeKind.Assembly:
            {
                sb.AppendLine(string.Format(Localization.T("Assembly: {0}"), assembly.Name));
                sb.AppendLine(string.Format(Localization.T("Full Name: {0}"), assembly.FullAssemblyName));
                sb.AppendLine(string.Format(Localization.T("Path: {0}"), assembly.Path));
                sb.AppendLine(string.Format(Localization.T("Version: {0}"), assembly.Version));
                sb.AppendLine(string.Format(Localization.T("Runtime: {0}"), assembly.RuntimeVersion));
                sb.AppendLine(string.Format(Localization.T("Architecture: {0}"), assembly.Architecture));
                sb.AppendLine(string.Format(Localization.T("Kind: {0}"), assembly.ModuleKind));
                sb.AppendLine(string.Format(Localization.T("MVID: {0}"), assembly.Mvid));
                if (!string.IsNullOrEmpty(assembly.EntryPointDisplay))
                    sb.AppendLine(string.Format(Localization.T("Entry Point: {0}"), assembly.EntryPointDisplay));
                var types = assembly.AllTypeDefs;
                sb.AppendLine(string.Format(Localization.T("Types: {0}"), types.Count));
                sb.AppendLine();
                sb.AppendLine(Localization.T("Types:"));
                foreach (var type in types.OrderBy(t => t.FullName, StringComparer.OrdinalIgnoreCase))
                {
                    if (type.IsGlobalModuleType)
                        continue;
                    string ns = type.Namespace?.String ?? "";
                    string full = DisplayFormatter.FormatTypeDefFullName(type).Replace('/', '.');
                    sb.AppendLine($"  {(ns.Length > 0 ? ns + "." : "")}{DisplayFormatter.FormatTypeDefName(type)}");
                }
                break;
            }
            case AssemblyNodeKind.Namespace:
            {
                string ns = node.FullName ?? "";
                sb.AppendLine(string.Format(Localization.T("Namespace: {0}"), ns.Length == 0 ? "{ }" : ns));
                sb.AppendLine(string.Format(Localization.T("Assembly: {0}"), assembly.DisplayName));
                sb.AppendLine(string.Format(Localization.T("Module: {0}"), assembly.ModuleName));
                sb.AppendLine();
                sb.AppendLine(Localization.T("Types:"));
                foreach (var type in assembly.AllTypeDefs
                             .Where(t => string.Equals(t.Namespace?.String ?? "", ns, StringComparison.Ordinal) && t.DeclaringType is null)
                             .OrderBy(t => DisplayFormatter.FormatTypeDefName(t), StringComparer.OrdinalIgnoreCase))
                {
                    sb.AppendLine($"  {DisplayFormatter.FormatTypeDefName(type)}");
                }
                break;
            }
            case AssemblyNodeKind.Folder when node.Category == AssemblyNodeCategory.Module:
            {
                sb.AppendLine(string.Format(Localization.T("Module: {0}"), assembly.ModuleName));
                sb.AppendLine(string.Format(Localization.T("File: {0}"), assembly.FileName));
                sb.AppendLine(string.Format(Localization.T("Assembly: {0}"), assembly.FullAssemblyName));
                sb.AppendLine(string.Format(Localization.T("Runtime: {0}"), assembly.RuntimeVersion));
                sb.AppendLine(string.Format(Localization.T("Architecture: {0}"), assembly.Architecture));
                sb.AppendLine(string.Format(Localization.T("MVID: {0}"), assembly.Mvid));
                var types = assembly.AllTypeDefs;
                sb.AppendLine(string.Format(Localization.T("Types: {0}"), types.Count));
                sb.AppendLine(string.Format(Localization.T("Type References: {0}"), SafeCount(() => assembly.Module.GetTypeRefs().Count())));
                sb.AppendLine(string.Format(Localization.T("Assembly References: {0}"), SafeCount(() => assembly.Module.GetAssemblyRefs().Count())));
                sb.AppendLine(string.Format(Localization.T("Resources: {0}"), SafeCount(() => assembly.Module.Resources.Count)));
                break;
            }
            case AssemblyNodeKind.Folder when node.Category == AssemblyNodeCategory.Pe:
            {
                sb.AppendLine(string.Format(Localization.T("PE: {0}"), assembly.FileName));
                sb.AppendLine(string.Format(Localization.T("Module: {0}"), assembly.ModuleName));
                sb.AppendLine(string.Format(Localization.T("Architecture: {0}"), assembly.Architecture));
                sb.AppendLine(string.Format(Localization.T("Runtime: {0}"), assembly.RuntimeVersion));
                if (!string.IsNullOrWhiteSpace(node.Detail))
                    sb.AppendLine(node.Detail);
                break;
            }
            case AssemblyNodeKind.Folder when node.Category == AssemblyNodeCategory.TypeReferences:
            {
                sb.AppendLine(string.Format(Localization.T("Type References — {0}"), assembly.DisplayName));
                sb.AppendLine();
                sb.AppendLine(Localization.T("Scopes:"));
                foreach (var child in node.GetChildren().OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
                    sb.AppendLine(string.Format(Localization.T("  {0} ({1} types)"), child.Name, SafeCount(() => child.GetChildren().Count)));
                break;
            }
            case AssemblyNodeKind.Folder when string.Equals(node.Name, "References", StringComparison.Ordinal):
            {
                sb.AppendLine(string.Format(Localization.T("Assembly References — {0}"), assembly.DisplayName));
                sb.AppendLine();
                foreach (var child in node.GetChildren().OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
                {
                    sb.AppendLine(child.Detail is { Length: > 0 } detail ? $"  {child.Name}: {detail}" : $"  {child.Name}");
                }
                break;
            }
            case AssemblyNodeKind.Folder:
            {
                sb.AppendLine($"{node.Name} — {assembly.DisplayName}");
                if (!string.IsNullOrWhiteSpace(node.Detail))
                    sb.AppendLine(node.Detail);
                sb.AppendLine();
                var children = node.GetChildren();
                if (children.Count == 0)
                    sb.AppendLine(Localization.T("(empty)"));
                foreach (var child in children.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
                    sb.AppendLine($"  {child.DisplayName}");
                break;
            }
            default:
                sb.AppendLine(node.Detail ?? node.DisplayName);
                break;
        }
        return sb.ToString();
    }

    private static int SafeCount(Func<int> count)
    {
        try { return count(); }
        catch { return 0; }
    }
}
