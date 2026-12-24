using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Benchmark;

/// <summary>
/// The one parameter set a whole plan is run under. It is a single record on purpose: the arms differ
/// in the treatment and in nothing else, so there is no place to put a second temperature or a second
/// context size. Temperature and top-p are held in thousandths because a digest must not depend on how
/// a floating-point number was printed.
/// </summary>
public sealed record BenchmarkParameters(string RuntimeDigest, int TemperatureMilli, int TopPMilli,
    int SamplingSeed, int ContextTokens, int OrderSeed, bool ResetProjectBetweenTrials)
{
    public BenchmarkParameters Require()
    {
        _ = Sha256Hex.Parse(RuntimeDigest);
        if (TemperatureMilli is < 0 or > 2_000 || TopPMilli is < 1 or > 1_000 ||
            ContextTokens is < 1_024 or > 1_048_576 || SamplingSeed < 0 || OrderSeed < 0 ||
            !ResetProjectBetweenTrials)
        {
            // A plan that does not reset the project between trials is refused outright: without the
            // reset, the second arm of a pair inherits whatever the first one left behind.
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return this;
    }
}

/// <summary>One place in the running order: which case, which repeat, which arm, and in which pair.</summary>
public sealed record BenchmarkTrialSlot(int Order, string PairId, string CaseId, int Repeat, BenchmarkArm Arm);

/// <summary>
/// A frozen paired running order for one cohort. Every case is run the same number of times in each
/// arm, the two trials of a pair sit next to each other so that warm and cold conditions are as alike
/// as they can be, and which arm leads alternates by a rule fixed in the plan's own seed rather than
/// by whoever starts the run. The plan is data: it dispatches nothing and runs nothing.
/// </summary>
public sealed record BenchmarkPlan(string PlanId, string CohortSha256, int Revision,
    BenchmarkParameters Parameters, IReadOnlyList<BenchmarkTrialSlot> Trials)
{
    /// <summary>A paired plan compares exactly two arms. Three arms are three plans, not one.</summary>
    public const int ArmsPerPair = 2;

    /// <summary>
    /// The plan this cohort and parameter set produce, and the only one they produce. The order is
    /// derived from <see cref="BenchmarkParameters.OrderSeed"/>, so re-deriving it after a run gives
    /// the order that was actually run, and a different seed is a different, declared plan.
    /// </summary>
    public static BenchmarkPlan Create(BenchmarkCohort cohort, BenchmarkParameters parameters)
    {
        ArgumentNullException.ThrowIfNull(cohort);
        ArgumentNullException.ThrowIfNull(parameters);
        _ = cohort.Require();
        _ = parameters.Require();
        if (cohort.Arms.Count != ArmsPerPair)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        var arms = cohort.Arms.Order().ToArray();
        var pairs = cohort.Cases
            .SelectMany(entry => Enumerable.Range(1, cohort.Repeats)
                .Select(repeat => (Case: entry.CaseId, Repeat: repeat, Pair: Name(entry.CaseId, repeat))))
            .OrderBy(pair => Key(parameters.OrderSeed, pair.Pair), StringComparer.Ordinal)
            .ToArray();

        var trials = new List<BenchmarkTrialSlot>(pairs.Length * ArmsPerPair);
        foreach (var pair in pairs)
        {
            // Which arm leads is decided by the pair's own key, so it alternates without anybody
            // choosing it, and it is the same on every re-derivation of this plan.
            var leadsWithSecond = Key(parameters.OrderSeed, pair.Pair + ":lead")[0] is >= '0' and <= '7';
            var order = trials.Count + 1;
            trials.Add(new BenchmarkTrialSlot(order, pair.Pair, pair.Case, pair.Repeat,
                leadsWithSecond ? arms[1] : arms[0]));
            trials.Add(new BenchmarkTrialSlot(order + 1, pair.Pair, pair.Case, pair.Repeat,
                leadsWithSecond ? arms[0] : arms[1]));
        }

        return new BenchmarkPlan(HexId.New(), cohort.Digest(), cohort.Revision, parameters, trials)
            .Require(cohort);
    }

    /// <summary>
    /// Refuses a plan that could not have come from this cohort: a missing or repeated case, a repeat
    /// outside the declared count, an arm the cohort never declared, a pair that is not two trials of
    /// one case in both arms, orders that are not 1..n once each, or a pair split apart in the order.
    /// </summary>
    public BenchmarkPlan Require(BenchmarkCohort cohort)
    {
        ArgumentNullException.ThrowIfNull(cohort);
        _ = HexId.Require(PlanId);
        _ = Sha256Hex.Parse(CohortSha256);
        _ = Parameters?.Require() ?? throw new DomainException(ErrorCode.InvalidInput);
        if (CohortSha256 != cohort.Require().Digest() || Revision != cohort.Revision ||
            cohort.Arms.Count != ArmsPerPair || Trials is null ||
            Trials.Count != cohort.Cases.Count * cohort.Repeats * ArmsPerPair)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        if (!Trials.Select(trial => trial.Order).Order().SequenceEqual(Enumerable.Range(1, Trials.Count)))
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        foreach (var pair in Trials.GroupBy(trial => trial.PairId, StringComparer.Ordinal))
        {
            RequirePair(cohort, pair.Key, [.. pair]);
        }

        if (Trials.GroupBy(trial => trial.PairId, StringComparer.Ordinal).Count()
            != cohort.Cases.Count * cohort.Repeats)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        return this;
    }

    /// <summary>The digest of the plan's meaning: its cohort, its parameters and its running order.</summary>
    public string Digest() => CanonicalJson.Hash(new
    {
        protocol = "codingassistant-benchmark-plan-v1",
        cohort = CohortSha256,
        revision = Revision,
        parameters = Parameters,
        trials = Trials.OrderBy(trial => trial.Order).Select(trial => new
        {
            trial.Order,
            trial.PairId,
            trial.CaseId,
            trial.Repeat,
            trial.Arm,
        }),
    }).Value;

    /// <summary>The slot a run claims to fill, or a refusal: a run outside the plan is not a trial.</summary>
    public BenchmarkTrialSlot Slot(int order) =>
        Trials.FirstOrDefault(trial => trial.Order == order) ?? throw new DomainException(ErrorCode.NotFound);

    /// <summary>The identifier a case and repeat always produce, so a pair cannot be renamed.</summary>
    public static string Name(string caseId, int repeat) =>
        $"{caseId}-r{repeat.ToString(System.Globalization.CultureInfo.InvariantCulture)}";

    private static void RequirePair(BenchmarkCohort cohort, string pairId, IReadOnlyList<BenchmarkTrialSlot> slots)
    {
        if (slots.Count != ArmsPerPair ||
            slots.Select(slot => slot.Arm).Distinct().Count() != ArmsPerPair ||
            slots.Any(slot => !cohort.Arms.Contains(slot.Arm)) ||
            slots.Select(slot => slot.CaseId).Distinct(StringComparer.Ordinal).Count() != 1 ||
            slots.Select(slot => slot.Repeat).Distinct().Count() != 1 ||
            slots[0].Repeat < 1 || slots[0].Repeat > cohort.Repeats ||
            pairId != Name(slots[0].CaseId, slots[0].Repeat) ||
            Math.Abs(slots[0].Order - slots[1].Order) != 1)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        _ = cohort.Case(slots[0].CaseId);
    }

    /// <summary>A stable ordering key for a pair under one seed. No clock, no randomness, no state.</summary>
    private static string Key(int seed, string pairId) => CanonicalJson.Hash(new
    {
        protocol = "codingassistant-benchmark-order-v1",
        seed,
        pair = pairId,
    }).Value;
}
