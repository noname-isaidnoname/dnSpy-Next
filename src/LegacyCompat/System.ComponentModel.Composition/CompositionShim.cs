// GPLv3-compatible compatibility shim for the MEF 1 attribute surface used by classic dnSpy extensions.
// Runtime composition is performed by DnSpy.App.Services.LegacyExtensionHost (reflection based),
// so old [Export]/[Import]/[ImportingConstructor] attributes resolve against these types.
using System;
using System.Collections.Generic;

namespace System.ComponentModel.Composition
{
    public enum CreationPolicy
    {
        Any,
        Shared,
        NonShared,
    }

    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Field | AttributeTargets.Property | AttributeTargets.Method, AllowMultiple = true, Inherited = false)]
    public class ExportAttribute : Attribute
    {
        public ExportAttribute() { }
        public ExportAttribute(Type contractType) : this(null, contractType) { }
        public ExportAttribute(string contractName) : this(contractName, null) { }
        public ExportAttribute(string? contractName, Type? contractType)
        {
            ContractName = contractName;
            ContractType = contractType;
        }
        public string? ContractName { get; set; }
        public Type? ContractType { get; set; }
    }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class InheritedExportAttribute : ExportAttribute
    {
        public InheritedExportAttribute() { }
        public InheritedExportAttribute(Type contractType) : base(contractType) { }
        public InheritedExportAttribute(string contractName) : base(contractName) { }
        public InheritedExportAttribute(string contractName, Type contractType) : base(contractName, contractType) { }
    }

    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
    public class ImportAttribute : Attribute
    {
        public ImportAttribute() { }
        public ImportAttribute(Type contractType) : this(null, contractType) { }
        public ImportAttribute(string contractName) : this(contractName, null) { }
        public ImportAttribute(string? contractName, Type? contractType)
        {
            ContractName = contractName;
            ContractType = contractType;
        }
        public bool AllowRecomposition { get; set; }
        public string? ContractName { get; set; }
        public Type? ContractType { get; set; }
        public CreationPolicy RequiredCreationPolicy { get; set; }
        public bool AllowDefault { get; set; }
        public bool AllowDefaultValue { get; set; }
        public object? DefaultValue { get; set; }
    }

    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter, AllowMultiple = false, Inherited = false)]
    public sealed class ImportManyAttribute : Attribute
    {
        public ImportManyAttribute() { }
        public ImportManyAttribute(Type contractType) : this(null, contractType) { }
        public ImportManyAttribute(string contractName) : this(contractName, null) { }
        public ImportManyAttribute(string? contractName, Type? contractType)
        {
            ContractName = contractName;
            ContractType = contractType;
        }
        public bool AllowRecomposition { get; set; }
        public string? ContractName { get; set; }
        public Type? ContractType { get; set; }
        public CreationPolicy RequiredCreationPolicy { get; set; }
    }

    [AttributeUsage(AttributeTargets.Constructor, AllowMultiple = false, Inherited = false)]
    public sealed class ImportingConstructorAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class PartCreationPolicyAttribute : Attribute
    {
        public PartCreationPolicyAttribute(CreationPolicy creationPolicy) => CreationPolicy = creationPolicy;
        public CreationPolicy CreationPolicy { get; }
    }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true, Inherited = false)]
    public sealed class ExportMetadataAttribute : Attribute
    {
        public ExportMetadataAttribute(string name, object? value)
        {
            Name = name;
            Value = value;
        }
        public string Name { get; }
        public object? Value { get; }
        public bool IsMultiple { get; set; }
    }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
    public sealed class MetadataAttributeAttribute : Attribute { }

    public interface INameMetadata
    {
        string Name { get; }
    }
}

namespace System.ComponentModel.Composition.Hosting
{
    public class CompositionContainer : IDisposable
    {
        public object? GetExportedValue(Type contractType) => null;
        public T? GetExportedValue<T>() => default;
        public IEnumerable<object> GetExportedValues(Type contractType) => Array.Empty<object>();
        public IEnumerable<T> GetExportedValues<T>() => Array.Empty<T>();
        public void ComposeParts(params object[] attributedParts) { }
        public void Dispose() { }
    }
}

namespace System.ComponentModel.Composition.Primitives
{
    public abstract class ExportDefinition
    {
        public abstract string ContractName { get; }
        public virtual IDictionary<string, object?> Metadata { get; } = new Dictionary<string, object?>();
    }

    public abstract class ComposablePart
    {
    }
}
