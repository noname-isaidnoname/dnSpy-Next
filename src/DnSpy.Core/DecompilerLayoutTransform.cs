using System;
using System.Collections.Generic;
using System.Linq;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.CSharp.Transforms;
using ICSharpCode.Decompiler.TypeSystem;

namespace DnSpy.Core;

/// <summary>
/// Applies the baseline dnSpy C# layout options that are not directly exposed by
/// ICSharpCode.Decompiler 11.3: field initializer placement, restoring an empty default
/// constructor, visibility modifier insertion, member/usings ordering.
/// </summary>
internal sealed class DecompilerLayoutTransform : IAstTransform
{
    private readonly bool _allowFieldInitializers;
    private readonly bool _removeEmptyDefaultConstructors;
    private readonly bool _typeAddInternalModifier;
    private readonly bool _memberAddPrivateModifier;
    private readonly bool _sortMembers;
    private readonly bool _sortSystemUsingStatementsFirst;
    private readonly bool _forceShowAllMembers;
    private readonly bool _useSourceCodeOrder;
    private readonly int[] _decompilationOrder;

    public DecompilerLayoutTransform(DecompilerPreferences preferences, bool visualBasic = false)
    {
        ArgumentNullException.ThrowIfNull(preferences);
        _allowFieldInitializers = preferences.AllowFieldInitializers;
        _removeEmptyDefaultConstructors = preferences.RemoveEmptyDefaultConstructors;
        // dnSpy's Visual Basic decompiler forces these two modifiers regardless of the shared
        // C#/VB accessibility options.
        _typeAddInternalModifier = visualBasic || preferences.TypeAddInternalModifier;
        _memberAddPrivateModifier = visualBasic || preferences.MemberAddPrivateModifier;
        _sortMembers = preferences.SortMembers;
        _sortSystemUsingStatementsFirst = preferences.SortSystemUsingStatementsFirst;
        _forceShowAllMembers = preferences.ForceShowAllMembers;
        _useSourceCodeOrder = preferences.UseSourceCodeOrder;
        _decompilationOrder = preferences.DecompilationOrder.ToArray();
        if (_decompilationOrder.Length != 5)
            _decompilationOrder = [4, 3, 2, 1, 0];
    }

    public void Run(AstNode rootNode, TransformContext context)
    {
        var typeDeclarations = rootNode.DescendantsAndSelf.OfType<TypeDeclaration>().ToList();
        foreach (var typeDeclaration in typeDeclarations)
        {
            if (!_allowFieldInitializers)
                MoveInitializersIntoConstructors(typeDeclaration);
            if (!_removeEmptyDefaultConstructors || _forceShowAllMembers)
                RestoreEmptyDefaultConstructor(typeDeclaration);
            if (!_typeAddInternalModifier)
                RemoveInternalModifier(typeDeclaration);
            if (!_memberAddPrivateModifier)
                RemovePrivateModifiers(typeDeclaration);
            if (_sortMembers)
                SortMembers(typeDeclaration);
            else if (_useSourceCodeOrder)
                OrderMembersInSourceOrder(typeDeclaration);
            else
                OrderMembersByDecompilationOrder(typeDeclaration);
        }

        SortUsings(rootNode);
    }

