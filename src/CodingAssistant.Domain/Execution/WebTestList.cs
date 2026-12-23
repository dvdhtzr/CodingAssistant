using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Execution;

/// <summary>One thing a person does or should see on a page. Plain data that is never evaluated as a program.</summary>
public sealed record WebTestStep(string Action, string? Target = null, string? Value = null);

/// <summary>Where the test came from, so the same test can be used before and after a change.</summary>
public sealed record WebTestSource(string Kind, string Reference);

public sealed record WebTestCase(string Id, string Title, WebTestSource Source, IReadOnlyList<WebTestStep> Steps);

/// <summary>Names the test and step that broke a rule, so a model can correct exactly that.</summary>
public sealed class WebTestListException(string code, string where) : Exception(code)
{
    public string Code => Message;

    public string Where => where;
}

/// <summary>
/// The rules of a test list for a simple web project. They are the same as in <c>tools/m4/simple_web_test_list.mjs</c>,
/// which checks the list again before it is carried out: the same list gives the same text and the same hash in both.
/// </summary>
public static partial class WebTestListRules
{
    public const string Contract = "simple-web-steps-v1";
    public const int MaxTests = 20;
    public const int MaxSteps = 30;
    public const int MaxBytes = 65536;

    private static readonly string[] Sources = ["requirement", "owner", "bug-report", "existing-project"];

    private static readonly string[] Keys =
        ["Enter", "Escape", "Tab", "Backspace", "Delete", "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight"];

    private sealed record Rule(string? Target = null, string? Value = null, bool EmptyValue = false, int MaxValue = 200);

    // Every action, and the names its target and its value have in the saved list.
    private static readonly Dictionary<string, Rule> Actions = new(StringComparer.Ordinal)
    {
        ["open"] = new("page"),
        ["type"] = new("field", "text", EmptyValue: true),
        ["choose"] = new("field", "option", MaxValue: 120),
        ["tick"] = new("field"),
        ["untick"] = new("field"),
        ["click"] = new("name"),
        ["press"] = new("key"),
        ["reload"] = new(),
        ["restart"] = new(),
        ["expect"] = new(null, "text"),
        ["expect-near"] = new("near", "text"),
        ["expect-missing"] = new(null, "text"),
        ["expect-field"] = new("field", "text", EmptyValue: true),
    };

    public static IReadOnlyCollection<string> ActionNames => Actions.Keys;

    /// <summary>The one saved text of a list. Its hash is what the owner approves.</summary>
    public static string Canonical(IReadOnlyList<WebTestCase>? tests)
    {
        if (tests is null || tests.Count is < 1 or > MaxTests)
        {
            throw new WebTestListException("TEST_LIST_INVALID", "list");
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var text = new StringBuilder("{\"contract\":").Append(Quote(Contract)).Append(",\"tests\":[");
        for (var i = 0; i < tests.Count; i++)
        {
            Append(text.Append(i == 0 ? "" : ","), tests[i], "test " + (i + 1).ToString(CultureInfo.InvariantCulture), ids);
        }

        var json = text.Append("]}").ToString();
        return Encoding.UTF8.GetByteCount(json) <= MaxBytes ? json : throw new WebTestListException("TEST_LIST_INVALID", "list");
    }

    /// <summary>One step from a flat answer, with only the parts that its action has.</summary>
    public static WebTestStep Shape(string action, string? target, string? value) =>
        Actions.TryGetValue(action, out var rule)
            ? new WebTestStep(action, rule.Target is null ? null : target, rule.Value is null ? null : value)
            : new WebTestStep(action, target, value);

    /// <summary>Reads a list that <see cref="Canonical"/> wrote.</summary>
    public static IReadOnlyList<WebTestCase> Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        return [.. document.RootElement.GetProperty("tests").EnumerateArray().Select(test => new WebTestCase(
            test.GetProperty("id").GetString()!, test.GetProperty("title").GetString()!,
            new WebTestSource(test.GetProperty("source").GetProperty("kind").GetString()!,
                test.GetProperty("source").GetProperty("reference").GetString()!),
            [.. test.GetProperty("steps").EnumerateArray().Select(ReadStep)]))];
    }

