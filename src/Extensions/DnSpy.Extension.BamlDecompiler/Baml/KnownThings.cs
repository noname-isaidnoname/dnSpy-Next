/*
	Copyright (c) 2015 Ki

	Permission is hereby granted, free of charge, to any person obtaining a copy
	of this software and associated documentation files (the "Software"), to deal
	in the Software without restriction, including without limitation the rights
	to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
	copies of the Software, and to permit persons to whom the Software is
	furnished to do so, subject to the following conditions:

	The above copyright notice and this permission notice shall be included in
	all copies or substantial portions of the Software.

	THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
	IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
	FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
	AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
	LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
	OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN
	THE SOFTWARE.
*/

using System.Collections.Generic;

namespace DnSpy.Extension.BamlDecompiler.Baml;

// Lightweight, metadata-free version of dnSpy.BamlDecompiler's KnownThings tables.
// The generated tables (KnownThings.g.cs) only need the assembly/type/member names
// to emit XAML, so we do not try to resolve the real WPF assemblies on disk.

sealed class KnownAssembly
{
	public string FullName { get; }
	public string Name { get; }

	public KnownAssembly(string fullName)
	{
		FullName = fullName;
		var comma = fullName.IndexOf(',');
		Name = (comma >= 0 ? fullName[..comma] : fullName).Trim();
	}

	public override string ToString() => FullName;
}

sealed class KnownType
{
	public KnownAssembly Assembly { get; }
	public string Namespace { get; }
	public string Name { get; }

	public KnownType(KnownAssembly assembly, string ns, string name)
	{
		Assembly = assembly;
		Namespace = ns ?? string.Empty;
		Name = name;
	}

	public string FullName => Namespace.Length == 0 ? Name : Namespace + "." + Name;

	public override string ToString() => FullName;
}

sealed class KnownMember
{
	public KnownTypes Parent { get; }
	public KnownType DeclaringType { get; }
	public string Name { get; }
	public KnownType Type { get; }

	public KnownMember(KnownTypes parent, KnownType declaringType, string name, KnownType type)
	{
		Parent = parent;
		DeclaringType = declaringType;
		Name = name;
		Type = type;
	}
}

sealed partial class KnownThings
{
	readonly Dictionary<int, KnownAssembly> assemblies = new();
	readonly Dictionary<KnownTypes, KnownType> types = new();
	readonly Dictionary<KnownMembers, KnownMember> members = new();
	readonly Dictionary<int, (string TypeName, string KeyName, string PropertyName)> resources = new();
	readonly Dictionary<short, string> strings = new();

	public KnownThings()
	{
		InitAssemblies();
		InitTypes();
		InitMembers();
		InitStrings();
		InitResources();
	}

	KnownAssembly InitAssembly(string asmFullName) => new(asmFullName);
	KnownType InitType(KnownAssembly assembly, string ns, string name) => new(assembly, ns, name);
	KnownMember InitMember(KnownTypes parent, string name, KnownType type) => new(parent, types[parent], name, type);

	public KnownAssembly PresentationFrameworkAssembly => assemblies[4];

	public KnownType? GetType(KnownTypes id) => types.TryGetValue(id, out var type) ? type : null;
	public KnownMember? GetMember(KnownMembers id) => members.TryGetValue(id, out var member) ? member : null;
	public string? GetString(short id) => strings.TryGetValue(id, out var value) ? value : null;
	public (string TypeName, string KeyName, string PropertyName) GetResource(int id) =>
		resources.TryGetValue(id, out var value) ? value : default;
}
