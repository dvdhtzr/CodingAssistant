using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using static CodingAssistant.CodeAtlas.Tests.Smoke;

namespace CodingAssistant.CodeAtlas.Tests;

/// <summary>v1 Code Atlas smoke checks, ported section by section unchanged (12 checks).</summary>
public sealed class AgentToolAtlasTests
{
    [Fact]
    public void M8_16_agent_atlas_tools_are_host_mediated_and_read_only()
    {
        // M8.16: bounded agent-selected, host-mediated read-only source tools.
        // A tool request is data, never an Ollama/MAF native tool authorization.
        Check(AgentAtlasInspectionGateway.TryParseRequest(
            """{"toolRequest":{"name":"atlas.find_symbols","argument":"Widget"}}""",
            out var atlasRequest) &&
            atlasRequest is { Name: "atlas.find_symbols", Argument: "Widget" },
            "engineer may explicitly request only an allowlisted source inspection");
        Check(!AgentAtlasInspectionGateway.TryParseRequest(
            """{"summary":"A regular coding response.","files":[]}""", out _),
            "ordinary engineer source output is not hijacked as a tool request");
        Check(!AgentAtlasInspectionGateway.TryParseRequest(
            """{"summary":"Code containing the literal text \"toolRequest\" is fine.","files":[{"path":"app.js","content":"const toolRequest = 1;"}]}""",
            out _),
            "source with a toolRequest literal is not interpreted as a tool invocation");
        foreach (var badTool in new[] {
            """{"toolRequest":{"name":"shell.run","argument":"whoami"}}""",
            """{"toolRequest":{"name":"atlas.find_symbols","argument":"Widget","path":"../other"}}""",
            """{"toolRequest":{"name":"atlas.find_symbols","argument":"../secret"}},"extra":1}""",
            """{"toolRequest":{"name":"atlas.source_excerpt","argument":""}}""",
            """{"toolRequest":{"name":"atlas.find_symbols","argument":"bad\nsource"}}""",
            """{"toolRequest":{"name":"atlas.find_symbols","argument":"x"},"files":[{"path":"a.cs"}]}"""
        })
        {
            try
            {
                _ = AgentAtlasInspectionGateway.TryParseRequest(badTool, out _);
                Check(false, "unknown or extra agent tool capability was accepted");
            }
            catch (DomainException error) when (error.Error.Code == "MODEL_OUTPUT_REJECTED")
            {
                Check(true, "invalid agent tool requests fail closed");
            }
        }
        var toolSource = new[]
        {
            File("src/Widget.cs", """
                namespace Demo;
                public class Widget {
                    public void Save() {}
                }
                """),
            File("src/Caller.cs", """
                namespace Demo;
                public class Caller {
                    public void Execute() { new Widget().Save(); }
                }
                """),
            File("src/script.js", "export function widgetFlow() { return 1; }")
        };
        var toolSha = new string('c', 64);
        var searchTool = AgentAtlasInspectionGateway.Execute(toolSha, toolSource,
            new AtlasInspectionRequest("atlas.find_symbols", "Widget"));
        Check(searchTool.ResultCount is > 0 and <= 12 &&
            searchTool.Symbols.Any(x => x.Kind == "Class" &&
                x.Name == "Widget" && x.Path == "src/Widget.cs") &&
            searchTool.Symbols.All(x =>
                toolSource.Any(f => f.Path == x.Path)) &&
            searchTool.SourceRevision.Length == 64 &&
            searchTool.Relationships.Count == 0,
            "source lookup reveals only bounded symbols in exact persisted files");
        var widgetId = searchTool.Symbols.Single(x =>
            x.Kind == "Class" && x.Name == "Widget").Id;
        var edgesTool = AgentAtlasInspectionGateway.Execute(toolSha, toolSource,
            new AtlasInspectionRequest("atlas.get_relationships", widgetId));
        Check(edgesTool.ResultCount <= 16 &&
            edgesTool.Relationships.All(x => x.RelatedSymbolId.Length > 0 &&
                x.Kind.Length > 0) &&
            edgesTool.SourceRevision == searchTool.SourceRevision,
            "relationship observation is bounded to the same accepted revision");
        var excerptTool = AgentAtlasInspectionGateway.Execute(toolSha, toolSource,
            new AtlasInspectionRequest("atlas.source_excerpt", widgetId));
        Check(excerptTool.ResultCount == 1 &&
            excerptTool.SourceEvidence?.Path == "src/Widget.cs" &&
            excerptTool.SourceEvidence.Excerpt.Contains("class Widget",
                StringComparison.Ordinal) &&
            excerptTool.SourceEvidence.Excerpt.Length <= 1000,
            "source excerpt comes from only an already saved source file");
        var foreignTool = AgentAtlasInspectionGateway.Execute(toolSha, toolSource,
            new AtlasInspectionRequest("atlas.source_excerpt", "class:foreign"));
        Check(foreignTool.ResultCount == 0 && foreignTool.SourceEvidence is null,
            "unknown/cross-run symbol identifiers cannot expose foreign source");
        var reorderedTool = AgentAtlasInspectionGateway.Execute(toolSha,
            toolSource.Reverse().ToArray(),
            new AtlasInspectionRequest("atlas.find_symbols", "Widget"));
        Check(reorderedTool.SourceRevision == searchTool.SourceRevision &&
            reorderedTool.Symbols.Select(x => x.Id).SequenceEqual(
                searchTool.Symbols.Select(x => x.Id)),
            "tool lookup is source-revision-bound and file-order deterministic");
        foreach (var badInput in new[] {
            new AtlasInspectionRequest("shell", "Widget"),
            new AtlasInspectionRequest("atlas.find_symbols", "\rsecret"),
            new AtlasInspectionRequest("atlas.source_excerpt", new string('a', 81))
        })
        {
            try
            {
                _ = AgentAtlasInspectionGateway.Execute(toolSha, toolSource,
                    badInput);
                Check(false, "host allowed an invalid inspection request");
            }
            catch (DomainException error) when (error.Error.Code == "INVALID_INPUT")
            {
                Check(true, "host inspection dispatcher independently rejects bad requests");
            }
        }
    }