    /// <summary>Fits free text, such as a requirement, into one line of a list.</summary>
    public static string Line(string text, int max = 200)
    {
        var clean = string.Join(' ', string.Concat(text.EnumerateRunes().Select(r => Printable(r) ? r.ToString() : " "))
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (clean.Length > max)
        {
            clean = clean[..(char.IsHighSurrogate(clean[max - 1]) ? max - 1 : max)].Trim();
        }

        return clean;
    }

    private static WebTestStep ReadStep(JsonElement step)
    {
        var action = step.GetProperty("action").GetString()!;
        var rule = Actions[action];
        return new WebTestStep(action, rule.Target is null ? null : step.GetProperty(rule.Target).GetString(),
            rule.Value is null ? null : step.GetProperty(rule.Value).GetString());
    }

    private static void Append(StringBuilder text, WebTestCase? test, string where, HashSet<string> ids)
    {
        if (test?.Id is null || !TestId().IsMatch(test.Id) || !ids.Add(test.Id) || !IsLine(test.Title, 200) || test.Source is null ||
            !Sources.Contains(test.Source.Kind, StringComparer.Ordinal) || !IsLine(test.Source.Reference, 200) ||
            test.Steps is null || test.Steps.Count is < 1 or > MaxSteps)
        {
            throw new WebTestListException("TEST_LIST_TEST_INVALID", where);
        }

        text.Append("{\"id\":").Append(Quote(test.Id)).Append(",\"title\":").Append(Quote(test.Title))
            .Append(",\"source\":{\"kind\":").Append(Quote(test.Source.Kind)).Append(",\"reference\":").Append(Quote(test.Source.Reference))
            .Append("},\"steps\":[");
        for (var i = 0; i < test.Steps.Count; i++)
        {
            Append(text.Append(i == 0 ? "" : ","), test.Steps[i], where + ", step " + (i + 1).ToString(CultureInfo.InvariantCulture));
        }

        text.Append("]}");

        // A test that ends without a check could never fail for the thing it just did.
        if (!test.Steps[^1].Action.StartsWith("expect", StringComparison.Ordinal))
        {
            throw new WebTestListException("TEST_LIST_CHECK_REQUIRED", where);
        }

        if (test.Steps.Count(s => s.Action == "restart") > 1)
        {
            throw new WebTestListException("TEST_LIST_STEP_INVALID", where);
        }
    }

    private static void Append(StringBuilder text, WebTestStep? step, string where)
    {
        if (step?.Action is null || !Actions.TryGetValue(step.Action, out var rule))
        {
            throw new WebTestListException("TEST_LIST_ACTION_UNKNOWN", where);
        }

        var target = rule.Target switch
        {
            null => step.Target is null,
            "page" => step.Target is { Length: <= 140 } && Page().IsMatch(step.Target),
            "key" => Keys.Contains(step.Target, StringComparer.Ordinal),
            _ => IsLine(step.Target, 120),
        };
        var value = rule.Value is null ? step.Value is null : (rule.EmptyValue && step.Value == "") || IsLine(step.Value, rule.MaxValue);
        if (!target || !value)
        {
            throw new WebTestListException("TEST_LIST_STEP_INVALID", where);
        }

        text.Append("{\"action\":").Append(Quote(step.Action));
        if (rule.Target is not null)
        {
            text.Append(",\"").Append(rule.Target).Append("\":").Append(Quote(step.Target!));
        }

        if (rule.Value is not null)
        {
            text.Append(",\"").Append(rule.Value).Append("\":").Append(Quote(step.Value!));
        }

        text.Append('}');
    }

    private static bool IsLine(string? text, int max) =>
        text is { Length: >= 1 } && text.Length <= max && text.Trim().Length == text.Length && text.EnumerateRunes().All(r => Printable(r) && r != Rune.ReplacementChar);

    private static bool Printable(Rune rune) => Rune.GetUnicodeCategory(rune) is not (UnicodeCategory.Control or UnicodeCategory.Format or
        UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);

    // Control characters are refused above, so these two are the only ones that JSON has to escape.
    private static string Quote(string text) =>
        "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,39}\z", RegexOptions.CultureInvariant)]
    private static partial Regex TestId();

    [GeneratedRegex(@"^(?:[A-Za-z0-9_-]+/){0,3}[A-Za-z0-9_-]+\.html\z", RegexOptions.CultureInvariant)]
    private static partial Regex Page();
}

public enum WebTestListStatus
{
    /// <summary>The local model is still writing the proposal.</summary>
    Writing,
    Proposed,
    Approved,
    Failed,
    Interrupted,
}

