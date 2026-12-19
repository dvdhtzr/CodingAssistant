using System.Text;
using System.Text.Json;
using CodingAssistant.Application.Observatory;
using CodingAssistant.Domain.Observatory;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Tests;

public sealed class ObservatoryReadbackSanitizerTests
{
    [Theory]
    [InlineData(CaptureClassification.Response, "{\"segments\":[\"A notes page is ready.\"]}", true)]
    [InlineData(CaptureClassification.Response, "{\"segments\":[\"Authorization: Bearer private-canary\"]}", false)]
    [InlineData(CaptureClassification.Response, "{\"segments\":[\"private-\",\"canary\"]}", false)]
    [InlineData(CaptureClassification.Response, "{\"segments\":[\"safe\"],\"thinking\":\"untrusted\"}", false)]
    [InlineData(CaptureClassification.Response, "{\"segments\":[\"first\"],\"segments\":[\"second\"]}", false)]
    [InlineData(CaptureClassification.Response, "{\"omitted\":true,\"reason\":\"ContentUnavailableOrUnsafe\"}", true)]
    [InlineData(CaptureClassification.Instructions, "{\"messages\":[{\"index\":0,\"role\":\"system\",\"content\":\"Use a form.\",\"omitted\":false}]}", true)]
    [InlineData(CaptureClassification.Instructions, "{\"messages\":[{\"index\":0,\"role\":\"user\",\"content\":\"Use a form.\",\"omitted\":false}]}", false)]
    [InlineData(CaptureClassification.Context, "{\"messages\":[{\"index\":1,\"role\":\"user\",\"content\":null,\"omitted\":true}]}", true)]
    [InlineData(CaptureClassification.Context, "{\"messages\":[{\"index\":1,\"role\":\"user\",\"content\":\"hidden\",\"omitted\":true}]}", false)]
    [InlineData(CaptureClassification.ProviderRequest, "{\"messages\":[{\"role\":\"system\"},{\"role\":\"user\"}],\"stream\":false,\"think\":false}", true)]
    [InlineData(CaptureClassification.ProviderRequest, "{\"messages\":[{\"role\":\"system\",\"content\":\"Use a form.\"},{\"role\":\"user\"}]}", false)]
    [InlineData(CaptureClassification.ProviderRequest, "{\"messages\":[{\"role\":\"system\",\"content\":\"Use a form.\"}],\"think\":true}", false)]
    [InlineData(CaptureClassification.ProviderResponse, "{\"message\":{\"role\":\"assistant\",\"content\":\"A notes page is ready.\"},\"done\":true,\"eval_count\":17}", true)]
    [InlineData(CaptureClassification.ProviderResponse, "{\"message\":{\"role\":\"assistant\",\"thinking\":\"untrusted\"}}", false)]
    [InlineData(CaptureClassification.AtlasResult, "{\"name\":\"atlas.find_symbols\",\"coverage\":\"MARKUP_STATIC_REFERENCES_ONLY\",\"resultCount\":0,\"symbols\":[],\"relationships\":[],\"sourceEvidence\":null}", true)]
    [InlineData(CaptureClassification.AtlasResult, "{\"name\":\"atlas.find_symbols\",\"coverage\":\"MARKUP_STATIC_REFERENCES_ONLY\",\"resultCount\":1,\"symbols\":[],\"relationships\":[],\"sourceEvidence\":null}", false)]
    public void Readback_accepts_only_current_safe_classified_projections(CaptureClassification classification, string json, bool expected)
    {
        var now = DateTimeOffset.UtcNow;
        var identity = new CaptureIdentity(ProjectId.New(), HexId.New(), HexId.New(), 1,
            classification is CaptureClassification.AtlasArguments or CaptureClassification.AtlasResult ? 1 : null,
            1, RecordingLevel.FullProtocol, classification, now, now.AddDays(1), true, false, Encoding.UTF8.GetByteCount(json));
        using var document = JsonDocument.Parse(json);
        Assert.Equal(expected, CaptureSanitizer.SafeReadback(identity, document.RootElement, ["private-canary"]));
    }

    [Fact]
    public void Current_known_value_can_refuse_previously_safe_projection()
    {
        var project = ProjectId.New();
        using var safe = CaptureSanitizer.Text(project, project, CaptureClassification.Response, ["A notes page is ready."], []);
        Assert.NotNull(safe);
        var now = DateTimeOffset.UtcNow;
        var identity = new CaptureIdentity(project, HexId.New(), HexId.New(), 1, null, 1, RecordingLevel.Detailed,
            CaptureClassification.Response, now, now.AddDays(1), safe.Redacted, false, safe.Bytes.Length);
        using var document = JsonDocument.Parse(safe.Bytes);
        Assert.True(CaptureSanitizer.SafeReadback(identity, document.RootElement, []));
        Assert.False(CaptureSanitizer.SafeReadback(identity, document.RootElement, ["A notes page is ready."]));
    }
}
