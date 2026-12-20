// Adapted from dnSpy AsmEditor Duplication/TypeDefCloner.cs and TypeSigRemapper.cs
// Copyright (C) 2014-2019 de4dot@gmail.com — GPLv3 (see LICENSE).
// Modified for the native Linux rebuild: copies generic parameter constraints, property/event
// accessors and custom attributes consistently; row IDs are assigned by MetadataEditor.

using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace DnSpy.Core;

/// <summary>
/// Creates a copy of a type in the same module. Everything that refers to the original
/// type inside the copy refers to the copy.
/// </summary>
internal sealed class TypeDefCloner
{
	private readonly TypeSigRemapper _remapper = new();
	private readonly Dictionary<MethodDef, MethodDef> _methodMap = new();
	private readonly Dictionary<FieldDef, FieldDef> _fieldMap = new();
	private readonly Dictionary<PropertyDef, PropertyDef> _propertyMap = new();
	private readonly Dictionary<EventDef, EventDef> _eventMap = new();
	private readonly Dictionary<Instruction, Instruction> _instructionMap = new();
	private readonly Dictionary<Local, Local> _localMap = new();

	public TypeDef Clone(TypeDef source, string newName)
	{
		var newType = new TypeDefUser(source.Namespace, newName, source.BaseType);
		RegisterType(source, newType);
		CopyType(source, newType);
		return newType;
	}

	private void RegisterType(TypeDef source, TypeDef newType) => _remapper.AddType(source, newType);

	private void CopyType(TypeDef source, TypeDef newType)
	{
		newType.Attributes = source.Attributes;
		if (source.ClassLayout is not null)
			newType.ClassLayout = new ClassLayoutUser(source.PackingSize, source.ClassSize);
		newType.HasSecurity = source.HasSecurity;

		foreach (var iface in source.Interfaces)
		{
			var newIface = new InterfaceImplUser(_remapper.RemapTypeDefOrRef(iface.Interface));
			CopyCustomAttributes(iface.CustomAttributes, newIface.CustomAttributes);
			newType.Interfaces.Add(newIface);
		}

		// Generic parameters must be copied before members so member signatures refer to the copies.
		CopyGenericParameters(source.GenericParameters, newType.GenericParameters, null, newType);

		foreach (var field in source.Fields)
			newType.Fields.Add(CloneField(field));
		foreach (var method in source.Methods)
			newType.Methods.Add(CloneMethod(method));
		foreach (var property in source.Properties)
			newType.Properties.Add(CloneProperty(property));
		foreach (var eventDef in source.Events)
			newType.Events.Add(CloneEvent(eventDef));
		foreach (var nestedType in source.NestedTypes)
		{
			var newNestedType = new TypeDefUser(nestedType.Namespace, nestedType.Name, nestedType.BaseType);
			RegisterType(nestedType, newNestedType);
			CopyType(nestedType, newNestedType);
			newType.NestedTypes.Add(newNestedType);
		}

		CopyCustomAttributes(source.CustomAttributes, newType.CustomAttributes);
		CopyDeclSecurities(source.DeclSecurities, newType.DeclSecurities);
	}

	private void CopyGenericParameters(IList<GenericParam> source, IList<GenericParam> target, MethodDef? ownerMethod, TypeDef? ownerType)
	{
		foreach (var gp in source)
		{
			var newGp = new GenericParamUser(gp.Number, gp.Flags, gp.Name)
			{
				HasReferenceTypeConstraint = gp.HasReferenceTypeConstraint,
				HasDefaultConstructorConstraint = gp.HasDefaultConstructorConstraint,
				HasNotNullableValueTypeConstraint = gp.HasNotNullableValueTypeConstraint,
			};
			if (gp.Kind is not null)
				newGp.Kind = _remapper.RemapTypeDefOrRef(gp.Kind);
			_remapper.AddGenericParam(gp, newGp);
			// Constraints refer to generic parameters, so add the generic param mapping first.
			target.Add(newGp);
			foreach (var constraint in gp.GenericParamConstraints)
			{
				if (constraint.Constraint is null)
					continue;
				var remapped = TryRemapGenericParamConstraint(constraint.Constraint);
				newGp.GenericParamConstraints.Add(new GenericParamConstraintUser(remapped));
			}
			CopyCustomAttributes(gp.CustomAttributes, newGp.CustomAttributes);
			_ = ownerMethod;
			_ = ownerType;
		}
	}