    private static void MoveInitializersIntoConstructors(TypeDeclaration typeDeclaration)
    {
        var instanceInitializers = new List<(Expression Expression, bool IsStatic)>();
        var staticInitializers = new List<(Expression Expression, bool IsStatic)>();
        var pending = new List<(AstNode Owner, Action Clear, Expression Expression, bool IsStatic)>();

        foreach (var member in typeDeclaration.Members)
        {
            if (member == null)
                continue;
            if (member is FieldDeclaration field)
            {
                if (field.HasModifier(Modifiers.Const))
                    continue;
                var isStatic = field.HasModifier(Modifiers.Static);
                foreach (var variable in field.Variables)
                {
                    var initializer = variable.Initializer;
                    if (initializer == null)
                        continue;
                    pending.Add((variable, () => variable.Initializer = null, initializer, isStatic));
                }
            }
            else if (member is PropertyDeclaration property && property.IsAutomaticProperty)
            {
                var initializer = property.Initializer;
                if (initializer == null)
                    continue;
                pending.Add((property, () => property.Initializer = null, initializer, property.HasModifier(Modifiers.Static)));
            }
        }

        if (pending.Count == 0)
            return;

        var hasInstanceInitializers = pending.Any(p => !p.IsStatic);
        var hasStaticInitializers = pending.Any(p => p.IsStatic);

        var instanceConstructors = typeDeclaration.Members
            .OfType<ConstructorDeclaration>()
            .Where(c => !c.HasModifier(Modifiers.Static))
            .ToList();
        var nonChainingConstructors = instanceConstructors
            .Where(c => c.Initializer?.ConstructorInitializerType != ConstructorInitializerType.This)
            .ToList();
        if (hasInstanceInitializers && nonChainingConstructors.Count == 0 && !HasParameterlessConstructor(typeDeclaration))
        {
            // No constructor to receive the assignments; leave field initializers in place.
            if (hasStaticInitializers == false)
                return;
        }

        if (hasInstanceInitializers && nonChainingConstructors.Count == 0)
        {
            var created = CreateDefaultConstructor(typeDeclaration);
            if (created != null)
            {
                InsertConstructor(typeDeclaration, created);
                nonChainingConstructors.Add(created);
            }
        }

        if (hasInstanceInitializers && nonChainingConstructors.Count == 0)
            return;

        ConstructorDeclaration? staticConstructor = null;
        if (hasStaticInitializers)
        {
            staticConstructor = typeDeclaration.Members
                .OfType<ConstructorDeclaration>()
                .FirstOrDefault(c => c.HasModifier(Modifiers.Static));
            if (staticConstructor == null)
            {
                staticConstructor = new ConstructorDeclaration
                {
                    Modifiers = Modifiers.Static,
                    NameToken = Identifier.Create(typeDeclaration.Name),
                    Body = new BlockStatement(),
                };
                InsertConstructor(typeDeclaration, staticConstructor);
            }
        }

        foreach (var item in pending)
        {
            var expr = item.Expression;
            item.Clear();
            var target = new MemberReferenceExpression(new ThisReferenceExpression(), FindOwnerName(item.Owner));
            var assignment = new ExpressionStatement(new AssignmentExpression(target, expr));
            if (item.IsStatic)
                staticConstructor?.Body?.Statements.Add(assignment);
            else
            {
                foreach (var ctor in nonChainingConstructors)
                    ctor.Body?.Statements.InsertAfter(null, assignment.Clone());
            }
        }
    }

    private static string FindOwnerName(AstNode owner) => owner switch
    {
        VariableInitializer variable => variable.Name,
        PropertyDeclaration property => property.Name,
        FieldDeclaration field => field.Name,
        _ => "",
    };

    private static bool HasParameterlessConstructor(TypeDeclaration typeDeclaration)
    {
        if (typeDeclaration.GetSymbol() is not ITypeDefinition typeDefinition)
            return false;
        return typeDefinition.Methods.Any(m =>
            m.IsConstructor && !m.IsStatic && m.Parameters.Count == 0 && m.Accessibility is Accessibility.Public or Accessibility.Protected);
    }

    private static ConstructorDeclaration? CreateDefaultConstructor(TypeDeclaration typeDeclaration)
    {
        if (typeDeclaration.ClassType is ClassType.Interface or ClassType.Enum)
            return null;
        if (!HasParameterlessConstructor(typeDeclaration))
            return null;
        var modifiers = typeDeclaration.HasModifier(Modifiers.Abstract) ? Modifiers.Protected : Modifiers.Public;
        return new ConstructorDeclaration
        {
            Modifiers = modifiers,
            NameToken = Identifier.Create(typeDeclaration.Name),
            Body = new BlockStatement(),
        };
    }

