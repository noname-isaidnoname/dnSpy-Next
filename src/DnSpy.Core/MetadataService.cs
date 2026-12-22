using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using dnlib.DotNet;

namespace DnSpy.Core;

public sealed record MetadataSummary(
    string Name,
    string Version,
    string RuntimeVersion,
    string Architecture,
    string ModuleKind,
    string Mvid,
    long FileSize,
    int TypeCount,
    int MethodCount,
    int FieldCount,
    int PropertyCount,
    int EventCount,
    int AssemblyReferenceCount,
    int ResourceCount,
    bool HasStrongName,
    bool HasDebugDirectory,
    string? TargetFramework,
    string? EntryPoint);

/// <summary>Reads PE / metadata headers and embedded resources for display.</summary>
public sealed class MetadataService
{
    public MetadataSummary GetSummary(LoadedAssembly assembly) => GetSummary(assembly, null);

    /// <summary>Returns a metadata summary for one module (manifest or additional netmodule).</summary>
    public MetadataSummary GetSummary(LoadedAssembly assembly, ModuleDef? module)
    {
        var target = module ?? assembly.Module;
        try
        {
            var image = ReadModuleImage(assembly, target);
            using var stream = new MemoryStream(image, writable: false);
            using var pe = new PEReader(stream);
            var reader = pe.GetMetadataReader();
            var moduleDefinition = reader.GetModuleDefinition();
            var hasStrongName = false;
            try { hasStrongName = reader.GetAssemblyDefinition().PublicKey.IsNil == false; } catch { }
            var debug = pe.ReadDebugDirectory();
            var tfm = ReadTargetFramework(reader);
            var moduleName = target.Name?.String ?? assembly.ModuleName;
            var isManifest = ReferenceEquals(target, assembly.Module);
            return new MetadataSummary(
                isManifest ? assembly.Name : (target.Assembly?.Name?.String ?? moduleName),
                isManifest ? assembly.Version : (target.Assembly?.Version?.ToString() ?? "0.0.0.0"),
                (target as ModuleDefMD)?.Metadata?.VersionString ?? target.RuntimeVersion ?? "",
                target.Machine.ToString(),
                target.Kind.ToString(),
                reader.GetGuid(moduleDefinition.Mvid).ToString(),
                image.LongLength,
                reader.TypeDefinitions.Count,
                reader.MethodDefinitions.Count,
                reader.FieldDefinitions.Count,
                reader.PropertyDefinitions.Count,
                reader.EventDefinitions.Count,
                reader.AssemblyReferences.Count,
                target.Resources.Count,
                hasStrongName,
                debug.Length > 0,
                tfm,
                target.EntryPoint is { } ep ? DisplayFormatter.FormatMethodSignature(ep) : null);
        }
        catch
        {
            var image = ReadModuleImageSafe(assembly, target);
            return new MetadataSummary(
                assembly.Name, assembly.Version, target.RuntimeVersion ?? "", target.Machine.ToString(),
                target.Kind.ToString(), target.Mvid?.ToString() ?? Guid.Empty.ToString(), image.LongLength,
                target.Types.Count, target.GetTypes().Sum(t => t.Methods.Count),
                target.GetTypes().Sum(t => t.Fields.Count), target.GetTypes().Sum(t => t.Properties.Count),
                target.GetTypes().Sum(t => t.Events.Count), target.GetAssemblyRefs().Count(),
                target.Resources.Count, false, false, null,
                target.EntryPoint is { } ep2 ? DisplayFormatter.FormatMethodSignature(ep2) : null);
        }
    }

    public string FormatAssembly(LoadedAssembly assembly) => FormatAssembly(assembly, null);