	private ITypeDefOrRef TryRemapGenericParamConstraint(ITypeDefOrRef constraint)
	{
		return _remapper.RemapTypeDefOrRef(constraint) ?? constraint;
	}

	public MethodDef CloneMethod(MethodDef source)
	{
		var newMethod = new MethodDefUser(source.Name, source.MethodSig?.Clone(), source.ImplAttributes, source.Attributes);
		_methodMap[source] = newMethod;

		// Generic parameters must be copied before the signature is remapped.
		CopyGenericParameters(source.GenericParameters, newMethod.GenericParameters, newMethod, null);
		if (newMethod.MethodSig is not null)
			RemapMethodSig(newMethod);

		foreach (var param in source.ParamDefs)
		{
			var newParam = new ParamDefUser(param.Name, param.Sequence, param.Attributes)
			{
				Constant = param.HasConstant ? new ConstantUser(param.Constant.Value, param.Constant.Type) : null,
			};
			if (param.HasFieldMarshal && param.MarshalType is not null)
				newParam.MarshalType = new MarshalType(param.MarshalType.NativeType);
			CopyCustomAttributes(param.CustomAttributes, newParam.CustomAttributes);
			newMethod.ParamDefs.Add(newParam);
		}

		CopyCustomAttributes(source.CustomAttributes, newMethod.CustomAttributes);
		CopyDeclSecurities(source.DeclSecurities, newMethod.DeclSecurities);
		CopyBody(source, newMethod);

		if (source.ImplMap is not null)
			newMethod.ImplMap = new ImplMapUser(source.ImplMap.Module, source.ImplMap.Name, source.ImplMap.Attributes);

		foreach (var ovr in source.Overrides)
		{
			var body = ovr.MethodBody is MethodDef bodyDef && _methodMap.TryGetValue(bodyDef, out var mappedBody) ? mappedBody : ovr.MethodBody;
			var decl = ovr.MethodDeclaration is MethodDef declDef && _methodMap.TryGetValue(declDef, out var mappedDecl) ? mappedDecl : ovr.MethodDeclaration;
			if (body is not null && decl is not null)
				newMethod.Overrides.Add(new MethodOverride(body, decl));
			else
				newMethod.Overrides.Add(ovr);
		}
		return newMethod;
	}

	private void RemapMethodSig(MethodDef method)
	{
		var sig = method.MethodSig!;
		sig.RetType = _remapper.Remap(sig.RetType) ?? sig.RetType;
		for (var i = 0; i < sig.Params.Count; i++)
			sig.Params[i] = _remapper.Remap(sig.Params[i]) ?? sig.Params[i];
	}

	public FieldDef CloneField(FieldDef source)
	{
		var sig = source.FieldSig is null ? null : new FieldSig(_remapper.Remap(source.FieldSig.Type) ?? source.FieldSig.Type);
		var newField = new FieldDefUser(source.Name, sig, source.Attributes);
		_fieldMap[source] = newField;

		if (source.HasConstant)
			newField.Constant = new ConstantUser(source.Constant.Value, source.Constant.Type);
		if (source.HasFieldMarshal && source.MarshalType is not null)
			newField.MarshalType = new MarshalType(source.MarshalType.NativeType);
		newField.FieldOffset = source.FieldOffset;
		if (source.HasFieldRVA)
		{
			newField.InitialValue = source.InitialValue?.ToArray();
			newField.RVA = source.RVA;
		}
		if (source.ImplMap is not null)
			newField.ImplMap = new ImplMapUser(source.ImplMap.Module, source.ImplMap.Name, source.ImplMap.Attributes);

		CopyCustomAttributes(source.CustomAttributes, newField.CustomAttributes);
		return newField;
	}

