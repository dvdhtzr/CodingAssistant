using System.Diagnostics;

namespace CodingAssistant.Host.Tests;

/// <summary>Runs one of the owner's PowerShell scripts in a temporary folder, against stub build tools.</summary>
internal sealed class OwnerScript : IDisposable
{
    private readonly string _script;
    private readonly string _tools;
    private readonly string _log;

    /// <param name="path">The script to copy, relative to the repository root, with forward slashes.</param>
    /// <param name="tools">Native programs to replace. Each records its call and succeeds unless told to fail.</param>
    public OwnerScript(string path, params string[] tools)
    {
        Shell = FindShell();
        Root = Directory.CreateTempSubdirectory("ca-script-").FullName;
        _tools = Directory.CreateDirectory(Path.Combine(Root, "tools")).FullName;
        _log = Path.Combine(Root, "calls.txt");
        _script = CopyFromRepository(path);
        foreach (var tool in tools)
        {
            WriteStub(Path.Combine(_tools, OperatingSystem.IsWindows() ? tool + ".cmd" : tool), tool);
        }
    }

    public string Root { get; }

    /// <summary>PowerShell 7 or Windows PowerShell, or null when neither is installed.</summary>
    public string? Shell { get; }

    public Dictionary<string, string> Environment { get; } = [];

    public void Dispose() => Directory.Delete(Root, recursive: true);

    public string CopyFromRepository(string path)
    {
        var target = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(Path.Combine(RepositoryRoot(), path), target);
        return target;
    }

    /// <summary>
    /// A stub logs its name and arguments and exits with 7 when they start with STUB_FAIL. The coverage tool's stub also
    /// copies STUB_FIXTURES into STUB_REPORT and writes to STUB_TOUCH, when these are set.
    /// </summary>
    public static void WriteStub(string file, string name)
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(file,
                "@echo off\r\n>>\"%STUB_LOG%\" echo " + name + " %*\r\n" +
                "echo " + name + " %*| findstr /b /l /c:\"dotnet tool run dotnet-coverage\" >nul && call :collect\r\n" +
                "echo " + name + " %*| findstr /b /l /c:\"%STUB_FAIL%\" >nul && exit /b 7\r\nexit /b 0\r\n" +
                ":collect\r\nif defined STUB_FIXTURES copy /y \"%STUB_FIXTURES%\\*\" \"%STUB_REPORT%\" >nul\r\n" +
                "if defined STUB_TOUCH echo changed>\"%STUB_TOUCH%\"\r\nexit /b 0\r\n");
            return;
        }

        File.WriteAllText(file, "#!/bin/sh\ncall=\"" + name + " $*\"\necho \"$call\" >> \"$STUB_LOG\"\n" +
            "case \"$call\" in \"dotnet tool run dotnet-coverage\"*)\n" +
            "[ -n \"$STUB_FIXTURES\" ] && cp \"$STUB_FIXTURES\"/* \"$STUB_REPORT\"\n" +
            "[ -n \"$STUB_TOUCH\" ] && echo changed > \"$STUB_TOUCH\";; esac\n" +
            "case \"$call\" in \"$STUB_FAIL\"*) exit 7;; esac\nexit 0\n");
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public async Task<(int Exit, string Output, string[] Calls)> RunAsync(string arguments, string failing, CancellationToken token)
    {
        Assert.SkipWhen(Shell is null, "PowerShell is not installed.");

        var start = new ProcessStartInfo(Shell!)
        {
            WorkingDirectory = Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // The stubs join PATH only once PowerShell runs: pwsh installed as a .NET tool starts through dotnet itself.
        // Get-Process is replaced because other tests start the real host while this one runs.
        var command = "$env:PATH = $env:STUB_PATH; function Get-Process { }; & $env:STUB_SCRIPT " + arguments + "; exit $LASTEXITCODE";
        foreach (var argument in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", command })
        {
            start.ArgumentList.Add(argument);
        }

        // Windows' own whoami and icacls come before whatever the shell that started the tests has on PATH:
        // a Unix shell's /usr/bin/whoami would otherwise shadow them and the script would refuse to run.
        var system = OperatingSystem.IsWindows() ? System.Environment.SystemDirectory + Path.PathSeparator : "";
        start.Environment["STUB_PATH"] =
            _tools + Path.PathSeparator + system + System.Environment.GetEnvironmentVariable("PATH");
        start.Environment["STUB_SCRIPT"] = _script;
        start.Environment["STUB_LOG"] = _log;
        start.Environment["STUB_FAIL"] = failing;
        start.Environment["NO_COLOR"] = "1";
        foreach (var (name, value) in Environment)
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(token);
        var errors = process.StandardError.ReadToEndAsync(token);
        await process.WaitForExitAsync(token);
        // Error text is wrapped to the console width, so compare it without line breaks.
        var text = (await output + await errors).ReplaceLineEndings(" ");
        return (process.ExitCode, text, File.Exists(_log) ? await File.ReadAllLinesAsync(_log, token) : []);
    }

    private static string? FindShell()
    {
        var names = OperatingSystem.IsWindows() ? new[] { "pwsh.exe", "powershell.exe" } : ["pwsh"];
        return (System.Environment.GetEnvironmentVariable("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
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
