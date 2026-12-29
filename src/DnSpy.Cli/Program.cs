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
		try { CliExtensions.GetHost(); } catch { }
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

  decompile <assembly> (--type <Namespace.Type> | --method <Namespace.Type::Method> | --token <0x...> | --whole) [-o <file>]
      Decompile an entity or the whole module to C#.

  il <assembly> (--type <Namespace.Type> | --method <Namespace.Type::Method> | --token <0x...> | --whole) [-o <file>]
      Disassemble an entity or the whole module to IL.

  metadata <assembly> [-o <file>]
      Write the full metadata overview.

  search <assembly> <query> [--kind all|types|members|strings] [--case] [--regex] [--whole] [--limit N] [--json]
      Search types, members and user strings in the assembly.

  analyze <assembly> <target> [--json]
      Analyze a type (<Namespace.Type>) or member (<Namespace.Type>::<Member>):
      callers, callees, field accesses, type references and relationships.

  export <assembly> -o <directory> [--no-resources]
      Export the assembly as a decompiled C# project into an empty/new directory.

  tokens <assembly> [--type <Namespace.Type>]
      List metadata tokens for all types, or the members of one type.

  mcp
      Run the Model Context Protocol (MCP) server over stdio. Reads newline-delimited
      JSON-RPC 2.0 requests on stdin and writes single-line responses on stdout; no
      banners or status lines are printed to stdout.

GLOBAL OPTIONS
  --asm-path <directory>   Extra directory used to resolve referenced assemblies (repeatable).
  -h, --help               Show help.
  --version                Show version.
  -o, --output <path>      Write output to a file (where supported).

TARGET SYNTAX
  --type     Namespace.Type, nested as Namespace.Outer+Inner or Namespace.Outer/Inner,
             or a unique simple type name.
  --method   Namespace.Type::MethodName or Namespace.Type::MethodName(ParamType, ...)
             or Namespace.Type::0x06000001.
  --token    Decimal or 0x-prefixed metadata token (e.g. 0x02000002, 0x06000001).
  <target>   Namespace.Type or Namespace.Type::MemberName (with optional signature).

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