/// <summary>
/// A test list proposed from the approved requirements. It belongs to one plan and specification, not to one version of
/// the code, so the same approved tests can be run again after a repair. Approving it does not run anything.
/// </summary>
public sealed class WebTestList
{
    // For EF Core materialization only.
    private WebTestList()
    {
        Id = PlanSha256 = SpecificationSha256 = Model = "";
    }

    public string Id { get; private set; }

    public ProjectId ProjectId { get; private set; }

    /// <summary>The code whose visible names the model was shown.</summary>
    public string? RunId { get; private set; }

    public string PlanSha256 { get; private set; }

    public string SpecificationSha256 { get; private set; }

    public string Model { get; private set; }

    public string? ModelDigest { get; private set; }

    public WebTestListStatus Status { get; private set; }

    public string? TestsJson { get; private set; }

    public string? TestsSha256 { get; private set; }

    /// <summary>What the model proposed, kept when the owner changed it.</summary>
    public string? ProposedSha256 { get; private set; }

    public string? ErrorCode { get; private set; }

    public JobId? JobId { get; private set; }

    public DateTimeOffset CreatedUtc { get; private set; }

    public DateTimeOffset UpdatedUtc { get; private set; }

    public IReadOnlyList<WebTestCase> Tests => TestsJson is null ? [] : WebTestListRules.Read(TestsJson);

    public static WebTestList Start(ProjectId project, string runId, string planSha256, string specificationSha256, string model,
        string? modelDigest, DateTimeOffset now) => new()
        {
            Id = HexId.New(),
            ProjectId = project,
            RunId = HexId.Require(runId),
            PlanSha256 = planSha256,
            SpecificationSha256 = specificationSha256,
            Model = model,
            ModelDigest = modelDigest,
            Status = WebTestListStatus.Writing,
            CreatedUtc = now,
            UpdatedUtc = now,
        };

    public void AttachJob(JobId job) => JobId ??= job;

    public void Propose(IReadOnlyList<WebTestCase> tests, DateTimeOffset now)
    {
        Require(WebTestListStatus.Writing);
        Save(tests);
        (ProposedSha256, Status, UpdatedUtc) = (TestsSha256, WebTestListStatus.Proposed, now);
    }

    /// <summary>The owner approves exactly these tests, which may be fewer or corrected ones.</summary>
    public void Approve(string shownSha256, IReadOnlyList<WebTestCase> tests, DateTimeOffset now)
    {
        Require(WebTestListStatus.Proposed);
        if (shownSha256 != TestsSha256)
        {
            throw new DomainException(Domain.ErrorCode.StaleRevision);
        }

        var proposed = Tests.ToDictionary(t => t.Id, StringComparer.Ordinal);
        Save([.. tests.Select(t => WithOrigin(t, proposed.GetValueOrDefault(t.Id ?? "")))]);
        (Status, UpdatedUtc) = (WebTestListStatus.Approved, now);
    }

    public void Fail(string code, DateTimeOffset now) => End(WebTestListStatus.Failed, code, now);

    public void Interrupt(DateTimeOffset now) => End(WebTestListStatus.Interrupted, null, now);

    // A test that the owner wrote or changed no longer counts as derived from the requirement alone.
    private static WebTestCase WithOrigin(WebTestCase test, WebTestCase? proposed) =>
        proposed is null || test.Steps is null ? test with { Source = new WebTestSource("owner", test.Source?.Reference ?? "") }
        : test with { Source = test.Title == proposed.Title && test.Steps.SequenceEqual(proposed.Steps) ? proposed.Source : proposed.Source with { Kind = "owner" } };

    private void End(WebTestListStatus status, string? code, DateTimeOffset now)
    {
        if (Status == WebTestListStatus.Writing)
        {
            (Status, ErrorCode, UpdatedUtc) = (status, code, now);
        }
    }

    private void Save(IReadOnlyList<WebTestCase> tests)
    {
        try
        {
            TestsJson = WebTestListRules.Canonical(tests);
        }
        catch (WebTestListException exception)
        {
            throw new DomainException(Domain.ErrorCode.InvalidInput, exception);
        }

        TestsSha256 = Sha256Hex.Of(TestsJson).Value;
    }

    private void Require(WebTestListStatus status)
    {
        if (Status != status)
        {
            throw new DomainException(Domain.ErrorCode.InvalidState);
        }
    }
}
