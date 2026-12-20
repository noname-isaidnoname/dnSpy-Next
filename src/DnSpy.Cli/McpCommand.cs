using DnSpy.Extension.Mcp;

namespace DnSpy.Cli;

internal static class McpCommand
{
	public static int Run(string[] args)
	{
		if (args.Length > 0)
			throw new CliUsageException($"'mcp' does not accept arguments (got '{args[0]}').");

		using var tools = new McpToolService();
		var server = new McpServer(tools, message => Console.Error.WriteLine($"mcp: {message}"));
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
}