    [Fact]
    public void Typed_native_gateway_reuses_existing_bounded_saved_source_inspection()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var files = new[] { File("src/Widget.cs", "public class Widget { public void Save() {} }") };
        var plan = new string('c', 64);
        var inspector = new AtlasInspector();
        var typed = inspector.Inspect("atlas.find_symbols", "Widget", plan, files, cancellation);
        var legacy = inspector.TryInspect("""{"toolRequest":{"name":"atlas.find_symbols","argument":"Widget"}}""", plan, files);
        Assert.Equal(legacy, typed);
        var direct = AgentAtlasInspectionGateway.Execute(plan, files, new AtlasInspectionRequest("atlas.find_symbols", "Widget"));
        var id = direct.Symbols.Single(symbol => symbol.Kind == "Class" && symbol.Name == "Widget").Id;
        var relations = inspector.Inspect("atlas.get_relationships", id, plan, files, cancellation);
        Assert.InRange(relations.Observation.ResultCount, 0, 16);
        Assert.Equal(typed.Observation.SourceRevision, relations.Observation.SourceRevision);
        var excerpt = inspector.Inspect("atlas.source_excerpt", id, plan, files, cancellation);
        Assert.Equal(1, excerpt.Observation.ResultCount);
        Assert.Equal(typed.Observation.SourceRevision, excerpt.Observation.SourceRevision);
        Assert.Equal(0, inspector.Inspect("atlas.source_excerpt", "foreign", plan, files, cancellation).Observation.ResultCount);
        Assert.Throws<DomainException>(() => inspector.Inspect("shell", "private", plan, files, cancellation));
        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => inspector.Inspect("atlas.find_symbols", "Widget", plan, files, stopped.Token));
    }
}
