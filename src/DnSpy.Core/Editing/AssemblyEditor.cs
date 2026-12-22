using dnlib.DotNet;
using dnlib.DotNet.Writer;

namespace DnSpy.Core;

/// <summary>Outcome of a metadata rename operation.</summary>
public sealed record RenameResult(bool Success, string? Error = null, string? OldName = null, string? NewName = null)
{
    public static RenameResult Ok(string oldName, string newName) => new(true, null, oldName, newName);
    public static RenameResult Fail(string error) => new(false, error);
}

/// <summary>Safe metadata-level rename operations and Save As for loaded assemblies.</summary>
public sealed class AssemblyEditor
{
    public bool CanRename(AssemblyTreeNode node)
    {
        if (node is null)
            return false;
        return node.Kind switch
        {
            AssemblyNodeKind.Type or AssemblyNodeKind.Method or AssemblyNodeKind.Field or
            AssemblyNodeKind.Property or AssemblyNodeKind.Event => node.MetadataObject is not null,
            AssemblyNodeKind.Namespace => GetNamespaceTypes(node).Count > 0,
            _ => false,
        };
    }

    public RenameResult Rename(AssemblyTreeNode node, string newName)
    {
        if (node is null)
            return RenameResult.Fail("No node was selected for rename.");
        if (node.Kind == AssemblyNodeKind.Namespace)
            return RenameNamespace(node, newName);
        if (!CanRename(node))
            return RenameResult.Fail($"{node.Kind} nodes cannot be renamed.");

        var trimmed = (newName ?? "").Trim();
        if (trimmed.Length == 0)
            return RenameResult.Fail("Name cannot be empty.");

        var validationError = ValidateSimpleName(trimmed);
        if (validationError is not null)
            return RenameResult.Fail(validationError);

        return node.Kind switch
        {
            AssemblyNodeKind.Type => RenameType(node, trimmed),
            AssemblyNodeKind.Method => RenameMethod(node, trimmed),
            AssemblyNodeKind.Field => RenameField(node, trimmed),
            AssemblyNodeKind.Property => RenameProperty(node, trimmed),
            AssemblyNodeKind.Event => RenameEvent(node, trimmed),
            _ => RenameResult.Fail($"{node.Kind} nodes cannot be renamed."),
        };
    }

    public RenameResult RenameNamespace(AssemblyTreeNode namespaceNode, string newNamespace)
    {
        if (namespaceNode is null)
            return RenameResult.Fail("No namespace was selected for rename.");
        if (namespaceNode.Kind != AssemblyNodeKind.Namespace)
            return RenameResult.Fail("Only namespace nodes can be renamed with RenameNamespace.");

        var types = GetNamespaceTypes(namespaceNode);
        if (types.Count == 0)
            return RenameResult.Fail("Namespace has no types to rename.");

        var trimmed = (newNamespace ?? "").Trim();
        var validationError = ValidateNamespace(trimmed);
        if (validationError is not null)
            return RenameResult.Fail(validationError);

        var oldName = namespaceNode.FullName ?? namespaceNode.Name;
        foreach (var type in types)
            type.Namespace = trimmed;

        CompleteRename(namespaceNode.Assembly);
        return RenameResult.Ok(oldName, trimmed);
    }

    public void SaveAs(LoadedAssembly assembly, string path)
    {
        if (assembly is null)
            throw new ArgumentNullException(nameof(assembly));
        var fullPath = ValidateSavePath(assembly, path);
        WriteAssembly(assembly, fullPath, options: null);
    }

    /// <summary>
    /// Saves the loaded assembly using real dnlib writer options. Passing null behaves exactly like
    /// <see cref="SaveAs(LoadedAssembly, string)"/> (ModuleWriterOptions with PreserveAll).
    /// </summary>
    public void SaveAs(LoadedAssembly assembly, string path, ModuleSaveOptions? options)
    {
        if (assembly is null)
            throw new ArgumentNullException(nameof(assembly));
        var fullPath = ValidateSavePath(assembly, path);
        WriteAssembly(assembly, fullPath, options);
    }

    private static string ValidateSavePath(LoadedAssembly assembly, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new InvalidOperationException("Save path is required.");

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidOperationException($"Invalid save path '{path}': {ex.Message}", ex);
        }

