using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using static CodingAssistant.CodeAtlas.Tests.Smoke;

namespace CodingAssistant.CodeAtlas.Tests;

/// <summary>v1 Code Atlas smoke checks, ported section by section unchanged (37 checks).</summary>
public sealed class CSharpAtlasTests
{
    [Fact]
    public void Syntax_projection_is_bounded_deterministic_and_source_backed()
    {

        var input = new[]
        {
            File("Demo/Demo.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />"),
            File("Demo/Domain/ItemA.cs", """
                namespace Demo.Domain;
                public partial class Item
                {
                    public int Id { get; set; }
                    public void Save() {}
                }
                """),
            File("Demo/Domain/ItemB.cs", """
                namespace Demo.Domain;
                public partial class Item
                {
                    public void Load(string value) {}
                }
                """),
            File("Demo/Domain/IItemStore.cs", """
                namespace Demo.Domain;
                public interface IItemStore { Item Find(int id); }
                """),
            File("Demo/Services/ItemService.cs", """
                namespace Demo.Services;
                public class ItemService
                {
                    public ItemService(Demo.Domain.IItemStore store) {}
                    public void Add(Demo.Domain.Item item) {}
                    public void Add(int id) {}
                }
                """),
            File("Demo/Web/app.ts", "export const add = (n: number) => n + 1;")
        };
        var graph = CodeAtlasIndexer.Index("run-one", input);
        Check(graph.Coverage == "MIXED_CSHARP_STATIC_ECMA_STRUCTURE",
            "C# static semantics and JS/TS structure are reported distinctly");
        Check(graph.Diagnostics.Count == 0, "clean diagnostics");
        Check(graph.Nodes.Count(n => n.Kind == "Project") == 1, "one project");
        Check(graph.Nodes.Count(n => n.Kind == "File") == 6, "all file types shown");
        Check(graph.Nodes.Any(n => n.Kind == "File" && n.Path == "Demo/Web/app.ts"),
            "TypeScript file remains source-backed");
        Check(graph.Nodes.Any(n => n.Kind == "Function" &&
            n.Path == "Demo/Web/app.ts" && n.Name == "add(arrow)"),
            "saved TypeScript arrow function is visible without claiming call resolution");
        Check(graph.Nodes.Count(n => n.Kind == "Class" &&
            n.QualifiedName.EndsWith("Demo.Domain.Item", StringComparison.Ordinal)) == 1,
            "partial C# type declarations are one logical class");
        Check(graph.Nodes.Count(n => n.Kind == "Method" &&
            n.Name.StartsWith("Add(", StringComparison.Ordinal)) == 2,
            "method overloads remain distinct");
        Check(graph.Nodes.Count(n => n.Kind == "Constructor") == 1,
            "constructor indexed");
        Check(graph.Nodes.Any(n => n.Kind == "Interface" &&
            n.Name == "IItemStore"), "interface indexed");
        Check(graph.Edges.Any(e => e.Kind == "Declares"),
            "source declaration edges exist");
        Check(graph.Edges.All(e =>
            graph.Nodes.Any(n => n.Id == e.SourceId) &&
            graph.Nodes.Any(n => n.Id == e.TargetId)),
            "all graph edges have valid endpoints");
        var reordered = CodeAtlasIndexer.Index("run-one",
            input.Reverse().ToArray());
        Check(graph.SourceRevision == reordered.SourceRevision,
            "content revision independent of input order");
        Check(graph.Nodes.Select(n => n.Id).SequenceEqual(
            reordered.Nodes.Select(n => n.Id)), "node identities deterministic");
        var modified = CodeAtlasIndexer.Index("run-one",
            input.Select(f => f.Path == "Demo/Web/app.ts"
                ? f with { Content = "export const changed = true;" }
                : f).ToArray());
        Check(graph.SourceRevision != modified.SourceRevision,
            "revisions reflect changed source");
        var bad = CodeAtlasIndexer.Index("run-one",
            input.Concat(new[]
            {
                File("../private.cs", "class Escape {}"),
                File("Demo/Broken.cs", "namespace Demo; class Broken { public void")
            }).ToArray());
        Check(bad.Diagnostics.Contains("UNSAFE_PATH_EXCLUDED"),
            "unsafe source path rejected");
        Check(bad.Diagnostics.Any(d => d.StartsWith("INCOMPLETE_CSHARP:",
            StringComparison.Ordinal)), "incomplete C# source diagnosed");
        Check(bad.Coverage == "MIXED_PARTIAL_CSHARP_ECMA_STRUCTURE",
            "invalid C# plus TypeScript must never be reported fully analyzed");
        Check(!bad.Nodes.Any(n => n.Path == "../private.cs"),
            "unsafe source not represented");
    }

