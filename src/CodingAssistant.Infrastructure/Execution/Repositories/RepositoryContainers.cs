using System.Text.Json;
using CodingAssistant.Domain.Execution;

namespace CodingAssistant.Infrastructure.Execution.Repositories;

internal enum RepositoryNetwork
{
    /// <summary>No network at all, not even names.</summary>
    None,

    /// <summary>A closed network where only the package gate answers.</summary>
    Packages,
}

/// <summary>
/// The exact settings of every container of a repository run, and the check that Docker really applied them. Nothing of this
/// computer is shared: no folder, no Docker connection, no setting, no port. The files live in a volume that is
/// removed with the containers.
/// </summary>
internal static class RepositoryContainers
{
    public const string Label = "codingassistant.repository-run";
    public const string DotNetImage = "mcr.microsoft.com/dotnet/sdk@sha256:75e4e163eab3277548a21815b44d3ac4aef3ecfd86150ab7543ba9074555dc2e";
    public const string NodeImage = "mcr.microsoft.com/playwright@sha256:766137e2d9caad4744187e53cdc89320ba6f2eb57cff097374020944b44dd0a9";

    private const string User = "1000:1000";
    private const long Memory = 6L * 1024 * 1024 * 1024;
    private const int Processes = 1024;
    private const string Temporary = "rw,nosuid,nodev,mode=1777,size=1g";
    private const string Gate = "http://packages:3128";

    private static readonly string[] Settings =
    [
        "HOME=/work/home", "CI=true", "DOTNET_CLI_HOME=/work/home", "DOTNET_CLI_TELEMETRY_OPTOUT=1", "DOTNET_NOLOGO=1",
        "DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1", "DOTNET_ROLL_FORWARD=Major", "NUGET_PACKAGES=/work/packages",
        "NUGET_CERT_REVOCATION_MODE=offline", "MSBUILDDISABLENODEREUSE=1", "UseSharedCompilation=false", "NPM_CONFIG_UPDATE_NOTIFIER=false",
    ];

    public static string VolumeName(string attempt) => "ca-repo-" + attempt;

    public static string NetworkName(string attempt) => "ca-repo-net-" + attempt;

    public static string ImageOf(RepositoryTool tool) => tool == RepositoryTool.DotNet ? DotNetImage : NodeImage;

    public static string[] CreateVolume(string attempt) => ["volume", "create", "--label", Label + "=" + attempt, VolumeName(attempt)];

    /// <summary>A network without a way out. "Isolated" also takes away the address of Docker's own host.</summary>
    public static string[] CreateNetwork(string attempt) =>
        ["network", "create", "--internal", "--opt", "com.docker.network.bridge.gateway_mode_ipv4=isolated", "--label", Label + "=" + attempt, NetworkName(attempt)];

    /// <summary>Gives the empty volume to the ordinary user. The only container that runs as root, and it runs nothing of the project.</summary>
    public static string[] PrepareVolume(string attempt) =>
        ["run", "--rm", "--pull=never", "--label", Label + "=" + attempt, "--network=none", "--read-only", "--cap-drop=all", "--cap-add=CHOWN",
            "--security-opt=no-new-privileges", "--user=0:0", "--mount=type=volume,source=" + VolumeName(attempt) + ",target=/work,volume-nocopy",
            "--entrypoint=chown", DotNetImage, User, "/work"];

    /// <summary>The gate runs the app's own script only. It starts on Docker's normal network and is then joined to the closed one.</summary>
    public static string[] CreateGate(string attempt, string script) =>
        ["create", "--pull=never", "--name", "ca-repo-gate-" + attempt, "--label", Label + "=" + attempt, "--init", "--network=bridge",
            "--read-only", "--cap-drop=all", "--security-opt=no-new-privileges", "--user=" + User, "--pids-limit=64", "--memory=256m",
            "--memory-swap=256m", "--entrypoint=node", NodeImage, "-e", script];

    public static string[] JoinGate(string attempt, string gate) =>
        ["network", "connect", "--alias", "packages", NetworkName(attempt), gate];

    /// <summary>
    /// A container for the time the project is running. All of them share one "localhost" that belongs to the first, which has
    /// no network, so the parts find each other and nothing else. Only the project's own parts get its files.
    /// </summary>
    public static string[] CreateShared(string attempt, string image, string? owner, bool files, string folder, IReadOnlyList<string> settings,
        IReadOnlyList<string> command) =>
        Create(attempt, image, owner is null ? "none" : "container:" + owner, files, folder, settings, command);

