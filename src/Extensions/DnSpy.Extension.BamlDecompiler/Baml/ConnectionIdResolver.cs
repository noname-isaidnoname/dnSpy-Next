/*
	Lightweight IL scan for WPF generated Connect(int, object) methods.
	Recovers x:Name fields and event handler attachments from connection ids.
*/

using System;
using System.Collections.Generic;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace DnSpy.Extension.BamlDecompiler.Baml;

sealed class ConnectionIdInfo
{
	public string? Name { get; set; }
	public string? EventName { get; set; }
	public string? HandlerName { get; set; }
}

sealed class ConnectionIdResolver
{
	readonly TypeDef typeDef;
	readonly ModuleDef? module;

	public ConnectionIdResolver(TypeDef typeDef, ModuleDef? module)
	{
		this.typeDef = typeDef;
		this.module = module;
	}

	public Dictionary<uint, ConnectionIdInfo> Resolve()
	{
		var result = new Dictionary<uint, ConnectionIdInfo>();
		foreach (var method in typeDef.Methods) {
			if (method.Body is null || method.MethodSig is null || method.MethodSig.Params.Count != 2)
				continue;
			var name = method.Name?.String ?? "";
			if (!name.Equals("Connect", StringComparison.Ordinal) && !name.EndsWith(".Connect", StringComparison.Ordinal))
				continue;
			try {
				AnalyzeMethod(method, result);
			}
			catch {
				// Ignore malformed / unusual IL; decompilation continues with comments.
			}
		}
		return result;
	}

	void AnalyzeMethod(MethodDef method, Dictionary<uint, ConnectionIdInfo> result)
	{
		var ins = method.Body.Instructions;
		if (ins.Count == 0)
			return;

		bool foundSwitch = false;
		var caseStarts = new HashSet<Instruction>();

		for (int i = 0; i < ins.Count; i++) {
			var instr = ins[i];
			if (instr.OpCode == OpCodes.Switch && instr.Operand is Instruction[] targets) {
				foundSwitch = true;
				int baseVal = 0;
				if (i >= 2 && ins[i - 1].OpCode == OpCodes.Sub && ins[i - 2].IsLdcI4())
					baseVal = ins[i - 2].GetLdcI4Value();
				else if (i >= 1 && ins[i - 1].IsLdcI4() && (i >= 2 && (ins[i - 2].OpCode == OpCodes.Sub || ins[i - 2].OpCode == OpCodes.Add)))
					baseVal = ins[i - 2].OpCode == OpCodes.Sub ? ins[i - 1].GetLdcI4Value() : -ins[i - 1].GetLdcI4Value();
				foreach (var t in targets)
					caseStarts.Add(t);
			}
		}

		// Parse switch targets first.
		for (int i = 0; i < ins.Count; i++) {
			var instr = ins[i];
			if (instr.OpCode != OpCodes.Switch || instr.Operand is not Instruction[] targets)
				continue;
			int baseVal = 0;
			if (i >= 2 && ins[i - 1].OpCode == OpCodes.Sub && ins[i - 2].IsLdcI4())
				baseVal = ins[i - 2].GetLdcI4Value();
			else if (i >= 2 && ins[i - 2].OpCode == OpCodes.Sub && ins[i - 2].GetLdcI4Value() == 1 && ins[i - 1].IsLdcI4()) {
				// uncommon form: already handled above mostly
			}
			for (int k = 0; k < targets.Length; k++) {
				uint connId = unchecked((uint)(baseVal + k));
				if (connId == 0)
					connId = (uint)k;
				var info = ParseCase(targets[k], ins, caseStarts);
				if (info is not null && (info.Name is not null || info.EventName is not null))
					Merge(result, connId, info);
			}
		}

		// Parse if/else chains: ldarg.1; ldc.i4 N; beq/bne.un target
		for (int i = 0; i + 2 < ins.Count; i++) {
			if (!IsConnectionIdLoad(ins[i]))
				continue;
			if (!ins[i + 1].IsLdcI4())
				continue;
			int connId = ins[i + 1].GetLdcI4Value();
			var branch = ins[i + 2];
			var op = branch.OpCode;
			if (op == OpCodes.Beq || op == OpCodes.Beq_S) {
				if (branch.Operand is Instruction target) {
					var info = ParseCase(target, ins, caseStarts);
					if (info is not null && (info.Name is not null || info.EventName is not null))
						Merge(result, (uint)connId, info);
				}
			}
			else if (op == OpCodes.Bne_Un || op == OpCodes.Bne_Un_S) {
				if (i + 3 < ins.Count) {
					var info = ParseCase(ins[i + 3], ins, caseStarts);
					if (info is not null && (info.Name is not null || info.EventName is not null))
						Merge(result, (uint)connId, info);
				}
			}
		}

		_ = foundSwitch;
	}

	static bool IsConnectionIdLoad(Instruction instr)
	{
		if (instr.OpCode == OpCodes.Ldarg_1)
			return true;
		if (instr.OpCode == OpCodes.Ldarg && instr.Operand is Parameter p && p.Index == 1)
			return true;
		return false;
	}