	public PropertyDef CloneProperty(PropertyDef source)
	{
		var newProperty = new PropertyDefUser(source.Name, source.PropertySig?.Clone(), source.Attributes);
		_propertyMap[source] = newProperty;
		if (newProperty.PropertySig is not null)
			RemapPropertySig(newProperty);
		var getter = RemapMethod(source.GetMethod);
		var setter = RemapMethod(source.SetMethod);
		if (getter is not null)
		{
			newProperty.GetMethod = getter;
			getter.IsGetter = true;
		}
		if (setter is not null)
		{
			newProperty.SetMethod = setter;
			setter.IsSetter = true;
		}
		foreach (var other in source.OtherMethods)
		{
			var mapped = RemapMethod(other);
			if (mapped is not null)
			{
				newProperty.OtherMethods.Add(mapped);
				mapped.IsOther = true;
			}
		}
		if (source.HasConstant)
			newProperty.Constant = new ConstantUser(source.Constant.Value, source.Constant.Type);
		CopyCustomAttributes(source.CustomAttributes, newProperty.CustomAttributes);
		return newProperty;
	}

	private void RemapPropertySig(PropertyDef property)
	{
		var sig = property.PropertySig!;
		sig.RetType = _remapper.Remap(sig.RetType) ?? sig.RetType;
		for (var i = 0; i < sig.Params.Count; i++)
			sig.Params[i] = _remapper.Remap(sig.Params[i]) ?? sig.Params[i];
	}

	public EventDef CloneEvent(EventDef source)
	{
		var newEvent = new EventDefUser(source.Name, _remapper.RemapTypeDefOrRef(source.EventType) ?? source.EventType, source.Attributes);
		_eventMap[source] = newEvent;
		var add = RemapMethod(source.AddMethod);
		if (add is not null)
		{
			newEvent.AddMethod = add;
			add.IsAddOn = true;
		}
		var remove = RemapMethod(source.RemoveMethod);
		if (remove is not null)
		{
			newEvent.RemoveMethod = remove;
			remove.IsRemoveOn = true;
		}
		var invoke = RemapMethod(source.InvokeMethod);
		if (invoke is not null)
		{
			newEvent.InvokeMethod = invoke;
			invoke.IsFire = true;
		}
		foreach (var other in source.OtherMethods)
		{
			var mapped = RemapMethod(other);
			if (mapped is not null)
			{
				newEvent.OtherMethods.Add(mapped);
				mapped.IsOther = true;
			}
		}
		CopyCustomAttributes(source.CustomAttributes, newEvent.CustomAttributes);
		return newEvent;
	}

	public MethodDef CloneMethodRenamed(MethodDef source, string newName)
	{
		var clone = CloneMethod(source);
		clone.Name = newName;
		return clone;
	}

	private void CopyBody(MethodDef source, MethodDef newMethod)
	{
		if (!source.HasBody)
			return;

		var body = source.Body;
		var newBody = new CilBody
		{
			MaxStack = body.MaxStack,
			InitLocals = body.InitLocals,
			KeepOldMaxStack = body.KeepOldMaxStack,
			LocalVarSigTok = body.LocalVarSigTok,
			HeaderSize = body.HeaderSize,
		};

		foreach (var local in body.Variables)
		{
			var newLocal = new Local(_remapper.Remap(local.Type) ?? local.Type, local.Name);
			_localMap[local] = newLocal;
			newBody.Variables.Add(newLocal);
		}

		var newInstructions = new List<Instruction>(body.Instructions.Count);
		foreach (var instr in body.Instructions)
		{
			var newInstr = new Instruction(instr.OpCode);
			_instructionMap[instr] = newInstr;
			newInstructions.Add(newInstr);
		}
		foreach (var instr in body.Instructions)
		{
			var newInstr = _instructionMap[instr];
			newInstr.Operand = RemapOperand(instr.Operand);
			newInstr.SequencePoint = instr.SequencePoint?.Clone();
		}
		foreach (var instr in newInstructions)
			newBody.Instructions.Add(instr);
		newBody.UpdateInstructionOffsets();

		foreach (var eh in body.ExceptionHandlers)
		{
			newBody.ExceptionHandlers.Add(new ExceptionHandler
			{
				HandlerType = eh.HandlerType,
				CatchType = _remapper.RemapTypeDefOrRef(eh.CatchType),
				TryStart = RemapInstruction(eh.TryStart),
				TryEnd = RemapInstruction(eh.TryEnd),
				FilterStart = RemapInstruction(eh.FilterStart),
				HandlerStart = RemapInstruction(eh.HandlerStart),
				HandlerEnd = RemapInstruction(eh.HandlerEnd),
			});
		}

		newMethod.Body = newBody;
	}

