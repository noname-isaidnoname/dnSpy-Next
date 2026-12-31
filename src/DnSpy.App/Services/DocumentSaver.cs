using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Services;

/// <summary>
/// Ports baseline Extensions/dnSpy.AsmEditor/SaveModule/DocumentSaver: prompts Save / Don't Save /
/// Cancel for modified documents/assemblies, and routes Save through the per-kind options
/// dialogs (Save Module, Save Multi-Module, Save Hex options, Save Code).
/// </summary>
public sealed class DocumentSaver
{
    private readonly MainWindowViewModel _vm;

    public DocumentSaver(MainWindowViewModel vm)
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
    }

    private static bool IsDirtyAssembly(LoadedAssembly assembly) => assembly.IsDirty || assembly.HasInMemoryEdits;

    /// <summary>Asks the user whether to save modified documents; returns false on Cancel or failed/cancelled save.</summary>
    public async Task<bool> AskUserToSaveIfModifiedAsync(
        IEnumerable<CodeDocumentViewModel>? documents = null,
        IEnumerable<LoadedAssembly>? assemblies = null)
    {
        var dirtyDocs = (documents ?? Array.Empty<CodeDocumentViewModel>())
            .Where(d => d.IsModified).Distinct().ToList();
        var dirtyAssemblies = (assemblies ?? Array.Empty<LoadedAssembly>())
            .Where(IsDirtyAssembly).Distinct().ToList();
        if (dirtyDocs.Count == 0 && dirtyAssemblies.Count == 0)
            return true;
        var count = dirtyDocs.Count + dirtyAssemblies.Count;
        var message = count == 1
            ? Localization.T("The file hasn't been saved yet. Do you want to save it before continuing?")
            : Localization.T("The files haven't been saved yet. Do you want to save them before continuing?");
        var action = await _vm.Dialogs.AskSaveChangesAsync(Localization.T("Save Changes"), message);
        return action switch
        {
            UnsavedChangesAction.Cancel => false,
            UnsavedChangesAction.DontSave => true,
            UnsavedChangesAction.Save => await SaveAsync(dirtyDocs, dirtyAssemblies),
            _ => false,
        };
    }

    /// <summary>Saves all listed docs and assemblies; returns true only when every item was written.</summary>
    public async Task<bool> SaveAsync(
        IEnumerable<CodeDocumentViewModel>? documents = null,
        IEnumerable<LoadedAssembly>? assemblies = null)
    {
        var docSnapshot = (documents ?? Array.Empty<CodeDocumentViewModel>()).Distinct().ToList();
        var assemblySnapshot = (assemblies ?? Array.Empty<LoadedAssembly>()).Distinct().ToList();
        foreach (var doc in docSnapshot)
        {
            if (!doc.IsModified)
                continue;
            if (!await _vm.SaveCodeDocumentInteractiveAsync(doc))
                return false;
        }
        var remaining = assemblySnapshot
            .Where(a => _vm.Workspace.Assemblies.Contains(a) && IsDirtyAssembly(a))
            .ToList();
        if (remaining.Count > 0)
            return await _vm.SaveAssembliesInteractiveAsync(remaining);
        return true;
    }
}
