using System.Diagnostics;

namespace CodingAssistant.Host.Tests;

/// <summary>Runs the owner's validation script against stub build tools, so a failing step can never print PASSED.</summary>
public sealed class ValidationScriptTests : IDisposable
{
    private const string Passed = "CODINGASSISTANT CONSOLIDATED VALIDATION: PASSED";
    private readonly string _root = Directory.CreateTempSubdirectory("ca-validation-").FullName;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Theory]
    [InlineData("dotnet build", false)]
    [InlineData("dotnet format", false)]
    [InlineData("dotnet test", false)]
    [InlineData("npm test", false)]
    [InlineData("npm run build", false)]
    [InlineData("npm ci", true)]
    [InlineData("npm run test:browser", true)]
    public async Task A_failing_step_stops_the_script_and_never_reports_passed(string step, bool full)
    {
        var (exit, output, calls) = await RunAsync(step, full);

        Assert.NotEqual(0, exit);
        Assert.DoesNotContain(Passed, output);
        Assert.Contains("FAILED at '" + step + "'", output);
        Assert.StartsWith(step, calls[^1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task All_steps_passing_reports_passed()
    {
        var (exit, output, calls) = await RunAsync("none", full: true);

        Assert.Equal(0, exit);
        Assert.Contains(Passed, output);
        Assert.Equal(7, calls.Length);
    }

    private async Task<(int Exit, string Output, string[] Calls)> RunAsync(string failing, bool full)
    {
        var shell = FindShell();
        Assert.SkipWhen(shell is null, "PowerShell is not installed.");

        var tools = Directory.CreateDirectory(Path.Combine(_root, "tools")).FullName;
        Directory.CreateDirectory(Path.Combine(_root, "src", "CodingAssistant.Web"));
        var log = Path.Combine(_root, "calls.txt");
        var script = Path.Combine(_root, "Test-CodingAssistant.ps1");
        File.Copy(Path.Combine(RepositoryRoot(), "Test-CodingAssistant.ps1"), script);
        foreach (var tool in new[] { "dotnet", "npm" })
        {
            WriteStub(tools, tool);
        }

        var start = new ProcessStartInfo(shell!)
        {
            WorkingDirectory = _root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // The stubs join PATH only once PowerShell runs: pwsh installed as a .NET tool starts through dotnet itself.
        var command = "$env:PATH = $env:STUB_PATH; & $env:STUB_SCRIPT" + (full ? " -Full" : "");
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["STUB_PATH"] = tools + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        start.Environment["STUB_SCRIPT"] = script;
        start.Environment["STUB_LOG"] = log;
        start.Environment["STUB_FAIL"] = failing;
        start.Environment["NO_COLOR"] = "1";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(Token);
        var errors = process.StandardError.ReadToEndAsync(Token);
        await process.WaitForExitAsync(Token);
        // Error text is wrapped to the console width, so compare it without line breaks.
        var text = (await output + await errors).ReplaceLineEndings(" ");
        return (process.ExitCode, text, await File.ReadAllLinesAsync(log, Token));
    }

    private static void WriteStub(string directory, string tool)
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(Path.Combine(directory, tool + ".cmd"),
                "@echo off\r\n>>\"%STUB_LOG%\" echo " + tool + " %*\r\n" +
                "echo " + tool + " %*| findstr /b /l /c:\"%STUB_FAIL%\" >nul && exit /b 7\r\nexit /b 0\r\n");
            return;
        }

        var path = Path.Combine(directory, tool);
        File.WriteAllText(path, "#!/bin/sh\necho \"" + tool + " $*\" >> \"$STUB_LOG\"\n" +
            "case \"" + tool + " $*\" in \"$STUB_FAIL\"*) exit 7;; esac\nexit 0\n");
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static string? FindShell()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "pwsh.exe", "powershell.exe" } : ["pwsh"];
        return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(folder => names.Select(name => Path.Combine(folder, name)))
            .FirstOrDefault(File.Exists);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "CodingAssistant.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