    [Fact]
    public void Only_resolved_source_backed_relationships_are_graphed_and_traced()
    {
        // M4: only Roslyn-resolved, source-backed relationships may become graph edges.
        var semanticFiles = new[]
        {
            File("Sample/Sample.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"/>"),
            File("Sample/Domain/IStore.cs", """
                namespace Sample;
                public interface IStore { void Save(); }
                """),
            File("Sample/Domain/SqlStore.cs", """
                namespace Sample;
                public class SqlStore : IStore { public void Save() {} }
                """),
            File("Sample/Services/OrderService.cs", """
                namespace Sample;
                public abstract class BaseService {}
                public class OrderService : BaseService
                {
                    private readonly IStore _store;
                    public OrderService(IStore store) { _store = store; }
                    public void Place() { _store.Save(); Helper(); }
                    private void Helper() {}
                }
                """)
        };
        var semantic = CodeAtlasIndexer.Index("run-semantic", semanticFiles);
        Check(semantic.Coverage == "STATIC_SEMANTIC",
            "complete C# source gets static semantic coverage");
        string SemanticId(string kind, string ending) =>
            semantic.Nodes.Single(n => n.Kind == kind &&
                n.QualifiedName.EndsWith(ending, StringComparison.Ordinal)).Id;
        bool Link(string from, string to, string kind) =>
            semantic.Edges.Any(e => e.SourceId == from &&
                e.TargetId == to && e.Kind == kind &&
                e.Resolution == "ResolvedStatic" &&
                e.EvidencePath?.EndsWith(".cs", StringComparison.Ordinal) == true &&
                e.EvidenceLine > 0);
        var orderService = SemanticId("Class", "|Sample.OrderService");
        var baseService = SemanticId("Class", "|Sample.BaseService");
        var storeContract = SemanticId("Interface", "|Sample.IStore");
        var concreteStore = SemanticId("Class", "|Sample.SqlStore");
        var place = SemanticId("Method", "|Sample.OrderService.Place()");
        var helper = SemanticId("Method", "|Sample.OrderService.Helper()");
        var saveContract = SemanticId("Method", "|Sample.IStore.Save()");
        Check(Link(orderService, baseService, "Inherits"),
            "type inheritance is resolved with source evidence");
        Check(Link(concreteStore, storeContract, "Implements"),
            "interface implementation is statically resolved");
        Check(Link(orderService, storeContract, "ConstructorDependsOn"),
            "constructor dependency points to the declared interface");
        Check(Link(place, helper, "Calls"),
            "same-class invocation resolves its exact declared target");
        Check(Link(place, saveContract, "Calls"),
            "interface dispatch records compile-time target, not imagined implementation");
        Check(!semantic.Edges.Any(e => e.Kind == "Calls" &&
            e.TargetId == SemanticId("Method", "|Sample.SqlStore.Save()") &&
            e.SourceId == place),
            "interface call is never misreported as the concrete runtime dispatch");

        var isolated = CodeAtlasIndexer.Index("run-scope", new[]
        {
            File("One/One.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"/>"),
            File("One/A.cs", """
                namespace One;
                public class A { public void Go() { Two.B.Action(); } }
                """),
            File("Two/Two.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"/>"),
            File("Two/B.cs", """
                namespace Two;
                public class B { public static void Action() {} }
                """),
        });
        Check(!isolated.Edges.Any(e => e.Kind == "Calls"),
            "no cross-project calls without declared project reference semantics");

        var projectGraph = CodeAtlasIndexer.Index("run-project", new[]
        {
            File("One/One.csproj", """
                <Project Sdk="Microsoft.NET.Sdk"><ItemGroup>
                <ProjectReference Include="../Two/Two.csproj"/>
                </ItemGroup></Project>
                """),
            File("Two/Two.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\" />")
        });
        var sourceProject = projectGraph.Nodes.Single(n =>
            n.Kind == "Project" && n.Path == "One/One.csproj");
        var targetProject = projectGraph.Nodes.Single(n =>
            n.Kind == "Project" && n.Path == "Two/Two.csproj");
        Check(projectGraph.Edges.Any(e => e.Kind == "ProjectReferences" &&
            e.SourceId == sourceProject.Id && e.TargetId == targetProject.Id &&
            e.Resolution == "LiteralProjectReference" &&
            e.EvidencePath == "One/One.csproj" && e.EvidenceLine > 0),
            "literal in-repo project reference is grounded without evaluating MSBuild");
        var conditional = CodeAtlasIndexer.Index("run-project", new[]
        {
            File("One/One.csproj", """
                <Project><ItemGroup Condition="'$(Enable)' == 'true'">
                <ProjectReference Include="../Two/Two.csproj"/>
                </ItemGroup></Project>
                """),
            File("Two/Two.csproj", "<Project/>")
        });
        Check(!conditional.Edges.Any(e => e.Kind == "ProjectReferences") &&
            conditional.Diagnostics.Any(d => d.StartsWith(
                "CONDITIONAL_PROJECT_REFERENCE_UNRESOLVED:", StringComparison.Ordinal)),
            "computed or conditional project dependency is not claimed as active");
        var externalXml = CodeAtlasIndexer.Index("run-project", new[]
        {
            File("One/One.csproj", """
                <!DOCTYPE Project [ <!ENTITY external SYSTEM "file:///etc/passwd"> ]>
                <Project>&external;</Project>
                """)
        });
        Check(externalXml.Diagnostics.Any(d => d.StartsWith(
            "INVALID_PROJECT_XML:", StringComparison.Ordinal)),
            "untrusted MSBuild XML DTD is rejected without reading external resources");

        // M4 path tracing: honor edge direction, bounded hops and actual evidence.
        var route = CodeAtlasPathFinder.Trace(semantic, place, helper);
        Check(route.Found && route.NodeIds.SequenceEqual(new[] { place, helper }) &&
            route.Edges.Single().Kind == "Calls",
            "method call trace identifies the real direct edge");
        Check(!CodeAtlasPathFinder.Trace(semantic, helper, place).Found,
            "reverse call direction does not fabricate a caller relationship");
        Check(CodeAtlasPathFinder.Trace(semantic, place, saveContract,
            maxHops: 1).Found,
            "single-hop method call tracing is available");
        var indirect = CodeAtlasPathFinder.Trace(semantic, orderService, saveContract,
            maxHops: 3);
        Check(indirect.Found && indirect.NodeIds.First() == orderService &&
            indirect.NodeIds.Last() == saveContract && indirect.Edges.Count >= 2,
            "constructor dependency plus interface declaration yields a bounded path");
        Check(!CodeAtlasPathFinder.Trace(semantic, orderService, saveContract,
            maxHops: 1).Found,
            "hop limit rejects multi-edge relationships");
        var pathRejected = false;
        try
        { _ = CodeAtlasPathFinder.Trace(semantic, place, helper, maxHops: 13); }
        catch (DomainException e) when (e.Error.Code == "INVALID_INPUT") { pathRejected = true; }
        Check(pathRejected, "unbounded graph path request is rejected");
        pathRejected = false;
        try
        { _ = CodeAtlasPathFinder.Trace(semantic, "unknown", helper); }
        catch (DomainException e) when (e.Error.Code == "NOT_FOUND") { pathRejected = true; }
        Check(pathRejected, "unknown symbol identity is rejected");
    }
}
