using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Execution;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution.Repositories;

namespace CodingAssistant.Infrastructure.Tests;

/// <summary>What must hold before a container is started. No container runs here.</summary>
public sealed class RepositoryRunTests
{
    private const string LessonForge = "dea240c1edb5cdda8642f1daf8a4dba5f8506e68";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Fingerprint(byte[] archive) => new RepositoryArchiveReader().Fingerprint(archive);

    private static byte[] Sample(string name) => RepositoryRunSamples.Archive(RepositoryRunSamples.Files(name));

    private static byte[] Zip(params (string Name, string Content, int Mode)[] entries)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content, mode) in entries)
            {
                var entry = zip.CreateEntry(name);
                entry.ExternalAttributes = mode << 16;
                using var stream = entry.Open();
                stream.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        return output.ToArray();
    }

    /// <summary>Answers like Docker without starting anything, and writes down what it was asked.</summary>
    private sealed class FakeDocker : IDockerCommand
    {
        private readonly Dictionary<string, IReadOnlyList<string>> _created = [];

        public List<string> Commands { get; } = [];

        public string Open { get; init; } = "";

        public string Context { get; init; } = "npipe:////./pipe/dockerDesktopLinuxEngine";

        public Action<JsonObject>? Change { get; init; }

        public Task<DockerResult> RunAsync(IReadOnlyList<string> arguments, TimeSpan limit, CancellationToken cancellation,
            Func<Stream, CancellationToken, Task>? input = null)
        {
            lock (_created)
            {
                Commands.Add(string.Join(' ', arguments.Where(a => a.Length < 300)));
                return Task.FromResult(new DockerResult(0, Answer(arguments)));
            }
        }

        private string Answer(IReadOnlyList<string> a)
        {
            switch (a[0], a[1])
            {
                case ("context", "inspect"):
                    return Context;
                case ("info", _):
                    return "linux";
                case ("logs", _):
                    return "READY";
                case ("create", _):
                    var id = "c" + _created.Count;
                    _created[id] = a;
                    return id;
                case ("container", "inspect"):
                    var settings = Inspected(_created[a[2]]);
                    Change?.Invoke(settings);
                    return settings.ToJsonString();
                case ("start", "-a") when _created[a[3]].Contains("escape"):
                    var gate = _created[a[3]][^1] == "gate";
                    string[] attempts = [.. DockerRepositoryRunner.CommonAttempts, .. gate ? DockerRepositoryRunner.GateAttempts : ["gate"]];
                    return string.Join('\n', attempts.Select(x => x + (x == Open ? " OPEN" : " blocked"))) + (gate ? "\npackages reachable" : "") + "\ndone\n";
                case ("start", "-a") when _created[a[3]].Any(x => x.Contains("chrome-headless-shell", StringComparison.Ordinal)):
                    return "PICTURE {\"status\":200,\"title\":\"Sample\",\"image\":\"/9j/AAAA\"}\n";
                default:
                    return "";
            }
        }
    }

    /// <summary>What Docker reports about a container that was created with these arguments.</summary>
    private static JsonObject Inspected(IReadOnlyList<string> create)
    {
        string Value(string name) => create.First(a => a.StartsWith(name, StringComparison.Ordinal))[name.Length..];
        var label = create[create.ToList().IndexOf("--label") + 1].Split('=');
        return new JsonObject
        {
            ["State"] = new JsonObject { ["Status"] = "created" },
            ["Config"] = new JsonObject { ["User"] = Value("--user="), ["Labels"] = new JsonObject { [label[0]] = label[1] } },
            ["HostConfig"] = new JsonObject
            {
                ["NetworkMode"] = Value("--network="),
                ["ReadonlyRootfs"] = create.Contains("--read-only"),
                ["Privileged"] = false,
                ["CapDrop"] = new JsonArray("ALL"),
                ["CapAdd"] = null,
                ["SecurityOpt"] = new JsonArray("no-new-privileges"),
                ["IpcMode"] = "private",
                ["PidMode"] = "",
                ["Memory"] = 6L * 1024 * 1024 * 1024,
                ["MemorySwap"] = 6L * 1024 * 1024 * 1024,
                ["PidsLimit"] = 1024,
                ["Binds"] = null,
                ["Devices"] = new JsonArray(),
                ["PortBindings"] = new JsonObject(),
                ["PublishAllPorts"] = false,
            },
            ["Mounts"] = !create.Any(a => a.StartsWith("--mount=", StringComparison.Ordinal)) ? new JsonArray() : new JsonArray(new JsonObject
            {
                ["Type"] = "volume",
                ["Name"] = Value("--mount=type=volume,source=").Split(',')[0],
                ["Destination"] = "/work",
            }),
        };
    }

    private static Task<RepositoryRunReport> RunAsync(FakeDocker docker, byte[] archive, IReadOnlyList<RepositoryTarget>? targets = null, string? claimed = null) =>
        new DockerRepositoryRunner(() => "docker.exe", _ => docker).RunAsync(
            new RepositoryRunRequest(HexId.New(), claimed ?? Fingerprint(archive), archive, targets ?? RepositoryRunSamples.Targets("working")),
            (_, _) => Task.CompletedTask, Token);

    private static bool RanProjectCode(FakeDocker docker) =>
        docker.Commands.Any(c => c.Contains("entrypoint=dotnet", StringComparison.Ordinal) || c.Contains("entrypoint=npm", StringComparison.Ordinal) ||
            c.Contains("entrypoint=tar", StringComparison.Ordinal));

    [Fact]
    public void Every_sample_may_run_under_its_own_name()
    {
        var runner = new DockerRepositoryRunner(() => null, _ => throw new InvalidOperationException());

        Assert.All(RepositoryRunSamples.Names, name =>
            Assert.True(runner.PermissionFor(Fingerprint(Sample(name))) == "sample:" + name, $"\"{name}\": \"{Fingerprint(Sample(name))}\""));
    }

    /// <summary>The owner allowed one commit of one project. Another entry needs the owner's own decision.</summary>
    [Fact]
    public void Only_the_version_the_owner_allowed_may_run()
    {
        var runner = new DockerRepositoryRunner(() => null, _ => throw new InvalidOperationException());

        Assert.Equal("repository:dvdhtzr/LessonForge@" + LessonForge, runner.Allowed("dvdhtzr", "LessonForge", LessonForge)?.Permission);
        Assert.Null(runner.Allowed("dvdhtzr", "LessonForge", "e" + LessonForge[1..]));
        Assert.Null(runner.Allowed("someone", "LessonForge", LessonForge));
        Assert.Equal(1, DockerRepositoryRunner.Resource("allowed_repositories.json").Split("\"commit\"").Length - 1);
    }

    [Fact]
    public void A_fingerprint_covers_every_file_and_not_the_packing()
    {
        const int file = 0x81A4, script = 0x81ED;
        var first = Fingerprint(Zip(("a-1/x.txt", "x", file), ("a-1/y.png", "y", file)));

        Assert.Equal(first, Fingerprint(Zip(("b-2/y.png", "y", file), ("b-2/x.txt", "x", file))));
        Assert.NotEqual(first, Fingerprint(Zip(("a-1/x.txt", "x", file), ("a-1/y.png", "z", file))));
        Assert.NotEqual(first, Fingerprint(Zip(("a-1/x.txt", "x", script), ("a-1/y.png", "y", file))));
        Assert.NotEqual(first, Fingerprint(Zip(("a-1/x.txt", "x", file))));
    }

    [Theory]
    [InlineData("a/../../x", 0x81A4, "ATLAS_ARCHIVE_PATH_INVALID")]
    [InlineData("a//etc/x", 0x81A4, "ATLAS_ARCHIVE_PATH_INVALID")]
    [InlineData("a/b\\x", 0x81A4, "ATLAS_ARCHIVE_PATH_INVALID")]
    [InlineData("a/link", 0xA1FF, "ATLAS_ARCHIVE_SYMLINK_REJECTED")]
    [InlineData("a/device", 0x21A4, "ATLAS_ARCHIVE_ENTRY_INVALID")]
    [InlineData("other/x", 0x81A4, "ATLAS_ARCHIVE_ROOT_MISMATCH")]
    [InlineData("a/first", 0x81A4, "ATLAS_ARCHIVE_DUPLICATE_PATH")]
    public void An_archive_that_could_write_elsewhere_is_refused(string name, int mode, string error)
    {
        var archive = Zip(("a/first", "x", 0x81A4), (name, "x", mode));

        Assert.Equal(error, Assert.Throws<DomainException>(() => Fingerprint(archive)).Error.Code);
    }

    [Fact]
    public async Task The_container_gets_every_file_below_one_folder()
    {
        using var tar = new MemoryStream();
        await RepositoryArchive.Read(Zip(("a/run.sh", "go", 0x81ED), ("a/img/b.png", "b", 0x81A4))).WriteTarAsync(tar, Token);
        tar.Position = 0;

        var entries = new List<(string, bool)>();
        await using var reader = new TarReader(tar);
        while (await reader.GetNextEntryAsync(cancellationToken: Token) is { } entry)
        {
            entries.Add((entry.Name, entry.Mode.HasFlag(UnixFileMode.UserExecute)));
        }

        Assert.Equal([("src/img/b.png", false), ("src/run.sh", true)], entries);
    }

    [Fact]
    public async Task Nothing_starts_for_a_version_that_is_not_allowed()
    {
        var changed = RepositoryRunSamples.Archive(new Dictionary<string, string>(RepositoryRunSamples.Files("working")) { ["extra.txt"] = "x" });
        var docker = new FakeDocker();

        Assert.Equal(ErrorCode.ExecutionUnavailable, (await Assert.ThrowsAsync<DomainException>(() => RunAsync(docker, changed))).Error);
        Assert.Equal(ErrorCode.ExecutionUnavailable, (await Assert.ThrowsAsync<DomainException>(
            () => RunAsync(docker, changed, claimed: Fingerprint(Sample("working"))))).Error);
        Assert.Equal(ErrorCode.InvalidInput, (await Assert.ThrowsAsync<DomainException>(
            () => RunAsync(docker, Sample("working"), [new("x", RepositoryTool.DotNet, "../x.csproj", true, false)]))).Error);
        Assert.Empty(docker.Commands);
    }

    [Theory]
    [InlineData("internet")]
    [InlineData("windows")]
    [InlineData("gate_example.com:443")]
    [InlineData("passwords")]
    public async Task One_open_way_out_stops_the_run_before_any_project_code(string open)
    {
        var docker = new FakeDocker { Open = open };

        var report = await RunAsync(docker, Sample("working"));

        Assert.Equal("ESCAPE_NOT_BLOCKED", report.Reason);
        Assert.False(RanProjectCode(docker));
        Assert.Contains(docker.Commands, c => c.StartsWith("volume ls", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Build_and_test_have_no_network_and_only_downloads_reach_the_gate()
    {
        var docker = new FakeDocker();

        var report = await RunAsync(docker, Sample("working"));

        Assert.Equal((null, true), (report.Reason, report.CleanedUp));
        var steps = docker.Commands.Where(c => c.StartsWith("create -i", StringComparison.Ordinal) && !c.Contains("entrypoint=bash", StringComparison.Ordinal)).ToArray();
        Assert.Equal(7, steps.Length);
        Assert.All(steps, c => Assert.Equal(c.Contains(" restore ", StringComparison.Ordinal) || c.Contains("--ignore-scripts", StringComparison.Ordinal),
            !c.Contains("--network=none", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Started_parts_share_a_closed_localhost_and_the_browser_gets_no_files()
    {
        var docker = new FakeDocker();

        var report = await RunAsync(docker, Sample("starting"), RepositoryRunSamples.Targets("starting"));

        Assert.Equal((null, true), (report.Reason, report.CleanedUp));
        Assert.Equal(["Site", "Stops"], report.Steps.Where(s => s is { Kind: RepositoryStepKind.Start, Page.Jpeg: not null }).Select(s => s.Part));
        var shared = docker.Commands.Where(c => c.Contains("--network=container:", StringComparison.Ordinal)).ToArray();
        Assert.Equal(4, shared.Length);
        Assert.All(shared, c => Assert.Equal(c.Contains("entrypoint=dotnet", StringComparison.Ordinal), c.Contains("--mount=type=volume", StringComparison.Ordinal)));
        var holder = Assert.Single(docker.Commands, c => c.Contains("entrypoint=sleep", StringComparison.Ordinal));
        Assert.Contains("--network=none", holder, StringComparison.Ordinal);
        Assert.DoesNotContain("--mount", holder, StringComparison.Ordinal);
        Assert.DoesNotContain(docker.Commands, c => c.Contains("--publish", StringComparison.Ordinal) || c.Contains(" -p ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("PICTURE null")]
    [InlineData("PICTURE {\"status\":null,\"title\":\"\",\"image\":null}")]
    [InlineData("PICTURE {\"status\":9999,\"title\":\"x\",\"image\":null}")]
    [InlineData("PICTURE {\"status\":200}")]
    [InlineData("PICTURE {\"status\":200,\"title\":5,\"image\":null}")]
    public void An_unexpected_answer_about_a_page_counts_as_no_answer(string output) => Assert.Null(RepositoryStart.Page(output));

    [Fact]
    public void Only_a_small_jpeg_is_kept_as_the_picture()
    {
        static byte[]? Picture(byte[] image) => RepositoryStart.Page(
            "PICTURE {\"status\":200,\"title\":\"x\",\"image\":\"" + Convert.ToBase64String(image) + "\"}")!.Jpeg;

        Assert.NotNull(Picture([0xFF, 0xD8, 0xFF, 0]));
        Assert.Null(Picture([.. "<svg onload=x>"u8]));
        Assert.Null(Picture([0xFF, 0xD8, 0xFF, .. new byte[RepositoryStart.MaxImage]]));
    }

    [Fact]
    public async Task Containers_on_another_computer_are_refused()
    {
        var docker = new FakeDocker { Context = "tcp://10.0.0.5:2375" };

        Assert.Equal("DOCKER_NOT_LOCAL", (await RunAsync(docker, Sample("working"))).Reason);
        Assert.DoesNotContain(docker.Commands, c => c.StartsWith("create", StringComparison.Ordinal));
    }

    public static TheoryData<string, string, string> WeakerSettings => new()
    {
        { "HostConfig", "Privileged", "true" }, { "HostConfig", "ReadonlyRootfs", "false" }, { "HostConfig", "NetworkMode", "\"bridge\"" },
        { "HostConfig", "Binds", "[\"C:/:/c\"]" }, { "HostConfig", "CapAdd", "[\"SYS_ADMIN\"]" }, { "HostConfig", "CapDrop", "[]" },
        { "HostConfig", "SecurityOpt", "[\"no-new-privileges\",\"seccomp=unconfined\"]" }, { "HostConfig", "PidMode", "\"host\"" },
        { "HostConfig", "Devices", "[{}]" }, { "HostConfig", "PortBindings", "{\"80/tcp\":[]}" }, { "HostConfig", "ExtraHosts", "[\"a:1.1.1.1\"]" },
        { "HostConfig", "Memory", "0" }, { "HostConfig", "PidsLimit", "0" }, { "Config", "User", "\"0:0\"" },
    };

    [Theory]
    [MemberData(nameof(WeakerSettings))]
    public async Task A_weaker_container_is_never_started(string section, string name, string value)
    {
        var docker = new FakeDocker { Change = settings => settings[section]![name] = JsonNode.Parse(value) };

        Assert.Equal("CONTAINER_SETTINGS_CHANGED", (await RunAsync(docker, Sample("working"))).Reason);
        Assert.DoesNotContain(docker.Commands, c => c.StartsWith("start -a", StringComparison.Ordinal));
    }

    [Fact]
    public void Output_of_a_project_becomes_plain_text_and_counts()
    {
        const string output = "\u001b[31mred\u001b[0m \u202Etext\u0007\r\n  Failed Some.Test(a: 1) [2 ms]\n" +
            "Failed!  - Failed:     1, Passed:     4, Skipped:     2, Total:     7, Duration: 1 s\n" +
            "Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3, Duration: 1 s\n";

        Assert.StartsWith("red text\n", RepositoryOutput.Shown(output), StringComparison.Ordinal);
        Assert.Equal(new TestCounts(7, 1, 2), RepositoryOutput.Counts(output));
        Assert.Equal("Some.Test(a: 1)", Assert.Single(RepositoryOutput.FailedTests(output)));
        Assert.Null(RepositoryOutput.Counts("nothing"));
        Assert.True(RepositoryOutput.Shown(new string('x', 50_000) + "\nend").Length <= RepositoryOutput.MaxShown + 40);
    }
}