    /// <summary>Formats metadata for one module (manifest or additional netmodule).</summary>
    public string FormatAssembly(LoadedAssembly assembly, ModuleDef? module)
    {
        var target = module ?? assembly.Module;
        var summary = GetSummary(assembly, target);
        var modulePath = assembly.GetModulePath(target);
        var sb = new StringBuilder();
        sb.AppendLine($"// dnSpy Next metadata view — {Path.GetFileName(modulePath)}");
        sb.AppendLine($"// Generated {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine();
        sb.AppendLine("== Module ==================================================");
        sb.AppendLine($"Name:             {target.Name?.String ?? summary.Name}");
        sb.AppendLine($"Path:             {modulePath}");
        sb.AppendLine($"Assembly:         {target.Assembly?.FullName ?? "(none)"}");
        sb.AppendLine($"Version:          {summary.Version}");
        sb.AppendLine($"Runtime version:  {summary.RuntimeVersion}");
        sb.AppendLine($"MVID:             {summary.Mvid}");
        sb.AppendLine($"Architecture:     {summary.Architecture}");
        sb.AppendLine($"Module kind:      {summary.ModuleKind}");
        sb.AppendLine($"Target framework: {summary.TargetFramework ?? "(unknown)"}");
        sb.AppendLine($"Entry point:      {summary.EntryPoint ?? "(none)"}");
        sb.AppendLine($"Strong name:      {(summary.HasStrongName ? "yes" : "no")}");
        sb.AppendLine($"Debug directory:  {(summary.HasDebugDirectory ? "yes" : "no")}");
        sb.AppendLine($"File size:        {summary.FileSize:N0} bytes");
        sb.AppendLine($"SHA-256:          {ComputeSha256(assembly, target)}");
        sb.AppendLine();
        sb.AppendLine("== Metadata tables =========================================");
        sb.AppendLine($"TypeDef:          {summary.TypeCount}");
        sb.AppendLine($"MethodDef:        {summary.MethodCount}");
        sb.AppendLine($"Field:            {summary.FieldCount}");
        sb.AppendLine($"Property:         {summary.PropertyCount}");
        sb.AppendLine($"Event:            {summary.EventCount}");
        sb.AppendLine($"AssemblyRef:      {summary.AssemblyReferenceCount}");
        sb.AppendLine($"ManifestResource: {summary.ResourceCount}");
        sb.AppendLine();

        sb.AppendLine("== Assembly references =====================================");
        foreach (var reference in target.GetAssemblyRefs().OrderBy(r => r.Name?.String, StringComparer.OrdinalIgnoreCase))
        {
            var culture = string.IsNullOrEmpty(reference.Culture?.String) ? "neutral" : reference.Culture.String;
            var tokenText = reference.PublicKeyOrToken?.ToString() ?? "null";
            sb.AppendLine($"{reference.Name}, Version={reference.Version}, Culture={culture}, PublicKeyToken={tokenText}");
        }
        if (!target.GetAssemblyRefs().Any())
            sb.AppendLine("(none)");
        sb.AppendLine();

        sb.AppendLine("== Resources ===============================================");
        foreach (var resource in target.Resources.OrderBy(r => r.Name?.String, StringComparer.OrdinalIgnoreCase))
        {
            var size = resource is EmbeddedResource embedded ? embedded.CreateReader().Length.ToString("N0") + " bytes" : resource.ResourceType.ToString();
            sb.AppendLine($"{resource.Name} — {resource.ResourceType}, {size}, token 0x{resource.MDToken.Raw:X8}");
        }
        if (target.Resources.Count == 0)
            sb.AppendLine("(none)");
        sb.AppendLine();

        sb.AppendLine("== Custom attributes (assembly) ============================");
        try
        {
            var attributes = target.Assembly?.CustomAttributes;
            if (attributes is not null)
            {
                foreach (var attribute in attributes)
                    sb.AppendLine($"[{attribute.AttributeType?.FullName}]");
            }
            if (attributes is null || attributes.Count == 0)
                sb.AppendLine("(none)");
        }
        catch (Exception ex)
        {
            sb.AppendLine($"(could not decode attributes: {ex.Message})");
        }

        return sb.ToString().Replace("\r\n", "\n");
    }

    /// <summary>Returns a preview of a resource's contents, or null if it can't be read.</summary>
    public string? ReadResource(LoadedAssembly assembly, string name, int maxBytes = 128 * 1024) =>
        ReadResource(assembly, name, null, maxBytes);

    /// <summary>Returns a preview of a resource's contents from one module.</summary>
    public string? ReadResource(LoadedAssembly assembly, string name, ModuleDef? module, int maxBytes = 128 * 1024)
    {
        var target = module ?? assembly.Module;
        var resource = target.Resources.FirstOrDefault(r => r.Name?.String == name);
        if (resource is null)
            return null;
        if (resource is EmbeddedResource embedded)
        {
            var data = embedded.CreateReader().ToArray();
            var take = Math.Min(data.Length, maxBytes);
            var isText = LooksLikeText(data.AsSpan(0, take));
            var sb = new StringBuilder();
            sb.AppendLine($"// Resource: {name}");
            sb.AppendLine($"// Type: Embedded, size: {data.Length:N0} bytes");
            sb.AppendLine();
            if (isText)
            {
                sb.Append(Encoding.UTF8.GetString(data, 0, take));
                if (take < data.Length)
                    sb.AppendLine($"\n// ... truncated ({data.Length - take:N0} more bytes)");
            }
            else
            {
                AppendHexDump(sb, data, take);
                if (take < data.Length)
                    sb.AppendLine($"// ... truncated ({data.Length - take:N0} more bytes)");
            }
            return sb.ToString().Replace("\r\n", "\n");
        }
        return $"// Resource: {name}\n// Type: {resource.ResourceType} (not embedded)\n";
    }

    private static byte[] ReadModuleImage(LoadedAssembly assembly, ModuleDef module) =>
        assembly.GetInMemoryModuleBytes(module) ?? File.ReadAllBytes(assembly.GetModulePath(module));

    private static byte[] ReadModuleImageSafe(LoadedAssembly assembly, ModuleDef module)
    {
        try { return ReadModuleImage(assembly, module); }
        catch { return Array.Empty<byte>(); }
    }

    private static void AppendHexDump(StringBuilder sb, byte[] data, int count)
    {
        for (var offset = 0; offset < count; offset += 16)
        {
            sb.Append(offset.ToString("X8")).Append("  ");
            for (var i = 0; i < 16; i++)
            {
                if (offset + i < count)
                    sb.Append(data[offset + i].ToString("X2")).Append(' ');
                else
                    sb.Append("   ");
                if (i == 7)
                    sb.Append(' ');
            }
            sb.Append(" |");
            for (var i = 0; i < 16 && offset + i < count; i++)
            {
                var b = data[offset + i];
                sb.Append(b >= 32 && b < 127 ? (char)b : '.');
            }
            sb.AppendLine("|");
        }
    }

    private static bool LooksLikeText(ReadOnlySpan<byte> data)
    {
        if (data.Length == 0)
            return true;
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
            return true;
        var suspicious = 0;
        foreach (var b in data)
        {
            if (b == 0)
                return false;
            if (b < 9 || (b > 13 && b < 32 && b != 27))
                suspicious++;
        }
        return suspicious < data.Length / 20;
    }

    private static string ComputeSha256(LoadedAssembly assembly, ModuleDef module)
    {
        try
        {
            var bytes = ReadModuleImage(assembly, module);
            return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }
        catch
        {
            return "(unavailable)";
        }
    }

    private static string? ReadTargetFramework(MetadataReader reader)
    {
        foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            var ctor = attribute.Constructor;
            string? typeName = null;
            if (ctor.Kind == HandleKind.MemberReference)
            {
                var memberRef = reader.GetMemberReference((MemberReferenceHandle)ctor);
                if (memberRef.Parent.Kind == HandleKind.TypeReference)
                    typeName = ReadTypeReferenceName(reader, (TypeReferenceHandle)memberRef.Parent);
            }
            else if (ctor.Kind == HandleKind.MethodDefinition)
            {
                var method = reader.GetMethodDefinition((MethodDefinitionHandle)ctor);
                var type = reader.GetTypeDefinition(method.GetDeclaringType());
                typeName = reader.GetString(type.Name);
            }
            if (typeName != "TargetFrameworkAttribute")
                continue;
            var blob = reader.GetBlobReader(attribute.Value);
            if (blob.Length < 4)
                continue;
            blob.ReadUInt16(); // prolog
            try
            {
                return blob.ReadSerializedString();
            }
            catch
            {
                return null;
            }
        }
        return null;
    }

    private static string ReadTypeReferenceName(MetadataReader reader, TypeReferenceHandle handle)
    {
        var type = reader.GetTypeReference(handle);
        return reader.GetString(type.Name);
    }
}
