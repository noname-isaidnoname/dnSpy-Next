using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using ICSharpCode.Decompiler.Disassembler;
using ICSharpCode.Decompiler.Metadata;

namespace DnSpy.Core;

/// <summary>
/// Sorts IL definition collections by name (matching dnSpy's baseline
/// "Sort methods, fields, properties, events and types" option).
/// </summary>
internal sealed class SortingEntityProcessor : IEntityProcessor
{
    public IReadOnlyCollection<InterfaceImplementationHandle> Process(MetadataFile module, IReadOnlyCollection<InterfaceImplementationHandle> items) => items;

    public IReadOnlyCollection<TypeDefinitionHandle> Process(MetadataFile module, IReadOnlyCollection<TypeDefinitionHandle> items) =>
        items.OrderBy(handle => GetTypeName(module, handle), StringComparer.OrdinalIgnoreCase)
            .ThenBy(handle => MetadataTokens.GetToken(handle))
            .ToArray();

    public IReadOnlyCollection<MethodDefinitionHandle> Process(MetadataFile module, IReadOnlyCollection<MethodDefinitionHandle> items) =>
        items.OrderBy(handle => module.Metadata.GetString(module.Metadata.GetMethodDefinition(handle).Name), StringComparer.OrdinalIgnoreCase)
            .ThenBy(handle => module.Metadata.GetMethodDefinition(handle).GetParameters().Count)
            .ThenBy(handle => module.Metadata.GetMethodDefinition(handle).GetGenericParameters().Count)
            .ThenBy(handle => MetadataTokens.GetToken(handle))
            .ToArray();

    public IReadOnlyCollection<PropertyDefinitionHandle> Process(MetadataFile module, IReadOnlyCollection<PropertyDefinitionHandle> items) =>
        items.OrderBy(handle => module.Metadata.GetString(module.Metadata.GetPropertyDefinition(handle).Name), StringComparer.OrdinalIgnoreCase)
            .ThenBy(handle => MetadataTokens.GetToken(handle))
            .ToArray();

    public IReadOnlyCollection<EventDefinitionHandle> Process(MetadataFile module, IReadOnlyCollection<EventDefinitionHandle> items) =>
        items.OrderBy(handle => module.Metadata.GetString(module.Metadata.GetEventDefinition(handle).Name), StringComparer.OrdinalIgnoreCase)
            .ThenBy(handle => MetadataTokens.GetToken(handle))
            .ToArray();

    public IReadOnlyCollection<FieldDefinitionHandle> Process(MetadataFile module, IReadOnlyCollection<FieldDefinitionHandle> items) =>
        items.OrderBy(handle => module.Metadata.GetString(module.Metadata.GetFieldDefinition(handle).Name), StringComparer.OrdinalIgnoreCase)
            .ThenBy(handle => MetadataTokens.GetToken(handle))
            .ToArray();

    public IReadOnlyCollection<CustomAttributeHandle> Process(MetadataFile module, IReadOnlyCollection<CustomAttributeHandle> items) => items;

    private static string GetTypeName(MetadataFile module, TypeDefinitionHandle handle) =>
        module.Metadata.GetString(module.Metadata.GetTypeDefinition(handle).Name);
}
