using System.Text;
using DnSpy.Core;

namespace DnSpy.Cli;

internal static class Program
{
	public static int Main(string[] args)
	{
		try
		{
			Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
		}
		catch
		{
			// Some redirected/headless hosts do not allow changing the console encoding.
		}

		try
		{
			return Run(args);
		}
		catch (CliUsageException ex)
		{
			Console.Error.WriteLine($"error: {ex.Message}");
			Console.Error.WriteLine("Run 'dnspy-cli --help' for usage.");
			DumpDebug(ex);
			return 2;
		}
		catch (Exception ex)
		{
			Console.Error.WriteLine($"error: {ex.Message}");
			DumpDebug(ex);
			return 1;
		}
	}

	private static int Run(string[] args)
	{
		if (args.Length == 0 || args[0] is "--help" or "-h" or "help")
		{
			WriteHelp();
			return 0;
		}
		if (args[0] is "--version" or "-V")
		{
			WriteVersion();
			return 0;
		}

		// Global --extension-directory option may appear before or after the command.
		var filtered = new List<string>(args.Length);
		for (var i = 0; i < args.Length; i++)
		{
			var a = args[i];
			if (a == "--extension-directory")
			{
				if (i + 1 >= args.Length)
					throw new CliUsageException("Option '--extension-directory' requires a directory path.");
				CliExtensions.ExtraDirectory = args[++i];
				continue;
			}
			if (a.StartsWith("--extension-directory=", StringComparison.Ordinal))
			{
				CliExtensions.ExtraDirectory = a["--extension-directory=".Length..];
				continue;
			}
			filtered.Add(a);
		}
		args = filtered.ToArray();
		if (args.Length == 0)
		{
			WriteHelp();
			return 0;
		}

		var command = args[0];
		var rest = args.Skip(1).ToArray();
		if (command == "mcp")
			return McpCommand.Run(rest);
		// Extension discovery is lazy (only commands that use extensions initialize the host).
		if (rest.Any(a => a is "--help" or "-h"))
		{
			WriteHelp();
			return 0;
		}

		return command switch
		{
			"info" => Commands.Info(rest),
			"list" => Commands.List(rest),
			"decompile" => Commands.Decompile(rest, DecompilerLanguage.CSharp),
			"il" => Commands.Decompile(rest, DecompilerLanguage.IL),
			"metadata" => Commands.Metadata(rest),
			"search" => Commands.Search(rest),
			"analyze" => Commands.Analyze(rest),
			"export" => Commands.Export(rest),
			"tokens" => Commands.Tokens(rest),
			"mcp" => McpCommand.Run(rest),
			_ when command.StartsWith("-", StringComparison.Ordinal) ||
				   File.Exists(command) || Directory.Exists(command) ||
				   command.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
				   command.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
				   command.EndsWith(".netmodule", StringComparison.OrdinalIgnoreCase) ||
				   command.Contains('*') || command.Contains('?') => Commands.Legacy(args),
			_ => throw new CliUsageException($"Unknown command '{command}'."),
		};
	}

	internal static string AppVersion => ProductInfo.Version;

	private static void WriteVersion()
	{
		Console.WriteLine($"dnspy-cli {AppVersion} (dnSpy Next) · .NET {Environment.Version.Major} · {DecompilerService.Version}");
	}

