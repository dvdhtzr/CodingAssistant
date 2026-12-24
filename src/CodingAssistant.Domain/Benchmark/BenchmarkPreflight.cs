using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Benchmark;

/// <summary>
/// What the host was, as the Host read it: the versions, the hardware and the installed model. Every
/// field is a value the Host supplies — nothing here reads a machine, starts anything or asks a
/// provider, and a field nobody read is empty rather than guessed.
/// </summary>
public sealed record BenchmarkHost(string DotnetVersion, string NodeVersion, string OllamaVersion,
    string Cpu, int LogicalCores, int MemoryMegabytes, bool GpuPresent, string InstalledModelDigest)
{
    public const int MaximumVersion = 64;

    public BenchmarkHost Require()
    {
        _ = Sha256Hex.Parse(InstalledModelDigest);
        if (!Recorded(DotnetVersion) || !Recorded(NodeVersion) || !Recorded(OllamaVersion) ||
            !Recorded(Cpu) || LogicalCores is < 1 or > 1_024 || MemoryMegabytes < 512)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return this;
    }

    private static bool Recorded(string? value) =>
        value is { Length: > 0 } && value.Length <= MaximumVersion && value.Trim() == value;
}

/// <summary>
/// The owner's authorization for actual-model trials, as an exact phrase over an exact cohort, plan
/// order and model. It is deliberately not a flag: a benchmark that may run because a boolean is true
/// somewhere can run on a cohort nobody approved, with a model nobody pinned.
/// </summary>
public sealed record BenchmarkAuthorization(string AuthorizationId, string CohortSha256,
    string PlanOrderSha256, string ModelDigest, DateTimeOffset GrantedUtc)
{
    /// <summary>The phrase the owner types, and the only one that authorizes this cohort.</summary>
    public string Confirmation() => "APPROVE BENCHMARK TRIALS " + CohortSha256;

    public BenchmarkAuthorization Require()
    {
        _ = HexId.Require(AuthorizationId);
        _ = Sha256Hex.Parse(CohortSha256);
        _ = Sha256Hex.Parse(PlanOrderSha256);
        _ = Sha256Hex.Parse(ModelDigest);
        if (GrantedUtc == default)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return this;
    }
}

/// <summary>Whether trials may begin, and every reason they may not, each named.</summary>
public sealed record BenchmarkReadiness(bool MayBegin, IReadOnlyList<string> Blocked);

