using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace DnSpy.Core;

/// <summary>Resolved target of a generated Resources accessor (method/property) lookup.</summary>
public sealed record ResourceAccessorTarget(string ResourcesFilename, string ResourceName);

/// <summary>
/// Port of dnSpy's ResourceCommands.ResourceRef: detects generated Resources class accessors
/// (e.g. Properties.Resources.Foo getters or their backing methods) and maps them to the
/// embedded .resources container and element name.
/// </summary>
public static class ResourceAccessorResolver
{
    public static ResourceAccessorTarget? TryResolve(object? metadata)
    {
        if (metadata is PropertyDef property)
        {
            if (property.SetMethod is not null)
                return null;
            metadata = property.GetMethod;
        }
        return metadata is MethodDef method ? TryResolveMethod(method) : null;
    }

    public static ResourceAccessorTarget? TryResolveMethod(MethodDef? method)
    {
        if (method?.DeclaringType is not { } type)
            return null;
        var resourceName = GetResourceName(method);
        if (resourceName is null)
            return null;
        var resourcesFilename = GetResourcesFilename(type);
        if (resourcesFilename is null)
            return null;
        return new ResourceAccessorTarget(resourcesFilename, resourceName);
    }

    private static string? GetResourcesFilename(TypeDef type)
    {
        foreach (var method in type.Methods)
        {
            if (!method.IsStatic)
                continue;
            if (method.MethodSig is null || method.MethodSig.GetParamCount() != 0)
                continue;
            var ret = method.MethodSig.GetRetType();
            if (ret is null || ret.FullName != "System.Resources.ResourceManager")
                continue;
            var body = method.Body;
            if (body is null)
                continue;

            ITypeDefOrRef? resourceType = null;
            string? resourceName = null;
            foreach (var instr in body.Instructions)
            {
                if (instr.OpCode.Code == Code.Ldstr)
                {
                    resourceName = instr.Operand as string;
                    continue;
                }
                if (instr.OpCode.Code == Code.Ldtoken)
                {
                    resourceType = instr.Operand as ITypeDefOrRef;
                    continue;
                }
                if (instr.OpCode.Code == Code.Newobj)
                {
                    var ctor = instr.Operand as IMethod;
                    if (ctor?.DeclaringType is null || ctor.DeclaringType.FullName != "System.Resources.ResourceManager")
                        continue;
                    var paramCount = ctor.MethodSig?.GetParamCount() ?? -1;
                    if (paramCount == 1)
                    {
                        var paramType = ctor.MethodSig?.Params[0]?.FullName;
                        if (paramType == "System.Type")
                        {
                            if (resourceType is null)
                                continue;
                            return resourceType.FullName.Replace('/', '.') + ".resources";
                        }
                    }
                    else if (paramCount is 2 or 3)
                    {
                        if (resourceName is null)
                            continue;
                        return resourceName + ".resources";
                    }
                }
            }
        }
        return null;
    }

    private static string? GetResourceName(MethodDef method)
    {
        if (!IsResourcesClass(method.DeclaringType))
            return null;
        var body = method.Body;
        if (body is null)
            return null;
        bool foundGetMethod = false;
        string? resourceName = null;
        foreach (var instr in body.Instructions)
        {
            if (instr.OpCode.Code == Code.Ldstr)
            {
                resourceName = instr.Operand as string;
                continue;
            }
            if (instr.OpCode.Code is Code.Callvirt or Code.Call)
            {
                var getMethod = instr.Operand as IMethod;
                if (getMethod is null)
                    continue;
                if (getMethod.Name != "GetObject" && getMethod.Name != "GetStream" && getMethod.Name != "GetString")
                    continue;
                if (getMethod.DeclaringType is null || getMethod.DeclaringType.FullName != "System.Resources.ResourceManager")
                    continue;
                foundGetMethod = true;
                break;
            }
        }
        return foundGetMethod ? resourceName : null;
    }

    private static bool IsResourcesClass(TypeDef? type)
    {
        if (type is null || type.BaseType is null || type.BaseType.FullName != "System.Object")
            return false;
        if (type.Fields.Count != 2)
            return false;
        bool hasCultureInfo = false;
        bool hasResourceManager = false;
        foreach (var field in type.Fields)
        {
            if (!field.IsStatic)
                continue;
            var typeName = field.FieldType?.FullName ?? "";
            if (typeName == "System.Globalization.CultureInfo")
                hasCultureInfo = true;
            else if (typeName == "System.Resources.ResourceManager")
                hasResourceManager = true;
        }
        return hasCultureInfo && hasResourceManager;
    }
}
