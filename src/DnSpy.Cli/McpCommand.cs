using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DnSpy.Extension.Mcp;

namespace DnSpy.Cli;

internal static class McpCommand
{
	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		WriteIndented = false,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
	};

	public static int Run(string[] args)
	{
		var quiet = false;
		var preload = new List<string>();
		var i = 0;
		while (i < args.Length)
		{
			var arg = args[i];
			if (arg is "--help" or "-h")
			{
				WriteHelp();
				return 0;
			}
			if (arg is "--version" or "-V")
			{
				Console.WriteLine($"dnspy-cli mcp {McpDispatcher.ServerVersion} (dnSpy Next MCP)");
				return 0;
			}
			if (arg == "--quiet" || arg == "-q")
			{
				quiet = true;
				i++;
				continue;
			}
			if (arg == "--preload")
			{
				if (i + 1 >= args.Length)
					throw new CliUsageException("Option '--preload' requires a path.");
				preload.Add(args[i + 1]);
				i += 2;
				continue;
			}
			if (arg.StartsWith("--preload=", StringComparison.Ordinal))
			{
				preload.Add(arg["--preload=".Length..]);
				i++;
				continue;
			}
			if (arg == "--env")
			{
				if (i + 1 >= args.Length)
					throw new CliUsageException("Option '--env' requires NAME=VALUE.");
				ApplyEnvironment(args[i + 1]);
				i += 2;
				continue;
			}
			if (arg.StartsWith("--env=", StringComparison.Ordinal))
			{
				ApplyEnvironment(arg["--env=".Length..]);
				i++;
				continue;
			}
			if (arg == "--profile")
			{
				if (i + 1 >= args.Length)
					throw new CliUsageException("Option '--profile' requires a directory path.");
				CliExtensions.ProfileDirectory = args[i + 1];
				i += 2;
				continue;
			}
			if (arg.StartsWith("--profile=", StringComparison.Ordinal))
			{
				CliExtensions.ProfileDirectory = arg["--profile=".Length..];
				i++;
				continue;
			}
			if (arg.StartsWith("-", StringComparison.Ordinal))
				throw new CliUsageException($"Unknown option '{arg}' for 'mcp'. Run 'dnspy-cli mcp --help' for usage.");
			preload.Add(arg);
			i++;
		}

		try
		{
			var host = CliExtensions.GetHost();
			host.Quiet = true;
		}
		catch { }

		using var tools = new McpToolService();
		if (preload.Count > 0)
		{
			try
			{
				var paths = new JsonArray();
				foreach (var path in preload)
					paths.Add(path);
				var argsObj = new JsonObject();
				argsObj["paths"] = paths;
				tools.InvokeAsync("open_files", argsObj).GetAwaiter().GetResult();
			}
			catch (Exception ex)
			{
				if (!quiet)
					Console.Error.WriteLine($"mcp: preload failed: {ex.Message}");
				return 1;
			}
		}

		var server = new McpServer(tools, quiet ? null : message => Console.Error.WriteLine($"mcp: {message}"));
		using var cancellation = new CancellationTokenSource();
		ConsoleCancelEventHandler handler = (_, e) =>
		{
			e.Cancel = true;
			cancellation.Cancel();
		};
		Console.CancelKeyPress += handler;
		try
		{
			return server.RunAsync(Console.In, Console.Out, cancellation.Token).GetAwaiter().GetResult();
		}
		finally
		{
			Console.CancelKeyPress -= handler;
		}
	}

	private static void ApplyEnvironment(string value)
	{
		var separator = value.IndexOf('=');
		if (separator <= 0)
			throw new CliUsageException("Option '--env' requires NAME=VALUE.");
		var name = value[..separator];
		if (string.IsNullOrWhiteSpace(name))
			throw new CliUsageException("Option '--env' requires NAME=VALUE.");
		Environment.SetEnvironmentVariable(name, value[(separator + 1)..]);
	}

	private static void WriteHelp()
	{
		Console.WriteLine("""
dnspy-cli mcp — Model Context Protocol server over stdio

USAGE
  dnspy-cli mcp [options] [assembly-or-directory ...]

OPTIONS
  -q, --quiet         Suppress diagnostics on stderr (stdout is always pure JSON-RPC)
  -V, --version       Print the MCP server version and exit
  -h, --help          Show this help and exit
  --preload <path>    Preload an assembly, directory or glob into the workspace
                      (repeatable; also --preload=<path>)
  --env NAME=VALUE    Set an environment variable for the server process
                      (repeatable; also --env=NAME=VALUE)
  --profile <dir>     Use an alternate CLI profile directory for extension settings
                      (also --profile=<dir>)
  <path>              Positional assembly/directory path is preloaded before serving

The server speaks newline-delimited JSON-RPC 2.0 (MCP) on stdin/stdout. Enable the
in-app HTTP server from Settings > Extensions > MCP in the desktop app for Streamable
HTTP / SSE transports.
""");
	}
}
