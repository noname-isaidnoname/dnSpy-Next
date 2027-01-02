using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DnSpy.Cli.TearHost;

/// <summary>
/// Line-oriented headless host for Tear CLI models: each stdin line is a JSON object
/// {"args":["decompile", ...]} and the response line is {"exitCode":n,"stdout":"...","stderr":"..."}.
/// Runs the real DnSpy.Cli.Program.Main in-process so repeated trials stay fast.
/// </summary>
internal static class Program
{
    public static int Main()
    {
        var originalOut = Console.Out;
        var originalErr = Console.Error;
        var originalIn = Console.In;
        Console.OutputEncoding = new UTF8Encoding(false);
        string? line;
        while ((line = Console.In.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;
            string response;
            try
            {
                var node = JsonNode.Parse(line) as JsonObject;
                var args = new List<string>();
                if (node?["args"] is JsonArray array)
                {
                    foreach (var item in array)
                    {
                        if (item is not null)
                            args.Add(item.GetValue<string>());
                    }
                }
                var stdout = new StringWriter(CultureInfo.InvariantCulture);
                var stderr = new StringWriter(CultureInfo.InvariantCulture);
                int exitCode;
                try
                {
                    Console.SetOut(stdout);
                    Console.SetError(stderr);
                    Console.SetIn(new StringReader(""));
                    exitCode = DnSpy.Cli.Program.Main(args.ToArray());
                }
                finally
                {
                    Console.SetOut(originalOut);
                    Console.SetError(originalErr);
                    Console.SetIn(originalIn);
                }
                response = JsonSerializer.Serialize(new
                {
                    exitCode,
                    stdout = stdout.ToString(),
                    stderr = stderr.ToString(),
                });
            }
            catch (Exception ex)
            {
                response = JsonSerializer.Serialize(new
                {
                    exitCode = 1,
                    stdout = "",
                    stderr = "host error: " + ex.Message,
                });
            }
            originalOut.WriteLine(response);
            originalOut.Flush();
        }
        return 0;
    }
}
