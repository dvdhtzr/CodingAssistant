using CodingAssistant.Application.Inference;
using CodingAssistant.Domain.Inference;
using CodingAssistant.Infrastructure.Execution;

namespace CodingAssistant.Host.Configuration;

/// <summary>
/// Host settings, bound from the "CodingAssistant" configuration section
/// (for example the environment variable <c>CodingAssistant__Port</c>).
/// </summary>
public sealed class CodingAssistantOptions
{
    public const string Section = "CodingAssistant";

    /// <summary>v1 listens on 5098; v2 defaults to 5099 so both can run side by side.</summary>
    public const int DefaultPort = 5099;

    /// <summary>
    /// 64 lowercase hex characters. Never logged or returned. On Windows, leave it empty to use the
    /// DPAPI-protected token in the data directory (created on first start).
    /// </summary>
    public string OwnerToken { get; set; } = "";

    public int Port { get; set; } = DefaultPort;

    /// <summary>Opt-in, read-only v2 Observatory workspace. Does not affect engineering admission.</summary>
    public bool ObservatoryEnabled { get; set; }

    /// <summary>Opt-in AO4 metadata-only role coverage; requires Observatory availability.</summary>
    public bool ObservatoryRoleCoverageEnabled { get; set; }

    /// <summary>Explicit availability of the owner-local AK1 workspace; never grants source or inference consent.</summary>
    public bool KnowledgeEnabled { get; set; }

    /// <summary>Opt-in qualification-only MCP workspace. No production role or tool activation.</summary>
    public bool McpFixtureEnabled { get; set; }

    /// <summary>
    /// Opt-in retrieval of language documentation from an approved source profile. Refused until the
    /// fetching stage is qualified and the owner's amendment to the security requirements is recorded,
    /// so configuration alone never reaches a documentation host. See
    /// <c>docs/DOCUMENTATION_KNOWLEDGE_PLAN.md</c>.
    /// </summary>
    public bool DocumentationFetchEnabled { get; set; }

    public int McpFixturePort { get; set; }

    /// <summary>Windows-only availability of qualified protected recording. Never grants project consent.</summary>
    public bool ObservatoryProtectedCaptureEnabled { get; set; }

    /// <summary>Separate initial-engineer protocol opt-ins; neither is implied by the Observatory.</summary>
    public bool InitialEngineerStreamingEnabled { get; set; }

    public bool InitialEngineerNativeAtlasEnabled { get; set; }

    /// <summary>Private data directory. v2 never opens the v1 database.</summary>
    public string DataDirectory { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodingAssistant", "v2");

    /// <summary>Owner-local fixed model roster; project selection writes are refused.</summary>
    public ModelDefaults Models { get; set; } = new();

    /// <summary>Concurrent local inference requests, 1 to 4.</summary>
    public int InferenceCapacity { get; set; } = 1;

    /// <summary>Longest time one local model request may take, including loading the model. 1 to 55 minutes.</summary>
    public int ModelTimeoutMinutes { get; set; } = 30;

    /// <summary>
    /// How long a request may wait for its turn. Always longer than one whole model request, so a slow
    /// call does not fail the one queued behind it.
    /// </summary>
    public TimeSpan InferenceQueueTimeout => TimeSpan.FromMinutes(ModelTimeoutMinutes + 5);

    /// <summary>
    /// Optional Linux M1.12 rootless fixed-fixture adapter configuration.
    /// When all six SHA-256 fields are present and valid, the adapter replaces
    /// the disabled default and enables execution-plan preview and authorization.
    /// Start and all other production gates remain closed until the owner separately
    /// lifts them. Leave absent to keep the disabled default.
    /// </summary>
    public M1LinuxAdapterOptions? M1Linux { get; init; }

    /// <summary>The only address the control plane may bind: IPv4 loopback.</summary>
    public string BindUrl => $"http://127.0.0.1:{Port}";

    /// <summary>Returns every configuration problem; an empty list means the settings are usable.</summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new List<string>();
        if (OwnerToken.Length != 64 || !OwnerToken.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
        {
            problems.Add("CodingAssistant:OwnerToken must be 64 lowercase hex characters.");
        }

        if (Port is < 1024 or > 65535)
        {
            problems.Add("CodingAssistant:Port must be between 1024 and 65535.");
        }

        if (McpFixtureEnabled && (McpFixturePort is < 1024 or > 65535 || McpFixturePort == Port || McpFixturePort == 11434))
        {
            problems.Add("MCP fixture requires a distinct explicitly configured loopback port.");
        }

        if (ObservatoryRoleCoverageEnabled && !ObservatoryEnabled)
        {
            problems.Add("AO4 role observation requires the enabled Observatory workspace.");
        }

        if (ObservatoryProtectedCaptureEnabled && (!ObservatoryEnabled || !OperatingSystem.IsWindows()))
        {
            problems.Add("Protected Observatory recording requires the enabled workspace on Windows.");
        }

        if (DocumentationFetchEnabled)
        {
            // The boundary is written, the fetcher exists, and the owner's curation path now calls it,
            // but nothing here has ever contacted a real documentation host: every test reads a
            // fixture, so redirect behaviour and the handler's own flags have never been shown together
            // over a socket. Until that qualification evidence exists, this setting is refused, and
            // lifting it is the owner's act on that evidence rather than a line in a stage.
            problems.Add("Documentation fetching is not yet qualified for production.");
        }

        if (InitialEngineerStreamingEnabled || InitialEngineerNativeAtlasEnabled)
        {
            // Until G2 integrated acceptance and explicit owner activation authorization,
            // configuration alone must not activate this path on real projects.
            problems.Add("Initial engineer protocol activation is not yet qualified for production.");
        }

        if (InferenceCapacity is < 1 or > 4)
        {
            problems.Add("CodingAssistant:InferenceCapacity must be between 1 and 4.");
        }

        if (ModelTimeoutMinutes is < 1 or > 55)
        {
            problems.Add("CodingAssistant:ModelTimeoutMinutes must be between 1 and 55.");
        }

        foreach (var (role, model) in new[] { ("Interview", Models.Interview), ("Coder", Models.Coder), ("Reviewer", Models.Reviewer), ("Qa", Models.Qa) })
        {
            if (!ModelName.IsValidLocal(model))
            {
                problems.Add($"CodingAssistant:Models:{role} is not a valid local model name.");
            }
        }

        if (string.IsNullOrWhiteSpace(DataDirectory))
        {
            problems.Add("CodingAssistant:DataDirectory is required.");
        }

        return problems;
    }
}