    private static void InsertConstructor(TypeDeclaration typeDeclaration, ConstructorDeclaration constructor)
    {
        var before = typeDeclaration.Members.FirstOrDefault(m =>
            m is not FieldDeclaration and not PropertyDeclaration and not EventDeclaration and not CustomEventDeclaration) ??
            typeDeclaration.Members.FirstOrDefault(m => m is PropertyDeclaration or EventDeclaration or CustomEventDeclaration);
        if (before != null)
            typeDeclaration.Members.InsertBefore(before, constructor);
        else
            typeDeclaration.Members.Add(constructor);
    }

    private void RestoreEmptyDefaultConstructor(TypeDeclaration typeDeclaration)
    {
        if (typeDeclaration.ClassType is ClassType.Interface or ClassType.Enum)
            return;
        var hasInstanceConstructor = typeDeclaration.Members
            .OfType<ConstructorDeclaration>()
            .Any(c => !c.HasModifier(Modifiers.Static));
        if (hasInstanceConstructor)
            return;
        var ctor = CreateDefaultConstructor(typeDeclaration);
        if (ctor != null)
            InsertConstructor(typeDeclaration, ctor);
    }

    private void RemoveInternalModifier(TypeDeclaration typeDeclaration)
    {
        if (typeDeclaration.GetSymbol() is not ITypeDefinition typeDefinition)
            return;
        if (typeDefinition.DeclaringTypeDefinition == null &&
            typeDefinition.Accessibility == Accessibility.Internal &&
            (typeDeclaration.Modifiers & Modifiers.VisibilityMask) == Modifiers.Internal)
        {
            typeDeclaration.Modifiers &= ~Modifiers.Internal;
        }
    }

    private void RemovePrivateModifiers(TypeDeclaration typeDeclaration)
    {
        // Interface members default to public, so omitting 'private' would change their visibility.
        if (typeDeclaration.ClassType == ClassType.Interface)
            return;
        foreach (var member in typeDeclaration.Members)
        {
            if ((member.Modifiers & Modifiers.VisibilityMask) == Modifiers.Private)
                member.Modifiers &= ~Modifiers.Private;
        }
    }

    private void SortMembers(TypeDeclaration typeDeclaration)
    {
        if (typeDeclaration.ClassType == ClassType.Enum)
            return;
        if (typeDeclaration.Members.Count < 2)
            return;
        var ordered = typeDeclaration.Members
            .Select((member, index) => (member, index))
            .OrderBy(x => MemberKindRank(x.member))
            .ThenBy(x => MemberNameKey(x.member), StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => MemberNameKey(x.member), StringComparer.Ordinal)
            .ThenBy(x => GetMetadataToken(x.member))
            .ThenBy(x => x.index)
            .Select(x => x.member)
            .ToList();
        typeDeclaration.Members.ReplaceWith(ordered);
    }

    private void OrderMembersInSourceOrder(TypeDeclaration typeDeclaration)
    {
        if (typeDeclaration.ClassType == ClassType.Enum)
            return;
        if (typeDeclaration.Members.Count < 2)
            return;
        var methodLikeCategoryRank = Math.Min(
            DecompilationCategoryPosition(4),
            Math.Min(DecompilationCategoryPosition(3), DecompilationCategoryPosition(2)));
        var ordered = typeDeclaration.Members
            .Select((member, index) => (member, index))
            .OrderBy(x => SourceOrderCategoryRank(x.member, methodLikeCategoryRank))
            .ThenBy(x => IsMethodLike(x.member) ? GetSourceOrderToken(x.member) : GetMetadataToken(x.member))
            .ThenBy(x => x.index)
            .Select(x => x.member)
            .ToList();
        typeDeclaration.Members.ReplaceWith(ordered);
    }

    private void OrderMembersByDecompilationOrder(TypeDeclaration typeDeclaration)
    {
        if (typeDeclaration.ClassType == ClassType.Enum)
            return;
        if (typeDeclaration.Members.Count < 2)
            return;
        var ordered = typeDeclaration.Members
            .Select((member, index) => (member, index))
            .OrderBy(x => DecompilationCategoryPosition(MemberCategory(x.member)))
            .ThenBy(x => GetMetadataToken(x.member))
            .ThenBy(x => x.index)
            .Select(x => x.member)
            .ToList();
        typeDeclaration.Members.ReplaceWith(ordered);
    }

