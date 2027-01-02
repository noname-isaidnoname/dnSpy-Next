using System.Text;
using DnSpy.Cli;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class CliParityTests
{
    private static readonly object ConsoleLock = new();
    private static string SamplePath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

    private static (int ExitCode, string StdOut, string StdErr) RunCli(params string[] args)
    {
        lock (ConsoleLock)
        {
            var oldOut = Console.Out;
            var oldErr = Console.Error;
            var oldIn = Console.In;
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            try
            {
                Console.SetOut(stdout);
                Console.SetError(stderr);
                Console.SetIn(new StringReader(""));
                var code = Program.Main(args);
                return (code, stdout.ToString(), stderr.ToString());
            }
            finally
            {
                Console.SetOut(oldOut);
                Console.SetError(oldErr);
                Console.SetIn(oldIn);
            }
        }
    }

    [Fact]
    public void Cli_Decompile_SpacesLegacyFlagsAndOptionMappingWork()
    {
        var defaults = RunCli("decompile", SamplePath, "--type", "DnSpy.SampleLibrary.TaskBoard", "--no-tokens");
        Assert.Equal(0, defaults.ExitCode);
        Assert.DoesNotContain("Token: 0x", defaults.StdOut);
        Assert.Contains("\tpublic TaskBoard(ITaskRepository repository)", defaults.StdOut);

        var spaces = RunCli("decompile", SamplePath, "--type", "DnSpy.SampleLibrary.TaskBoard", "--no-tokens", "--spaces", "2");
        Assert.Equal(0, spaces.ExitCode);
        Assert.Contains("\n  public TaskBoard(ITaskRepository repository)", spaces.StdOut);
        Assert.DoesNotContain("\tpublic TaskBoard(ITaskRepository repository)", spaces.StdOut);

        var hexFlags = RunCli("decompile", SamplePath, "--type", "DnSpy.SampleLibrary.TaskBoard", "--no-tokens", "--hex");
        Assert.Equal(0, hexFlags.ExitCode);
        Assert.Contains("0x64", hexFlags.StdOut);

        var option = RunCli("decompile", SamplePath, "--type", "DnSpy.SampleLibrary.TaskBoard", "--no-tokens", "--option", "HexadecimalNumbers=true");
        Assert.Equal(0, option.ExitCode);
        Assert.Contains("0x64", option.StdOut);

        var vb = RunCli("decompile", SamplePath, "--type", "DnSpy.SampleLibrary.TaskBoard", "-l", "Visual Basic", "--no-tokens", "--spaces", "2", "--option", "HexadecimalNumbers=true");
        Assert.Equal(0, vb.ExitCode);
        Assert.Contains("    Public Async Function BuildReportAsync", vb.StdOut);
        Assert.Contains("&H64", vb.StdOut);
        Assert.DoesNotContain("Token: 0x", vb.StdOut);

        var let = RunCli("decompile", SamplePath, "--type", "DnSpy.SampleLibrary.TaskBoard", "--no-tokens", "--no-async");
        Assert.Equal(0, let.ExitCode);
        Assert.DoesNotContain("public async Task<string> BuildReportAsync", let.StdOut);

        var il = RunCli("il", SamplePath, "--type", "DnSpy.SampleLibrary.TaskBoard", "--no-tokens", "--spaces", "2");
        Assert.Equal(0, il.ExitCode);
        Assert.Contains("\n  {", il.StdOut);
        Assert.DoesNotContain("\n\t{", il.StdOut);
    }

    [Fact]
    public void Cli_Decompile_RejectsBadSpacesOptionAndThreads()
    {
        Assert.Equal(2, RunCli("decompile", SamplePath, "--type", "DnSpy.SampleLibrary.TaskBoard", "--spaces", "101").ExitCode);
        Assert.Equal(2, RunCli("decompile", SamplePath, "--type", "DnSpy.SampleLibrary.TaskBoard", "--threads", "nope").ExitCode);
        Assert.Equal(2, RunCli("decompile", SamplePath, "--type", "DnSpy.SampleLibrary.TaskBoard", "--option", "NoSuchOption=1").ExitCode);
        Assert.Equal(2, RunCli("decompile", SamplePath, "--type", "DnSpy.SampleLibrary.TaskBoard", "--member-order", "zz").ExitCode);
    }

    [Fact]
    public void Cli_Export_VisualBasicLanguageAliasesThreadsSpacesAndNoTokens()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-cli-vb-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = RunCli("export", SamplePath, "-o", dir, "--sdk-project", "--no-sln", "--no-resources",
                "-l", "vb", "--spaces", "2", "--threads", "2", "--no-tokens");
            Assert.True(result.ExitCode == 0, result.StdErr + result.StdOut);
            Assert.Contains("Exported DnSpy.SampleLibrary", result.StdOut);
            var projects = Directory.EnumerateFiles(dir, "*.vbproj", SearchOption.AllDirectories).ToList();
            Assert.NotEmpty(projects);
            Assert.Contains(projects, p => p.EndsWith("DnSpy.SampleLibrary.vbproj", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories),
                f => f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
            var taskBoard = Directory.EnumerateFiles(dir, "TaskBoard.vb", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc).First();
            var text = File.ReadAllText(taskBoard);
            Assert.Contains("Public NotInheritable Class TaskBoard", text);
            Assert.Contains("\n    Public Sub New", text);
            Assert.DoesNotContain("Token: 0x", text);
            var extensions = File.ReadAllText(Directory.EnumerateFiles(dir, "TaskBoardExtensions.vb", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc).First());
            Assert.Contains("System.Linq.Enumerable.GroupBy", extensions);

            var project = projects.OrderBy(p => p.Length).First();
            var projectText = File.ReadAllText(project);
            Assert.Contains("<OptionStrict>On</OptionStrict>", projectText);
            Assert.Contains("<GenerateTargetFrameworkAttribute>false</GenerateTargetFrameworkAttribute>", projectText);

            var il = RunCli("export", SamplePath, "-o", Path.Combine(dir, "il"), "-l", "il");
            Assert.Equal(2, il.ExitCode);
            var badThreads = RunCli("export", SamplePath, "-o", Path.Combine(dir, "bad"), "--threads", "abc");
            Assert.Equal(2, badThreads.ExitCode);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Cli_BaselineMdInvocationSupportsVisualBasicGuidAndLanguageName()
    {
        var result = RunCli("--md", "0x02000007", "-l", "Visual Basic", SamplePath);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Public Enum Priority", result.StdOut);
        Assert.Contains("' Token: 0x", result.StdOut);

        var byGuid = RunCli("decompile", SamplePath, "--type", "DnSpy.SampleLibrary.Priority", "-l", "BBA40092-76B2-4184-8E81-0F1E3ED14E72");
        Assert.Equal(0, byGuid.ExitCode);
        Assert.Contains("Public Enum Priority", byGuid.StdOut);
    }

    [Fact]
    public void Cli_MemberTokenMustBelongToRequestedDeclaringType()
    {
        var valid = RunCli("decompile", SamplePath, "--field", "DnSpy.SampleLibrary.TaskBoard::0x04000010", "--no-tokens");
        Assert.True(valid.ExitCode == 0, valid.StdErr + valid.StdOut);
        Assert.Contains("_repository", valid.StdOut);

        var wrongType = RunCli("decompile", SamplePath, "--field", "DnSpy.SampleLibrary.WorkItem::0x04000010", "--no-tokens");
        Assert.Equal(1, wrongType.ExitCode);
        Assert.Contains("No field with token 0x04000010", wrongType.StdErr);
        Assert.DoesNotContain("_repository", wrongType.StdOut);

        var wrongKind = RunCli("decompile", SamplePath, "--property", "DnSpy.SampleLibrary.TaskBoard::0x04000010", "--no-tokens");
        Assert.Equal(1, wrongKind.ExitCode);
        Assert.Contains("No property with token 0x04000010", wrongKind.StdErr);
    }

    [Fact]
    public void Cli_GacFileResolvesClassicMonoAndV4GacAndMapsMscorlibCorrectly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-cli-gac-" + Guid.NewGuid().ToString("N"));
        var gacRoot = Path.Combine(dir, "gac");
        var previousGac = Environment.GetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR");
        try
        {
            // Mono layout: <root>/<Name>/<version>__<pkt>/<Name>.dll
            var monoDir = Path.Combine(gacRoot, "Fake.Legacy.Lib", "4.0.0.0__b77a5c561934e089");
            Directory.CreateDirectory(monoDir);
            File.Copy(SamplePath, Path.Combine(monoDir, "Fake.Legacy.Lib.dll"));
            // .NET Framework v4 layout: <root>/GAC_MSIL/<Name>/v4.0_<version>__<pkt>/<Name>.dll
            var v4Dir = Path.Combine(gacRoot, "GAC_MSIL", "mscorlib", "v4.0_4.0.0.0__b77a5c561934e089");
            Directory.CreateDirectory(v4Dir);
            File.Copy(SamplePath, Path.Combine(v4Dir, "mscorlib.dll"));
            Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", gacRoot);

            var mono = RunCli("decompile", "--gac-file", "Fake.Legacy.Lib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089",
                "--type", "DnSpy.SampleLibrary.TaskBoard", "--no-tokens");
            Assert.True(mono.ExitCode == 0, mono.StdErr + mono.StdOut);
            Assert.Contains("class TaskBoard", mono.StdOut);

            // A versioned classic mscorlib request must resolve the GAC file, not current CoreLib.
            var mscorlib = RunCli("decompile", "--gac-file", "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089",
                "--type", "DnSpy.SampleLibrary.TaskBoard", "--no-tokens");
            Assert.True(mscorlib.ExitCode == 0, mscorlib.StdErr + mscorlib.StdOut);
            Assert.Contains("class TaskBoard", mscorlib.StdOut);

            // With --no-gac the versioned classic mscorlib request must fail instead of using CoreLib.
            var noGac = RunCli("decompile", "--no-gac", "--gac-file", "mscorlib, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089",
                "--type", "DnSpy.SampleLibrary.TaskBoard", "--no-tokens");
            Assert.Equal(1, noGac.ExitCode);
            Assert.Contains("Could not resolve GAC file", noGac.StdErr);
        }
        finally
        {
            Environment.SetEnvironmentVariable("DNSPY_CLASSIC_GAC_DIR", previousGac);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Cli_LegacyMaxStringLengthAndFlatUserGacResolve()
    {
        var truncated = RunCli("decompile", SamplePath, "--type", "DnSpy.SampleLibrary.TaskBoard", "--no-tokens", "--max-string-length", "8");
        Assert.True(truncated.ExitCode == 0, truncated.StdErr + truncated.StdOut);
        Assert.Contains("[...string is too long...]", truncated.StdOut);

        var dir = Path.Combine(Path.GetTempPath(), "dnspy-cli-flat-gac-" + Guid.NewGuid().ToString("N"));
        try
        {
            var flatDir = Path.Combine(dir, "flat-gac");
            Directory.CreateDirectory(flatDir);
            var assemblyName = System.Reflection.AssemblyName.GetAssemblyName(SamplePath);
            var flatPath = Path.Combine(flatDir, (assemblyName.Name ?? "DnSpy.SampleLibrary") + ".dll");
            File.Copy(SamplePath, flatPath);
            var fullName = assemblyName.FullName;
            var flat = RunCli("decompile", "--no-gac", "--user-gac", flatDir, "--gac-file", fullName,
                "--type", "DnSpy.SampleLibrary.TaskBoard", "--no-tokens");
            Assert.True(flat.ExitCode == 0, flat.StdErr + flat.StdOut);
            Assert.Contains("class TaskBoard", flat.StdOut);

            var wrongVersion = RunCli("decompile", "--no-gac", "--user-gac", flatDir,
                "--gac-file", assemblyName.Name + ", Version=99.0.0.0", "--type", "DnSpy.SampleLibrary.TaskBoard", "--no-tokens");
            // The flat directory still has the sample named assembly only at its actual version; a
            // mismatched full identity must not silently bind it.
            Assert.Equal(1, wrongVersion.ExitCode);
            Assert.Contains("Could not resolve GAC file", wrongVersion.StdErr);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void Cli_McpHelpAndOptionsMatchDocumentedSurface()
    {
        var help = RunCli("mcp", "--help");
        Assert.Equal(0, help.ExitCode);
        Assert.Contains("dnspy-cli mcp [options] [assembly-or-directory ...]", help.StdOut);
        Assert.Contains("-q, --quiet", help.StdOut);
        Assert.Contains("--preload <path>", help.StdOut);
        Assert.Contains("--env NAME=VALUE", help.StdOut);
        Assert.Contains("--profile <dir>", help.StdOut);
        Assert.Contains("<path>", help.StdOut);
        Assert.DoesNotContain("--asm-path", help.StdOut);

        var version = RunCli("mcp", "--version");
        Assert.Equal(0, version.ExitCode);
        Assert.Contains("dnspy-cli mcp", version.StdOut);

        var asmPath = RunCli("mcp", "--asm-path", Path.GetTempPath());
        Assert.Equal(2, asmPath.ExitCode);
        Assert.Contains("Unknown option '--asm-path'", asmPath.StdErr);
        Assert.Equal(2, RunCli("mcp", "--preload").ExitCode);
        Assert.Equal(2, RunCli("mcp", "--env").ExitCode);
        Assert.Equal(2, RunCli("mcp", "--env", "NOT_ASSIGNMENT", "--version").ExitCode);
        Assert.Equal(2, RunCli("mcp", "--profile").ExitCode);

        var rootHelp = RunCli("--help");
        Assert.Equal(0, rootHelp.ExitCode);
        Assert.Contains("mcp [--quiet] [--preload <path>]", rootHelp.StdOut);
        Assert.Contains("--field", rootHelp.StdOut);
        Assert.Contains("--property", rootHelp.StdOut);
        Assert.Contains("--event", rootHelp.StdOut);
        Assert.Contains("Settings > MCP Server", rootHelp.StdOut);
    }
}
