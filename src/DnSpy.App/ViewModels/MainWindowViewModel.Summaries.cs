using System.Text;
using dnlib.DotNet;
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
        SetBusy(true, $"Reading {node.DisplayName}…");
        try
        {
            var text = await Task.Run(() => BuildNodeSummary(assembly, node));
            var highlighted = await Task.Run(() => HighlightedDocument.Create(text, CodeLanguage.Text));
            var title = SummaryTitle(node, assembly);
            var doc = new CodeDocumentViewModel(
                assembly, node, 0, CodeDocumentKind.Resource, title, "TextFile", highlighted,
                TimeSpan.Zero, toolTip: $"Summary — {node.DisplayName}");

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
            StatusMessage = $"Opened {node.DisplayName} summary";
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
                sb.AppendLine($"Assembly: {assembly.Name}");
                sb.AppendLine($"Full Name: {assembly.FullAssemblyName}");
                sb.AppendLine($"Path: {assembly.Path}");
                sb.AppendLine($"Version: {assembly.Version}");
                sb.AppendLine($"Runtime: {assembly.RuntimeVersion}");
                sb.AppendLine($"Architecture: {assembly.Architecture}");
                sb.AppendLine($"Kind: {assembly.ModuleKind}");
                sb.AppendLine($"MVID: {assembly.Mvid}");
                if (!string.IsNullOrEmpty(assembly.EntryPointDisplay))
                    sb.AppendLine($"Entry Point: {assembly.EntryPointDisplay}");
                var types = assembly.AllTypeDefs;
                sb.AppendLine($"Types: {types.Count}");
                sb.AppendLine();
                sb.AppendLine("Types:");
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
                sb.AppendLine($"Namespace: {(ns.Length == 0 ? "{ }" : ns)}");
                sb.AppendLine($"Assembly: {assembly.DisplayName}");
                sb.AppendLine($"Module: {assembly.ModuleName}");
                sb.AppendLine();
                sb.AppendLine("Types:");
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
                sb.AppendLine($"Module: {assembly.ModuleName}");
                sb.AppendLine($"File: {assembly.FileName}");
                sb.AppendLine($"Assembly: {assembly.FullAssemblyName}");
                sb.AppendLine($"Runtime: {assembly.RuntimeVersion}");
                sb.AppendLine($"Architecture: {assembly.Architecture}");
                sb.AppendLine($"MVID: {assembly.Mvid}");
                var types = assembly.AllTypeDefs;
                sb.AppendLine($"Types: {types.Count}");
                sb.AppendLine($"Type References: {SafeCount(() => assembly.Module.GetTypeRefs().Count())}");
                sb.AppendLine($"Assembly References: {SafeCount(() => assembly.Module.GetAssemblyRefs().Count())}");
                sb.AppendLine($"Resources: {SafeCount(() => assembly.Module.Resources.Count)}");
                break;
            }
            case AssemblyNodeKind.Folder when node.Category == AssemblyNodeCategory.Pe:
            {
                sb.AppendLine($"PE: {assembly.FileName}");
                sb.AppendLine($"Module: {assembly.ModuleName}");
                sb.AppendLine($"Architecture: {assembly.Architecture}");
                sb.AppendLine($"Runtime: {assembly.RuntimeVersion}");
                if (!string.IsNullOrWhiteSpace(node.Detail))
                    sb.AppendLine(node.Detail);
                break;
            }
            case AssemblyNodeKind.Folder when node.Category == AssemblyNodeCategory.TypeReferences:
            {
                sb.AppendLine($"Type References — {assembly.DisplayName}");
                sb.AppendLine();
                sb.AppendLine("Scopes:");
                foreach (var child in node.GetChildren().OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase))
                    sb.AppendLine($"  {child.Name} ({SafeCount(() => child.GetChildren().Count)} types)");
                break;
            }
            case AssemblyNodeKind.Folder when string.Equals(node.Name, "References", StringComparison.Ordinal):
            {
                sb.AppendLine($"Assembly References — {assembly.DisplayName}");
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
                    sb.AppendLine("(empty)");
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