	private Instruction? RemapInstruction(Instruction? instr)
	{
		if (instr is null)
			return null;
		return _instructionMap.TryGetValue(instr, out var newInstr) ? newInstr : instr;
	}

	private MethodDef? RemapMethod(MethodDef? method)
	{
		if (method is null)
			return null;
		return _methodMap.TryGetValue(method, out var newMethod) ? newMethod : method;
	}

	private object? RemapOperand(object? operand)
	{
		switch (operand)
		{
		case null:
			return null;
		case Instruction instr:
			return RemapInstruction(instr);
		case IList<Instruction> instructions:
			return instructions.Select(a => RemapInstruction(a)!).ToArray();
		case Local local:
			return _localMap.TryGetValue(local, out var newLocal) ? newLocal : local;
		case MethodDef method:
			return RemapMethod(method);
		case FieldDef field:
			return _fieldMap.TryGetValue(field, out var newField) ? newField : field;
		case PropertyDef property:
			return _propertyMap.TryGetValue(property, out var newProperty) ? newProperty : property;
		case EventDef eventDef:
			return _eventMap.TryGetValue(eventDef, out var newEvent) ? newEvent : eventDef;
		case TypeDef type:
			return _remapper.RemapTypeDefOrRef(type);
		case TypeSpec typeSpec:
			return _remapper.RemapTypeDefOrRef(typeSpec);
		case MemberRef memberRef:
			if (memberRef.Class is TypeDef refType && _remapper.RemapTypeDefOrRef(refType) is { } mappedType && !ReferenceEquals(mappedType, refType))
				return new MemberRefUser(memberRef.Module, memberRef.Name, memberRef.MethodSig, mappedType);
			return memberRef;
		case MethodSpec methodSpec:
		{
			var method = methodSpec.Method;
			if (method is MethodDef methodDef)
				method = RemapMethod(methodDef);
			if (method is not IMethodDefOrRef methodDefOrRef)
				return methodSpec;
			var sig = methodSpec.GenericInstMethodSig.Clone();
			for (var i = 0; i < sig.GenericArguments.Count; i++)
				sig.GenericArguments[i] = _remapper.Remap(sig.GenericArguments[i]) ?? sig.GenericArguments[i];
			return new MethodSpecUser(methodDefOrRef, sig);
		}
		default:
			return operand;
		}
	}

	private void CopyCustomAttributes(IList<CustomAttribute> source, IList<CustomAttribute> target)
	{
		foreach (var ca in source)
		{
			if (ca.RawData is not null)
			{
				target.Add(new CustomAttribute(ca.Constructor, ca.RawData));
				continue;
			}
			var args = new List<CAArgument>(ca.ConstructorArguments.Count);
			foreach (var arg in ca.ConstructorArguments)
				args.Add(new CAArgument(_remapper.Remap(arg.Type) ?? arg.Type, _remapper.RemapValue(arg.Value)));
			var namedArgs = new List<CANamedArgument>(ca.NamedArguments.Count);
			foreach (var arg in ca.NamedArguments)
			{
				namedArgs.Add(new CANamedArgument(arg.IsField, _remapper.Remap(arg.Type) ?? arg.Type, arg.Name,
					new CAArgument(_remapper.Remap(arg.Argument.Type) ?? arg.Argument.Type, _remapper.RemapValue(arg.Argument.Value))));
			}
			target.Add(new CustomAttribute(ca.Constructor, args, namedArgs));
		}
	}