	static bool IsTargetLoad(Instruction instr)
	{
		if (instr.OpCode == OpCodes.Ldarg_2)
			return true;
		if (instr.OpCode == OpCodes.Ldarg && instr.Operand is Parameter p && p.Index == 2)
			return true;
		return false;
	}

	ConnectionIdInfo? ParseCase(Instruction start, IList<Instruction> ins, HashSet<Instruction> caseStarts)
	{
		int startIdx = ins.IndexOf(start);
		if (startIdx < 0)
			return null;
		var info = new ConnectionIdInfo();
		IField? lastStaticField = null;
		IMethod? lastHandler = null;
		var castTypes = new Stack<string>();
		bool sawTarget = false;

		for (int i = startIdx; i < ins.Count && i < startIdx + 256; i++) {
			var instr = ins[i];
			if (i != startIdx && caseStarts.Contains(instr))
				break;

			var op = instr.OpCode;
			if (op == OpCodes.Ret || op == OpCodes.Leave || op == OpCodes.Leave_S ||
				op == OpCodes.Throw || op == OpCodes.Endfinally)
				break;
			if (i != startIdx && (op == OpCodes.Br || op == OpCodes.Br_S)) {
				// Follow simple branch within the case if it's not a jump to the default case.
				if (instr.Operand is Instruction target) {
					int ti = ins.IndexOf(target);
					if (ti > startIdx && ti < startIdx + 256 && !caseStarts.Contains(target)) {
						i = ti - 1;
						continue;
					}
				}
				break;
			}

			if (IsTargetLoad(instr))
				sawTarget = true;
			if (op == OpCodes.Castclass && instr.Operand is ITypeDefOrRef castType)
				castTypes.Push(castType.FullName);
			if (op == OpCodes.Stfld && instr.Operand is IField field) {
				if (field.DeclaringType?.FullName == typeDef.FullName &&
					!field.Name.String.Contains("contentLoaded", StringComparison.OrdinalIgnoreCase) &&
					field.Name.String != "_contentLoaded") {
					info.Name ??= field.Name;
				}
				if (info.EventName is null && castTypes.Count > 0 && IsEventLike(field.Name.String)) {
					// Field notifications for control fields: don't treat as event.
					_ = field;
				}
			}
			if (op == OpCodes.Ldsfld && instr.Operand is IField sf)
				lastStaticField = sf;
			if (op == OpCodes.Ldftn && instr.Operand is IMethod hm) {
				lastHandler = hm;
				if (info.EventName is not null && info.HandlerName is null)
					info.HandlerName = hm.Name;
			}
			if (op == OpCodes.Ldftn && instr.Operand is MethodDef md) {
				lastHandler = md;
				if (info.EventName is not null && info.HandlerName is null)
					info.HandlerName = md.Name;
			}
			if (op == OpCodes.Call || op == OpCodes.Callvirt) {
				if (instr.Operand is IMethod called) {
					var calledName = called.Name.String;
					if (calledName.StartsWith("add_", StringComparison.Ordinal) && lastHandler is not null) {
						info.EventName ??= calledName[4..];
						info.HandlerName ??= lastHandler.Name;
					}
					else if (calledName == "AddHandler" && lastHandler is not null) {
						string? evName = null;
						if (lastStaticField is not null) {
							evName = lastStaticField.Name.String;
							if (evName.EndsWith("Event", StringComparison.Ordinal) && evName.Length > 5)
								evName = evName[..^5];
						}
						if (!string.IsNullOrEmpty(evName)) {
							info.EventName ??= evName;
							info.HandlerName ??= lastHandler.Name;
						}
					}
					else if (calledName == "set_Event" && lastStaticField is not null) {
						var evName = lastStaticField.Name.String;
						if (evName.EndsWith("Event", StringComparison.Ordinal) && evName.Length > 5)
							evName = evName[..^5];
						info.EventName ??= evName;
						if (lastHandler is not null)
							info.HandlerName ??= lastHandler.Name;
					}
					else if (calledName == "set_Handler" && lastHandler is not null) {
						info.HandlerName ??= lastHandler.Name;
					}
				}
			}
		}

		if (info.EventName is not null && info.HandlerName is null && lastHandler is not null)
			info.HandlerName = lastHandler.Name;
		if (!sawTarget && info.Name is null && info.EventName is null)
			return null;
		return info;
	}

	static bool IsEventLike(string name) => name.Contains("Event", StringComparison.Ordinal) || name.EndsWith("Changed", StringComparison.Ordinal);

	static void Merge(Dictionary<uint, ConnectionIdInfo> result, uint id, ConnectionIdInfo info)
	{
		if (!result.TryGetValue(id, out var existing)) {
			result[id] = info;
			return;
		}
		existing.Name ??= info.Name;
		existing.EventName ??= info.EventName;
		existing.HandlerName ??= info.HandlerName;
	}

	public ModuleDef? Module => module;
}