/// <summary>
/// The preflight for an actual baseline: the host as it was read, the switches that must be in a known
/// state, and the cohort and plan the trials would be for. It decides one thing — whether trials may
/// begin — and it decides it only by refusing.
///
/// It is not an authorization. A preflight that passes every check still needs the owner's phrase over
/// this cohort, and nothing here can produce that phrase.
/// </summary>
public sealed record BenchmarkPreflight(string PreflightId, BenchmarkEvidenceKind Kind, BenchmarkHost Host,
    string CohortSha256, int Revision, string PlanOrderSha256, int InferenceCallCeiling,
    int ElapsedSecondsCeiling, int TokenCeiling, int RepairAttemptCeiling, bool RoundCaptureQualified,
    bool GeneratedExecutionEnabled, bool HoldoutUntouched, DateTimeOffset ReadUtc)
{
    public const string NotPinnedModel = "the installed model is not the one the cohort pinned";
    public const string OtherCohort = "the preflight is for another cohort digest or revision";
    public const string OtherOrder = "the preflight is for another running order";
    public const string WiderCap = "a cap recorded here is not the one the cohort declared";
    public const string NoCapture = "the round capture is not qualified, so tokens cannot be recorded";
    public const string ExecutionEnabled = "generated application execution is enabled";
    public const string HoldoutTouched = "the holdout has already been revealed";
    public const string NotAuthorized = "no owner authorization names this cohort, order and model";
    public const string NotRead = "the host readback is incomplete";
    public const string Simulated = "a preflight for a stand-in cannot authorize trials on the model";

    /// <summary>
    /// The runtime this plan would be run under, as one digest over the versions, the hardware and the
    /// installed model. This is the value AEI-1.3 left open: a plan's identity includes its runtime, so
    /// the plan digest cannot be known until a host has been read, and this is the reading.
    /// </summary>
    public string RuntimeDigest() => CanonicalJson.Hash(new
    {
        protocol = "codingassistant-benchmark-runtime-v1",
        dotnet = Host.DotnetVersion,
        node = Host.NodeVersion,
        ollama = Host.OllamaVersion,
        cpu = Host.Cpu,
        cores = Host.LogicalCores,
        memory = Host.MemoryMegabytes,
        gpu = Host.GpuPresent,
        model = Host.InstalledModelDigest,
    }).Value;

    /// <summary>
    /// Whether trials may begin for this cohort, plan and authorization. Every answer is a refusal or
    /// the absence of one: nothing is inferred from a check that was not made, and an unavailable
    /// figure or an unread field blocks rather than defaulting.
    /// </summary>
    public BenchmarkReadiness Readiness(BenchmarkCohort cohort, BenchmarkPlan plan,
        BenchmarkAuthorization? authorization)
    {
        ArgumentNullException.ThrowIfNull(cohort);
        ArgumentNullException.ThrowIfNull(plan);
        _ = cohort.Require();
        _ = plan.Require(cohort);
        var blocked = new List<string>();
        if (!Read())
        {
            blocked.Add(NotRead);
        }

        if (Kind != BenchmarkEvidenceKind.ActualModel)
        {
            blocked.Add(Simulated);
        }

        if (!string.Equals(Host?.InstalledModelDigest, cohort.ModelDigest, StringComparison.Ordinal))
        {
            blocked.Add(NotPinnedModel);
        }

        if (CohortSha256 != cohort.Digest() || Revision != cohort.Revision)
        {
            blocked.Add(OtherCohort);
        }

        if (PlanOrderSha256 != Order(plan))
        {
            blocked.Add(OtherOrder);
        }

        if (InferenceCallCeiling != cohort.InferenceCallCeiling ||
            ElapsedSecondsCeiling != cohort.ElapsedSecondsCeiling ||
            TokenCeiling != cohort.TokenCeiling || RepairAttemptCeiling != cohort.RepairAttemptCeiling)
        {
            blocked.Add(WiderCap);
        }

        if (!RoundCaptureQualified)
        {
            blocked.Add(NoCapture);
        }

        if (GeneratedExecutionEnabled)
        {
            blocked.Add(ExecutionEnabled);
        }

        if (!HoldoutUntouched)
        {
            blocked.Add(HoldoutTouched);
        }

        if (!Authorizes(authorization, cohort, plan))
        {
            blocked.Add(NotAuthorized);
        }

        return new BenchmarkReadiness(blocked.Count == 0, blocked);
    }

    /// <summary>
    /// The digest of a plan's running order alone, which is what an authorization is given over: the
    /// owner approves the trials that will be run, in the order they will be run in.
    /// </summary>
    public static string Order(BenchmarkPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return CanonicalJson.Hash(new
        {
            protocol = "codingassistant-benchmark-order-digest-v1",
            cohort = plan.CohortSha256,
            revision = plan.Revision,
            trials = plan.Trials.OrderBy(trial => trial.Order)
                .Select(trial => new { trial.Order, trial.PairId, trial.Arm }),
        }).Value;
    }

    private bool Read()
    {
        if (Host is null || ReadUtc == default || !Enum.IsDefined(Kind))
        {
            return false;
        }

        try
        {
            _ = HexId.Require(PreflightId);
            _ = Host.Require();
            return true;
        }
        catch (DomainException)
        {
            return false;
        }
    }

    private bool Authorizes(BenchmarkAuthorization? authorization, BenchmarkCohort cohort, BenchmarkPlan plan)
    {
        if (authorization is null)
        {
            return false;
        }

        try
        {
            _ = authorization.Require();
        }
        catch (DomainException)
        {
            return false;
        }

        return authorization.CohortSha256 == cohort.Digest() &&
            authorization.PlanOrderSha256 == Order(plan) &&
            string.Equals(authorization.ModelDigest, cohort.ModelDigest, StringComparison.Ordinal) &&
            authorization.GrantedUtc <= ReadUtc;
    }
}