    private int SourceOrderCategoryRank(EntityDeclaration member, int methodLikeCategoryRank)
    {
        if (IsMethodLike(member))
            return methodLikeCategoryRank;
        return DecompilationCategoryPosition(MemberCategory(member));
    }

    private int DecompilationCategoryPosition(int category)
    {
        for (var i = 0; i < _decompilationOrder.Length; i++)
        {
            if (_decompilationOrder[i] == category)
                return i;
        }
        return int.MaxValue;
    }

    private static bool IsMethodLike(EntityDeclaration member) => member is
        MethodDeclaration or ConstructorDeclaration or OperatorDeclaration or DestructorDeclaration or
        PropertyDeclaration or IndexerDeclaration or EventDeclaration or CustomEventDeclaration;

    private static int MemberCategory(EntityDeclaration member) => member switch
    {
        MethodDeclaration or ConstructorDeclaration or OperatorDeclaration or DestructorDeclaration => 4,
        PropertyDeclaration or IndexerDeclaration => 3,
        EventDeclaration or CustomEventDeclaration => 2,
        FieldDeclaration or FixedFieldDeclaration or EnumMemberDeclaration => 1,
        TypeDeclaration or DelegateDeclaration => 0,
        _ => 5,
    };

    private int MemberKindRank(EntityDeclaration member) => DecompilationCategoryPosition(MemberCategory(member));

    private static int GetSourceOrderToken(EntityDeclaration member)
    {
        if (member.GetSymbol() is ICSharpCode.Decompiler.TypeSystem.IProperty property)
        {
            var accessor = property.Getter ?? property.Setter;
            if (accessor is not null && !accessor.MetadataToken.IsNil)
                return System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(accessor.MetadataToken);
        }
        if (member.GetSymbol() is ICSharpCode.Decompiler.TypeSystem.IEvent evt)
        {
            var accessor = evt.AddAccessor ?? evt.RemoveAccessor ?? evt.InvokeAccessor;
            if (accessor is not null && !accessor.MetadataToken.IsNil)
                return System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(accessor.MetadataToken);
        }
        return GetMetadataToken(member);
    }

    private static string MemberNameKey(EntityDeclaration member) => member switch
    {
        ConstructorDeclaration => ".ctor",
        DestructorDeclaration => "Finalize",
        _ => member.Name ?? "",
    };

    private static int GetMetadataToken(EntityDeclaration member) =>
        member.GetSymbol() is IEntity entity && !entity.MetadataToken.IsNil
            ? System.Reflection.Metadata.Ecma335.MetadataTokens.GetToken(entity.MetadataToken)
            : int.MaxValue;

    private void SortUsings(AstNode rootNode)
    {
        if (rootNode is SyntaxTree syntaxTree)
            SortUsingBlock(syntaxTree.Members);
        foreach (var namespaceDeclaration in rootNode.DescendantsAndSelf.OfType<NamespaceDeclaration>())
            SortUsingBlock(namespaceDeclaration.Members);
    }

    private void SortUsingBlock(AstNodeCollection<AstNode> members)
    {
        var usings = members.OfType<UsingDeclaration>().ToList();
        if (usings.Count < 2)
            return;
        var sorted = usings
            .OrderBy(u => _sortSystemUsingStatementsFirst && IsSystemNamespace(u.Namespace) ? 0 : 1)
            .ThenBy(u => u.Namespace, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.Namespace, StringComparer.Ordinal)
            .ToList();
        var items = members.ToList();
        var usingIndex = 0;
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is not UsingDeclaration)
                continue;
            items[i] = sorted[usingIndex++];
        }
        members.ReplaceWith(items);
    }

    private static bool IsSystemNamespace(string name) =>
        name == "System" || name.StartsWith("System.", StringComparison.Ordinal);
}