        if (Directory.Exists(fullPath))
            throw new IOException($"Save path points to an existing directory: {fullPath}");
        return fullPath;
    }

    private static void WriteAssembly(LoadedAssembly assembly, string fullPath, ModuleSaveOptions? options)
    {
        if (options is not null)
        {
            var validationError = options.GetValidationError(assembly.Module);
            if (validationError is not null)
                throw new InvalidOperationException(validationError);
        }

        var directory = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(directory))
            directory = Directory.GetCurrentDirectory();

        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new IOException($"Could not create save directory '{directory}': {ex.Message}", ex);
        }

        var tempPath = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        var tempPdbPath = Path.ChangeExtension(tempPath, ".pdb");
        var finalPdbPath = Path.ChangeExtension(fullPath, ".pdb");
        try
        {
            // Multi-module assemblies list sibling netmodules in the manifest File table.
            // Serialize them first so the manifest rows carry the exact file names and hashes.
            var extraModules = new List<(string Path, byte[] Bytes)>();
            var manifestFileDefs = new List<FileDef>();
            var usedExtraNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 1; i < assembly.Modules.Count; i++)
            {
                var extra = assembly.Modules[i];
                var extraName = extra.Name?.String ?? "";
                if (string.IsNullOrWhiteSpace(extraName))
                    extraName = $"{assembly.Name}_{i}.netmodule";
                var fileName = Path.GetFileName(extraName);
                if (string.IsNullOrWhiteSpace(fileName))
                    fileName = $"{assembly.Name}_{i}.netmodule";
                if (!usedExtraNames.Add(fileName))
                {
                    var stem = Path.GetFileNameWithoutExtension(fileName);
                    var ext = Path.GetExtension(fileName);
                    var suffix = 2;
                    do { fileName = $"{stem}_{suffix++}{ext}"; } while (!usedExtraNames.Add(fileName));
                }
                var bytes = ModuleUtils.SerializeModule(extra, preserveAll: true, moduleKindOverride: ModuleKind.NetModule);
                var hash = System.Security.Cryptography.SHA1.HashData(bytes);
                manifestFileDefs.Add(new FileDefUser(fileName, dnlib.DotNet.FileAttributes.ContainsMetadata, hash));
                extraModules.Add((Path.Combine(directory, fileName), bytes));
            }

            MetadataEditor.EnsureGenericParamKindConstraints(assembly.Module);
            if (options is null)
            {
                var writerOptions = new ModuleWriterOptions(assembly.Module)
                {
                    Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
                };
                writerOptions.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
                ModuleUtils.AddManifestFileRows(writerOptions, manifestFileDefs);
                assembly.Module.Write(tempPath, writerOptions);
            }
            else
            {
                var writerOptions = options.CreateWriterOptions(assembly.Module);
                writerOptions.Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance;
                ModuleUtils.AddManifestFileRows(writerOptions, manifestFileDefs);
                if (writerOptions is NativeModuleWriterOptions nativeOptions && assembly.Module is ModuleDefMD moduleDefMd)
                {
                    ((ModuleDefMD)assembly.Module).NativeWrite(tempPath, nativeOptions);
                }
                else if (writerOptions is ModuleWriterOptions moduleOptions)
                {
                    assembly.Module.Write(tempPath, moduleOptions);
                }
                else
                {
                    throw new InvalidOperationException("Unsupported writer options type.");
                }
            }
            File.Move(tempPath, fullPath, overwrite: true);
            if (options?.WritePdb == true && File.Exists(tempPdbPath))
                File.Move(tempPdbPath, finalPdbPath, overwrite: true);

            // Write each additional netmodule next to the manifest.
            foreach (var extra in extraModules)
            {
                var extraTemp = Path.Combine(directory, $".{Path.GetFileName(extra.Path)}.{Guid.NewGuid():N}.tmp");
                try
                {
                    File.WriteAllBytes(extraTemp, extra.Bytes);
                    File.Move(extraTemp, extra.Path, overwrite: true);
                }
                catch
                {
                    TryDeleteFile(extraTemp);
                    throw;
                }
            }

            // Baseline SaveAppConfig: copy <orig>.config to <new>.config when saving to a new path.
            try
            {
                var originalFullPath = Path.GetFullPath(assembly.Path);
                if (!string.Equals(fullPath, originalFullPath, StringComparison.OrdinalIgnoreCase))
                {
                    var origConfig = originalFullPath + ".config";
                    var newConfig = fullPath + ".config";
                    if (File.Exists(origConfig) && !string.Equals(origConfig, newConfig, StringComparison.OrdinalIgnoreCase))
                        File.Copy(origConfig, newConfig, overwrite: true);
                }
            }
            catch
            {
                // App config copying is best-effort (matches baseline ModuleSaver).
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
        {
            TryDeleteFile(tempPath);
            TryDeleteFile(tempPdbPath);
            if (ex is IOException io)
                throw new IOException($"Failed to save assembly to '{fullPath}': {io.Message}", io);
            throw new IOException($"Failed to save assembly to '{fullPath}': {ex.Message}", ex);
        }

        assembly.IsDirty = false;
        if (string.Equals(fullPath, Path.GetFullPath(assembly.Path), StringComparison.OrdinalIgnoreCase))
            assembly.ClearInMemoryEdits();
    }

    private static RenameResult RenameType(AssemblyTreeNode node, string newName)
    {
        if (node.MetadataObject is not TypeDef type)
            return RenameResult.Fail("Node does not refer to a type definition.");

        var oldName = type.Name?.String ?? "";
        var tick = oldName.IndexOf('`');
        if (tick >= 0 && newName.IndexOf('`') < 0)
            newName += oldName[tick..];

        var tickIndex = newName.IndexOf('`');
        if (tickIndex >= 0)
        {
            if (tickIndex == 0)
                return RenameResult.Fail("Type name before the generic arity suffix cannot be empty.");
            var aritySuffix = newName[(tickIndex + 1)..];
            if (aritySuffix.Length == 0 || !aritySuffix.All(char.IsDigit))
                return RenameResult.Fail("Generic arity suffix must be a backtick followed by digits.");
        }
        else if (newName.Contains('`'))
        {
            return RenameResult.Fail("Type name contains an invalid backtick.");
        }

        type.Name = newName;
        CompleteRename(node.Assembly);
        return RenameResult.Ok(oldName, newName);
    }

    private static RenameResult RenameMethod(AssemblyTreeNode node, string newName)
    {
        if (node.MetadataObject is not MethodDef method)
            return RenameResult.Fail("Node does not refer to a method definition.");

        var oldName = method.Name?.String ?? "";
        if (oldName.StartsWith(".", StringComparison.Ordinal))
            return RenameResult.Fail("Constructors and compiler-special methods cannot be renamed.");
        if (newName.StartsWith(".", StringComparison.Ordinal))
            return RenameResult.Fail("Method names cannot start with '.'.");

        var declaringType = method.DeclaringType;
        if (IsAccessorMethod(method, declaringType))
            return RenameResult.Fail("Property and event accessor methods cannot be renamed directly; rename the property or event instead.");

        method.Name = newName;
        CompleteRename(node.Assembly);
        return RenameResult.Ok(oldName, newName);
    }

    private static RenameResult RenameField(AssemblyTreeNode node, string newName)
    {
        if (node.MetadataObject is not FieldDef field)
            return RenameResult.Fail("Node does not refer to a field definition.");

        var oldName = field.Name?.String ?? "";
        field.Name = newName;
        CompleteRename(node.Assembly);
        return RenameResult.Ok(oldName, newName);
    }

    private static RenameResult RenameProperty(AssemblyTreeNode node, string newName)
    {
        if (node.MetadataObject is not PropertyDef property)
            return RenameResult.Fail("Node does not refer to a property definition.");

        var oldName = property.Name?.String ?? "";
        property.Name = newName;

        if (property.GetMethod is { } getter && getter.Name?.String == "get_" + oldName)
            getter.Name = "get_" + newName;
        if (property.SetMethod is { } setter && setter.Name?.String == "set_" + oldName)
            setter.Name = "set_" + newName;

        CompleteRename(node.Assembly);
        return RenameResult.Ok(oldName, newName);
    }

    private static RenameResult RenameEvent(AssemblyTreeNode node, string newName)
    {
        if (node.MetadataObject is not EventDef evt)
            return RenameResult.Fail("Node does not refer to an event definition.");

        var oldName = evt.Name?.String ?? "";
        evt.Name = newName;

        if (evt.AddMethod is { } adder && adder.Name?.String == "add_" + oldName)
            adder.Name = "add_" + newName;
        if (evt.RemoveMethod is { } remover && remover.Name?.String == "remove_" + oldName)
            remover.Name = "remove_" + newName;
        if (evt.InvokeMethod is { } raiser && raiser.Name?.String == "raise_" + oldName)
            raiser.Name = "raise_" + newName;

        CompleteRename(node.Assembly);
        return RenameResult.Ok(oldName, newName);
    }

    private static void CompleteRename(LoadedAssembly assembly)
    {
        assembly.IsDirty = true;
        assembly.MarkInMemoryEdits();
        assembly.RefreshTree();
    }

    private static List<TypeDef> GetNamespaceTypes(AssemblyTreeNode namespaceNode)
    {
        var types = new List<TypeDef>();
        foreach (var child in namespaceNode.GetChildren())
        {
            if (child.Kind == AssemblyNodeKind.Type && child.MetadataObject is TypeDef type)
                types.Add(type);
        }
        return types;
    }

    private static bool IsAccessorMethod(MethodDef method, TypeDef? declaringType)
    {
        var name = method.Name?.String ?? "";
        if (name.StartsWith("get_", StringComparison.Ordinal) ||
            name.StartsWith("set_", StringComparison.Ordinal) ||
            name.StartsWith("add_", StringComparison.Ordinal) ||
            name.StartsWith("remove_", StringComparison.Ordinal) ||
            name.StartsWith("raise_", StringComparison.Ordinal))
            return true;

        if (method.SemanticsAttributes != 0)
            return true;

        if (declaringType is null)
            return false;

        foreach (var property in declaringType.Properties)
        {
            if (SameMethod(property.GetMethod, method) || SameMethod(property.SetMethod, method))
                return true;
            foreach (var other in property.OtherMethods)
            {
                if (SameMethod(other, method))
                    return true;
            }
        }

        foreach (var evt in declaringType.Events)
        {
            if (SameMethod(evt.AddMethod, method) ||
                SameMethod(evt.RemoveMethod, method) ||
                SameMethod(evt.InvokeMethod, method))
                return true;
            foreach (var other in evt.OtherMethods)
            {
                if (SameMethod(other, method))
                    return true;
            }
        }

        return false;
    }

    private static bool SameMethod(MethodDef? candidate, MethodDef method)
    {
        if (candidate is null)
            return false;
        return ReferenceEquals(candidate, method) || candidate.MDToken.Raw == method.MDToken.Raw;
    }

    private static string? ValidateSimpleName(string name)
    {
        if (name.Length == 0)
            return "Name cannot be empty.";

        foreach (var ch in name)
        {
            if (char.IsControl(ch))
                return "Name cannot contain control characters.";
            if (char.IsWhiteSpace(ch))
                return "Name cannot contain whitespace.";
            if (ch == '.')
                return "Name cannot contain '.'.";
            if (ch == '/')
                return "Name cannot contain '/'.";
            if (ch == '+')
                return "Name cannot contain '+'.";
            if (ch == ':')
                return "Name cannot contain ':' or '::'.";
            if (ch is '<' or '>')
                return "Name cannot contain angle brackets.";
            if (ch is '(' or ')')
                return "Name cannot contain parentheses.";
        }

        return null;
    }

    private static string? ValidateNamespace(string ns)
    {
        if (ns.Length == 0)
            return "Namespace cannot be empty.";
        if (ns.StartsWith('.') || ns.EndsWith('.'))
            return "Namespace cannot start or end with '.'.";

        foreach (var ch in ns)
        {
            if (char.IsControl(ch))
                return "Namespace cannot contain control characters.";
            if (char.IsWhiteSpace(ch))
                return "Namespace cannot contain whitespace.";
        }

        var segments = ns.Split('.');
        foreach (var segment in segments)
        {
            if (segment.Length == 0)
                return "Namespace cannot contain consecutive dots or empty segments.";
            if (!IsIdentifierStart(segment[0]))
                return $"Namespace segment '{segment}' must start with a letter or underscore.";
            for (var i = 1; i < segment.Length; i++)
            {
                if (!IsIdentifierPart(segment[i]))
                    return $"Namespace segment '{segment}' contains an invalid character '{segment[i]}'.";
            }
        }

        return null;
    }

    private static bool IsIdentifierStart(char ch) => char.IsLetter(ch) || ch == '_';

    private static bool IsIdentifierPart(char ch) => char.IsLetterOrDigit(ch) || ch == '_';

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // best-effort cleanup
        }
    }
}
