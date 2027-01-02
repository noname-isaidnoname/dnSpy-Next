using System.Diagnostics;
using DnSpy.App.Services;
using DnSpy.Core;
using DnSpy.Core.Text;

namespace DnSpy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    /// <summary>Opens text produced by a classic extension tree node or decompiler.</summary>
    public async Task<CodeDocumentViewModel> OpenLegacyTextAsync(LoadedAssembly assembly, AssemblyTreeNode? node, string title, string text, string keyPrefix, string iconHint = "Document")
    {
        var key = $"{assembly.Id}|legacy|{keyPrefix}";
        if (_documentKeys.TryGetValue(key, out var existing))
        {
            ActivateDocument(existing);
            return existing;
        }
        var highlighted = await Task.Run(() => HighlightedDocument.Create(text, CodeLanguage.Text));
        var doc = new CodeDocumentViewModel(
            assembly, node, node?.Token ?? 0, CodeDocumentKind.Resource, title, iconHint, highlighted, TimeSpan.Zero,
            toolTip: title);
        AddDocument(doc, key);
        ActivateDocument(doc);
        StatusMessage = string.Format(Localization.T("Opened {0}"), title);
        return doc;
    }

    public async Task OpenLegacyDecompiledAsync(LegacyDecompilerDescriptor descriptor, LoadedAssembly assembly, AssemblyTreeNode? node)
    {
        SetBusy(true, string.Format(Localization.T("Decompiling with {0}…"), descriptor.Name));
        try
        {
            var text = await Task.Run(() => descriptor.Decompile(assembly, node));
            var targetName = node?.Name ?? assembly.Name;
            var ext = string.IsNullOrWhiteSpace(descriptor.GenericName) ? "txt" : descriptor.GenericName.ToLowerInvariant().Replace(' ', '_');
            var title = targetName + " (" + descriptor.Name + ")." + ext;
            var doc = await OpenLegacyTextAsync(assembly, node, title, text, "decompiler|" + descriptor.UniqueGuid + "|" + (node?.Key ?? "assembly"), "Document");
            Output.Add(string.Format(Localization.T("Decompiled {0} with classic decompiler {1}."), targetName, descriptor.Name), OutputLevel.Info, "Extensions");
        }
        catch (Exception ex)
        {
            Output.Add(string.Format(Localization.T("Classic decompiler '{0}' failed: {1}"), descriptor.Name, ex.Message), OutputLevel.Error, "Extensions");
            StatusMessage = string.Format(Localization.T("Classic decompiler failed: {0}"), ex.Message);
        }
        finally
        {
            SetBusy(false, "");
        }
    }

    public async Task OpenLegacyTreeNodeAsync(AssemblyTreeNode node, IExtensionTreeNodeContent content, bool newTab)
    {
        try { content.Activate(); } catch { }
        var text = content.GetDocumentText();
        if (string.IsNullOrWhiteSpace(text))
        {
            StatusMessage = node.Detail ?? node.DisplayName;
            return;
        }
        var title = string.IsNullOrWhiteSpace(content.DocumentTitle) ? node.DisplayName : content.DocumentTitle;
        await OpenLegacyTextAsync(node.Assembly, node, title, text!, "tree|" + node.Key, "Document");
    }
}