    /// <summary>One step. The command is a list of arguments and never goes through a shell.</summary>
    public static string[] CreateStep(string attempt, string image, RepositoryNetwork network, string folder, IReadOnlyList<string> command) =>
        Create(attempt, image, NetworkOf(attempt, network), true, folder, Proxy(network), command);

    public static string NetworkOf(string attempt, RepositoryNetwork network) => network == RepositoryNetwork.None ? "none" : NetworkName(attempt);

    private static string[] Create(string attempt, string image, string network, bool files, string folder, IEnumerable<string> settings,
        IReadOnlyList<string> command) =>
        ["create", "-i", "--pull=never", "--label", Label + "=" + attempt, "--init", "--network=" + network,
            "--read-only", "--cap-drop=all", "--security-opt=no-new-privileges", "--user=" + User, "--pids-limit=" + Processes,
            "--memory=6g", "--memory-swap=6g", "--cpus=6", "--ipc=private", "--tmpfs=/tmp:" + Temporary,
            .. files ? ["--mount=type=volume,source=" + VolumeName(attempt) + ",target=/work,volume-nocopy"] : Array.Empty<string>(),
            "--workdir=" + folder, .. Settings.Concat(settings).Select(s => "--env=" + s), "--entrypoint=" + command[0], image, .. command.Skip(1)];

    private static IEnumerable<string> Proxy(RepositoryNetwork network) => network == RepositoryNetwork.None ? []
        : new[] { "HTTPS_PROXY", "HTTP_PROXY", "https_proxy", "http_proxy" }.Select(name => name + "=" + Gate);

    /// <summary>
    /// Compares a created container with the settings above before it is started. False for any difference, so a changed
    /// Docker default stops the run instead of weakening it.
    /// </summary>
    public static bool IsAsRequested(string inspectJson, string attempt, string network, bool files = true)
    {
        try
        {
            using var json = JsonDocument.Parse(inspectJson);
            var root = json.RootElement;
            var (config, host) = (root.GetProperty("Config"), root.GetProperty("HostConfig"));
            var mounts = root.GetProperty("Mounts").EnumerateArray().Where(m => Text(m, "Type") != "tmpfs").ToArray();
            return Text(root.GetProperty("State"), "Status") == "created" &&
                Text(config.GetProperty("Labels"), Label) == attempt && Text(config, "User") == User &&
                Text(host, "NetworkMode") == network &&
                host.GetProperty("ReadonlyRootfs").GetBoolean() && !host.GetProperty("Privileged").GetBoolean() &&
                Texts(host, "CapDrop") is [var drop] && drop.Equals("all", StringComparison.OrdinalIgnoreCase) && Texts(host, "CapAdd").Length == 0 &&
                Texts(host, "SecurityOpt") is ["no-new-privileges"] && Text(host, "IpcMode") == "private" &&
                Text(host, "PidMode") is null or "" && Text(host, "UTSMode") is null or "" && Text(host, "UsernsMode") is null or "" &&
                host.GetProperty("Memory").GetInt64() == Memory && host.GetProperty("MemorySwap").GetInt64() == Memory &&
                host.GetProperty("PidsLimit").GetInt64() == Processes &&
                Empty(host, "Binds") && Empty(host, "Devices") && Empty(host, "DeviceRequests") && Empty(host, "PortBindings") &&
                Empty(host, "VolumesFrom") && Empty(host, "ExtraHosts") && Empty(host, "Links") &&
                !host.GetProperty("PublishAllPorts").GetBoolean() &&
                (files ? mounts is [var volume] && Text(volume, "Type") == "volume" && Text(volume, "Name") == VolumeName(attempt) &&
                    Text(volume, "Destination") == "/work" : mounts.Length == 0);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string? Text(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string[] Texts(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? [.. value.EnumerateArray().Select(v => v.GetString()!)] : [];

    private static bool Empty(JsonElement parent, string name) => !parent.TryGetProperty(name, out var value) || value.ValueKind switch
    {
        JsonValueKind.Null => true,
        JsonValueKind.Array => value.GetArrayLength() == 0,
        JsonValueKind.Object => !value.EnumerateObject().Any(),
        _ => false,
    };
}