	private void CopyDeclSecurities(IList<DeclSecurity> source, IList<DeclSecurity> target)
	{
		foreach (var ds in source)
		{
			var securityAttrs = new List<SecurityAttribute>();
			foreach (var sa in ds.SecurityAttributes)
			{
				var namedArgs = new List<CANamedArgument>();
				foreach (var na in sa.NamedArguments)
				{
					namedArgs.Add(new CANamedArgument(na.IsField, na.Type, na.Name,
						new CAArgument(na.Argument.Type, _remapper.RemapValue(na.Argument.Value))));
				}
				securityAttrs.Add(new SecurityAttribute(sa.AttributeType, namedArgs));
			}
			var copy = new DeclSecurityUser(ds.Action, securityAttrs);
			CopyCustomAttributes(ds.CustomAttributes, copy.CustomAttributes);
			target.Add(copy);
		}
	}
}

/// <summary>
/// Creates new type signatures where copied types and generic parameters are replaced with copies.
/// Adapted from dnSpy AsmEditor Duplication/TypeSigRemapper.cs (GPLv3).
/// </summary>
internal sealed class TypeSigRemapper
{
	private readonly Dictionary<TypeDef, TypeDef> _typeMap = new();
	private readonly Dictionary<GenericParam, GenericParam> _genericParamMap = new();

	public void AddType(TypeDef source, TypeDef target) => _typeMap[source] = target;
	public void AddGenericParam(GenericParam source, GenericParam target) => _genericParamMap[source] = target;
	public bool IsCopiedType(TypeDef type) => _typeMap.ContainsKey(type);

	public TypeSig? Remap(TypeSig? sig)
	{
		switch (sig)
		{
		case null:
			return null;
		case GenericSig generic:
			return RemapGenericParam(generic);
		case GenericInstSig gi:
			return new GenericInstSig((ClassOrValueTypeSig)Remap(gi.GenericType)!, gi.GenericArguments.Select(a => Remap(a)!).ToArray());
		case SZArraySig sz:
			return new SZArraySig(Remap(sz.Next)!);
		case ArraySig arr:
			return new ArraySig(Remap(arr.Next)!, arr.Rank, arr.Sizes, arr.LowerBounds);
		case ByRefSig br:
			return new ByRefSig(Remap(br.Next)!);
		case PtrSig ptr:
			return new PtrSig(Remap(ptr.Next)!);
		case PinnedSig pin:
			return new PinnedSig(Remap(pin.Next)!);
		case CModOptSig cmodOpt:
			return new CModOptSig(RemapTypeDefOrRef(cmodOpt.Modifier) ?? cmodOpt.Modifier, Remap(cmodOpt.Next)!);
		case CModReqdSig cmodReqd:
			return new CModReqdSig(RemapTypeDefOrRef(cmodReqd.Modifier) ?? cmodReqd.Modifier, Remap(cmodReqd.Next)!);
		case ClassSig cls:
			return new ClassSig(RemapTypeDefOrRef(cls.TypeDefOrRef)!);
		case ValueTypeSig vt:
			return new ValueTypeSig(RemapTypeDefOrRef(vt.TypeDefOrRef)!);
		case CorLibTypeSig cls:
			return cls;
		case TypeDefOrRefSig tdr:
			return new ClassSig(RemapTypeDefOrRef(tdr.TypeDefOrRef)!);
		default:
			return sig;
		}
	}

	private TypeSig RemapGenericParam(GenericSig sig)
	{
		var gp = sig.GenericParam;
		if (gp is null || !_genericParamMap.TryGetValue(gp, out var newGp))
			return sig;
		if (newGp.DeclaringMethod is not null)
			return new GenericMVar(newGp.Number, newGp.DeclaringMethod);
		if (newGp.DeclaringType is not null)
			return new GenericVar(newGp.Number, newGp.DeclaringType);
		return sig;
	}

	public ITypeDefOrRef? RemapTypeDefOrRef(ITypeDefOrRef? type)
	{
		switch (type)
		{
		case null:
			return null;
		case TypeDef td:
			return _typeMap.TryGetValue(td, out var newTd) ? newTd : td;
		case TypeSpec ts:
			return new TypeSpecUser(Remap(ts.TypeSig)!);
		default:
			return type;
		}
	}

	public object? RemapValue(object? value)
	{
		switch (value)
		{
		case TypeSig sig:
			return Remap(sig);
		case TypeDef td:
			return RemapTypeDefOrRef(td);
		case TypeSpec ts:
			return RemapTypeDefOrRef(ts);
		default:
			return value;
		}
	}
}
