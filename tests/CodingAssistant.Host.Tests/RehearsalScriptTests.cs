namespace CodingAssistant.Host.Tests;

/// <summary>Runs the rehearsal script on temporary folders. It must never write to the real data or lose rehearsal data.</summary>
public sealed class RehearsalScriptTests : IDisposable
{
    private const string Database = "codingassistant-v2.db";

    // Windows has its own whoami and icacls. Elsewhere stubs stand in for them.
    private readonly OwnerScript _script = new("scripts/windows/Start-Rehearsal.ps1", OperatingSystem.IsWindows() ? [] : ["icacls"]);
    private readonly string _live;
    private readonly string _data;

    public RehearsalScriptTests()
    {
        _live = Directory.CreateDirectory(Path.Combine(_script.Root, "CodingAssistant", "v2")).FullName;
        _data = Path.Combine(_script.Root, "CodingAssistant-Rehearsal", "data");
        File.WriteAllText(Path.Combine(_live, Database), "real");
        Directory.CreateDirectory(Path.Combine(_live, "backups"));
        File.WriteAllText(Path.Combine(_live, "backups", "old.db"), "old");
        if (!OperatingSystem.IsWindows())
        {
            var whoami = Path.Combine(_script.Root, "tools", "whoami");
            File.WriteAllText(whoami, "#!/bin/sh\necho '\"pc\\\\owner\",\"S-1-5-21-1-2-3-1001\"'\n");
            File.SetUnixFileMode(whoami, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        _script.Environment["OS"] = "Windows_NT";
        _script.Environment["LOCALAPPDATA"] = _script.Root;
        _script.Environment["CodingAssistant__DataDirectory"] = "";
    }

    public void Dispose() => _script.Dispose();

    [Fact]
    public async Task The_real_data_is_copied_once_and_stays_as_it_was()
    {
        Assert.Equal(0, await RunAsync("CopyLive"));
        Assert.Equal("real", await ReadAsync(_data));
        Assert.True(File.Exists(Path.Combine(_data, "backups", "old.db")));

        await File.WriteAllTextAsync(Path.Combine(_data, Database), "rehearsed", TestContext.Current.CancellationToken);
        Assert.NotEqual(0, await RunAsync("CopyLive"));
        Assert.Equal("rehearsed", await ReadAsync(_data));
        Assert.Equal("real", await ReadAsync(_live));
    }

    [Fact]
    public async Task Restore_brings_back_the_saved_copy_and_keeps_what_it_replaced()
    {
        Assert.Equal(0, await RunAsync("CopyLive"));
        Assert.NotEqual(0, await RunAsync("Restore"));
        Assert.Equal(0, await RunAsync("Save"));
        await File.WriteAllTextAsync(Path.Combine(_data, Database), "after a reset", TestContext.Current.CancellationToken);

        Assert.Equal(0, await RunAsync("Restore"));

        Assert.Equal("real", await ReadAsync(_data));
        var aside = Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(_data)!, "data-before-restore-*"));
        Assert.Equal("after a reset", await ReadAsync(aside));
    }

    [Fact]
    public async Task The_application_starts_on_the_rehearsal_data_and_port()
    {
        // Stands in for the launcher and records the settings it was given.
        var launcher = Path.Combine(_script.Root, "Start-CodingAssistant.cmd");
        var seen = Path.Combine(_script.Root, "seen.txt");
        if (OperatingSystem.IsWindows())
        {
            await File.WriteAllTextAsync(launcher, "@echo off\r\n>\"%~dp0seen.txt\" echo %CodingAssistant__DataDirectory%;%CodingAssistant__Port%\r\n",
                TestContext.Current.CancellationToken);
        }
        else
        {
            await File.WriteAllTextAsync(launcher,
                "#!/bin/sh\necho \"$CodingAssistant__DataDirectory;$CodingAssistant__Port\" > \"$(dirname \"$0\")/seen.txt\"\n",
                TestContext.Current.CancellationToken);
            File.SetUnixFileMode(launcher, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        }

        Assert.Equal(0, await RunAsync("Start"));

        Assert.Equal(_data + ";5199", (await File.ReadAllTextAsync(seen, TestContext.Current.CancellationToken)).Trim());
    }

    [Fact]
    public async Task Windows_own_tools_are_used_even_when_others_come_first_on_the_path()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows has the tools this guards.");

        // These stand first on the script's PATH, and one of them lies about the user. Neither may be
        // called: an icacls that reports success without setting the access would leave the copy open.
        OwnerScript.WriteStub(Path.Combine(_script.Root, "tools", "whoami.cmd"), "whoami");
        OwnerScript.WriteStub(Path.Combine(_script.Root, "tools", "icacls.cmd"), "icacls");

        var run = await _script.RunAsync("-Action CopyLive", "none", TestContext.Current.CancellationToken);

        Assert.Equal(0, run.Exit);
        Assert.Empty(run.Calls);
        Assert.Equal("real", await ReadAsync(_data));
    }

    private async Task<int> RunAsync(string action) =>
        (await _script.RunAsync("-Action " + action, "none", TestContext.Current.CancellationToken)).Exit;

    private static Task<string> ReadAsync(string directory) =>
        File.ReadAllTextAsync(Path.Combine(directory, Database), TestContext.Current.CancellationToken);
}