	private static void WriteHelp()
	{
		Console.WriteLine("""
dnspy-cli 1.0.0 — headless command-line interface for dnSpy Next

USAGE
  dnspy-cli <command> <assembly> [options]
  dnspy-cli --help | --version

COMMANDS
  info <assembly> [--json]
      Show assembly summary: version, runtime, architecture, MVID, table counts,
      references, resources, entry point and target framework.

  list <assembly> [--types | --members] [--namespace <ns>] [--search <substr>]
      List types (default) or members, sorted by full name. --namespace matches the
      namespace exactly or a parent namespace prefix; --search filters case-insensitively.

  decompile <assembly> (--type <Namespace.Type> | --method <Namespace.Type::Method> | --field <T::F> |
            --property <T::P> | --event <T::E> | --token <0x...> | --whole)
            [-l csharp|vb|il] [--spaces N] [--option key=value] [legacy decompiler flags] [-o <file>]
      Decompile an entity or the whole module to C#, Visual Basic or IL.

  il <assembly> (--type <Namespace.Type> | --method <Namespace.Type::Method> | --field <T::F> |
            --property <T::P> | --event <T::E> | --token <0x...> | --whole) [-o <file>]
      Disassemble an entity or the whole module to IL.

  metadata <assembly> [-o <file>]
      Write the full metadata overview.

  search <assembly> <query> [--kind all|types|members|strings] [--case] [--regex] [--whole] [--limit N] [--json]
      Search types, members and user strings in the assembly.

  analyze <assembly> <target> [--json]
      Analyze a type (<Namespace.Type>) or member (<Namespace.Type>::<Member>):
      callers, callees, field accesses, type references and relationships.

  export <assembly-or-dir-or-glob ...> -o <directory> [--lang csharp|vb]
         [--sdk-project] [--no-sln] [--sln-name <name>] [--slnx] [--vs <year>]
         [--project-guid <guid>] [--no-resources] [--no-resx] [--no-baml] [--no-stdlib]
         [-r | --recursive] [--threads N] [--spaces N] [--option key=value]
         [--asm-path <dir>...] [--user-gac <paths> | --no-gac] [--gac-file <assembly>...]
         [legacy decompiler flags]
      Export assemblies/directories/wildcard patterns as a decompiled C# or Visual Basic
      project/solution. --threads limits parallel project decompilation (<= 0 uses the
      processor count). Legacy aliases --output-dir, --sdk-project, --no-sln, --sln-name,
      --slnx, --vs, --project-guid, --no-resources, --no-resx, --no-baml, --no-stdlib,
      --recursive, --no-color and baseline-style target-less invocations are supported.

  tokens <assembly> [--type <Namespace.Type>]
      List metadata tokens for all types, or the members of one type.

  mcp [--quiet] [--preload <path>]... [--env NAME=VALUE]... [--profile <dir>] [assembly-or-directory ...]
      Run the Model Context Protocol (MCP) server over stdio. Reads newline-delimited
      JSON-RPC 2.0 requests on stdin and writes single-line responses on stdout; no
      banners or status lines are printed to stdout. Positional paths and --preload
      paths are preloaded into the workspace; --env sets an environment variable;
      --profile selects the CLI profile directory. See 'dnspy-cli mcp --help'. The
      desktop app also exposes an in-app Streamable HTTP/SSE MCP server
      (Settings > MCP Server).

GLOBAL OPTIONS
  --asm-path <directory>   Extra directory used to resolve referenced assemblies (repeatable;
                           all commands except mcp).
  -h, --help               Show help.
  --version                Show version.
  -o, --output <path>      Write output to a file (where supported).

DECOMPILER OPTIONS
  -l, --lang <name>        Output language: csharp, vb / "Visual Basic", il, or a baseline
                           C#/VB/IL decompiler GUID.
  --spaces N               Indent width in spaces (0 uses tabs; default tabs).
  --threads N              Export worker threads (<= 0 uses Environment.ProcessorCount).
  --gac-file <assembly>    Load an assembly by name from classic .NET Framework/Mono GAC or
                           --user-gac directories (decompile/il/export).
  --user-gac <paths>       Extra user GAC/search directories (platform path separator or repeated).
  --no-gac                 Disable system classic GAC lookup.
  --option key=value       Set any DecompilerPreferences property (hyphens/case ignored,
                           e.g. --option SortMembers=true or --option HexadecimalNumbers=1).
  Legacy dnSpy.Console flags are also accepted for decompile/il/export, including:
    --member-order mpeft, --max-array-elems N, --max-string-length N,
    --tokens / --no-tokens, --xml-doc / --no-xml-doc, --sort-members, --show-all,
    --hex, --src-order, --one-ca-per-line, --internal-modifier-type,
    --private-modifier-member, and the C#/VB flags --anon-methods, --expr-trees,
    --async, --yield, --auto-props, --auto-events, --using-stmt, --foreach-stmt,
    --lock-stmt, --switch-string, --using-decl, --query-expr, --ambig-full-names,
    --full-names, --use-debug-syms, --obj-inits, --remove-emtpy-ctors,
    --inc-dec, --make-assign-expr, --always-create-ex-var, --system-first,
    --sort-custom-attrs, --field-initializers, --remove-new-delegate-class,
    --emit-calli-as-invoke, --insert-parentheses-for-readability (each boolean also
    accepts --no- / --dont-); IL adds --comments, --bytes, --pdb-info.
  --no-color and -r/--recursive (export) are accepted as baseline compatibility flags.

TARGET SYNTAX
  -t, --type  Namespace.Type, nested as Namespace.Outer+Inner or Namespace.Outer/Inner,
              or a unique simple type name.
  --md        Baseline alias for --token.
  --method    Namespace.Type::MethodName or Namespace.Type::MethodName(ParamType, ...)
              or Namespace.Type::0x06000001.
  --field     Namespace.Type::FieldName or Namespace.Type::0x04000001.
  --property  Namespace.Type::PropertyName or Namespace.Type::0x17000001.
  --event     Namespace.Type::EventName or Namespace.Type::0x14000001.
  --token     Decimal or 0x-prefixed metadata token (e.g. 0x02000002, 0x06000001).
  <target>    Namespace.Type or Namespace.Type::MemberName (with optional signature).
  Member tokens after Type:: must belong to that declaring type and the requested kind.

EXIT CODES
  0  Success
  1  Operation error (missing file, target not found, export failure, ...)
  2  Usage error

ENVIRONMENT
  DNSPY_DEBUG=1   Print exception details (stack traces) to stderr on failure.

EXAMPLES
  dnspy-cli info DnSpy.SampleLibrary.dll --json
  dnspy-cli list DnSpy.SampleLibrary.dll --members --namespace DnSpy.SampleLibrary
  dnspy-cli decompile DnSpy.SampleLibrary.dll --type DnSpy.SampleLibrary.TaskBoard
  dnspy-cli il DnSpy.SampleLibrary.dll --method DnSpy.SampleLibrary.TaskBoard::Classify
  dnspy-cli search DnSpy.SampleLibrary.dll TaskBoard
  dnspy-cli search DnSpy.SampleLibrary.dll "critical:" --kind strings
  dnspy-cli analyze DnSpy.SampleLibrary.dll DnSpy.SampleLibrary.TaskBoard::BuildReportAsync
  dnspy-cli metadata DnSpy.SampleLibrary.dll -o /tmp/sample-metadata.txt
  dnspy-cli tokens DnSpy.SampleLibrary.dll --type DnSpy.SampleLibrary.TaskBoard
  dnspy-cli export DnSpy.SampleLibrary.dll -o /tmp/sample-export
  dnspy-cli mcp

JSON OUTPUT
  info --json     name, version, path, moduleName, assemblyFullName, runtimeVersion,
                  architecture, moduleKind, mvid, fileSize, typeCount, methodCount, fieldCount,
                  propertyCount, eventCount, referenceCount, resourceCount, hasStrongName,
                  hasDebugDirectory, entryPoint, targetFramework.
  search --json   { totalCount, elapsedMs, truncated, error, results: [{ assembly, kind,
                    token, title, subtitle, detail }] }
  analyze --json  { target, summary, elapsedMs, groups: [{ title, count, items: [{ kind,
                    title, subtitle, token, assembly, isLocal }] }] }
""".Replace("dnspy-cli 1.0.0", $"dnspy-cli {AppVersion}"));
	}

	private static void DumpDebug(Exception ex)
	{
		if (string.Equals(Environment.GetEnvironmentVariable("DNSPY_DEBUG"), "1", StringComparison.Ordinal))
			Console.Error.WriteLine(ex.ToString());
	}
}
