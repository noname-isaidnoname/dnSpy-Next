using DnSpy.App.Controls;
using DnSpy.Core;
using DnSpy.Core.Text;

namespace DnSpy.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    /// <summary>Opens a read-only hex view of the assembly's current in-memory image (or file bytes).</summary>
    public async Task<CodeDocumentViewModel?> OpenHexAsync(LoadedAssembly assembly, bool forceNewTab = false, bool recordHistory = true)
    {
        var key = $"{assembly.Id}|hex";
        if (!forceNewTab && FindOpenDocumentByCanonicalKey(key) is { } existing)
        {
            ActivateDocument(existing);
            return existing;
        }

        var previous = CaptureNavigation();
        int requestGeneration = ++_openGeneration;
        SetBusy(true, $"Reading bytes of {assembly.FileName}…");
        try
        {
            var bytes = await Task.Run(() =>
            {
                var edited = assembly.GetInMemoryModuleBytes();
                return edited ?? File.ReadAllBytes(assembly.Path);
            });
            var title = assembly.FileName + ".hex";
            var hexDocument = HexDocument.FromBytes(bytes, title, assembly.Path);
            var doc = new CodeDocumentViewModel(
                assembly, assembly.Tree, 0, CodeDocumentKind.Hex, title, "ModuleFile",
                HighlightedDocument.Create(string.Empty, CodeLanguage.Text), TimeSpan.Zero,
                toolTip: $"Hex view — {assembly.Path}")
            {
                HexDocument = hexDocument,
            };

            bool isLatest = requestGeneration == _openGeneration;
            if (!forceNewTab && !isLatest)
            {
                hexDocument.Dispose();
                return null;
            }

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
                ActivateDocument(doc);
            StatusMessage = $"Opened hex view for {assembly.FileName} ({bytes.Length:N0} bytes)";
            return doc;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to open hex view: {ex.Message}";
            return null;
        }
        finally
        {
            if (requestGeneration == _openGeneration)
                SetBusy(false, "");
        }
    }
}
