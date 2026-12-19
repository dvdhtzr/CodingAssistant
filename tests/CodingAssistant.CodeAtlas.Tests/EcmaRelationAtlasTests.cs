using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using static CodingAssistant.CodeAtlas.Tests.Smoke;

namespace CodingAssistant.CodeAtlas.Tests;

/// <summary>v1 Code Atlas smoke checks, ported section by section unchanged (24 checks).</summary>
public sealed class EcmaRelationAtlasTests
{
    [Fact]
    public void M8_12_only_unique_explicit_type_clauses_link()
    {
        // M8.12: only unique explicit JS/TS type clauses create type links.
        var m812Sources = new[]
        {
            File("ts/main.ts", """
                import { Parent as Base, IService as Contract, IRoot } from './types';
                class Child extends Base implements Contract, IRoot { run() {} }
                interface IChild extends Contract, IRoot { }
                class LocalBase { }
                class LocalChild extends LocalBase { }
                interface ILocal { }
                interface IDerived extends ILocal { }
                class Unknown extends Missing { }
                class Generic extends factory() { }
                const fabricated = "class Fake extends Base {}";
                // class Comment extends Base {}
                """),
            File("ts/types.ts", """
                export class Parent { }
                export interface IService { serve(): void; }
                export interface IRoot { root(): void; }
                class Hidden { }
                """)
        };
        var m812Graph = CodeAtlasIndexer.Index("ecma-types-run", m812Sources);
        var m812Inherits = m812Graph.Edges.Where(e => e.Kind == "Inherits").ToArray();
        var m812Implements = m812Graph.Edges.Where(e => e.Kind == "Implements").ToArray();
        Check(m812Graph.Coverage == "ECMA_STRUCTURE_ONLY" &&
            m812Inherits.Length == 5 && m812Implements.Length == 2,
            "bare type clauses expected five inheritance/two implementation links; actual " +
            m812Graph.Coverage + " inherit=" + m812Inherits.Length +
            " impl=" + m812Implements.Length + "; edges: " +
            string.Join("; ", m812Graph.Edges.Where(e =>
                e.Kind is "Inherits" or "Implements").Select(e =>
                    m812Graph.Nodes.Single(n => n.Id == e.SourceId).Name + " " +
                    e.Kind + " " +
                    m812Graph.Nodes.Single(n => n.Id == e.TargetId).Name)));
        AtlasNode M812Node(string path, string kind, string name) =>
            m812Graph.Nodes.Single(n => n.Path == path &&
                n.Kind == kind && n.Name == name);
        var m812Child = M812Node("ts/main.ts", "Class", "Child");
        var m812Base = M812Node("ts/types.ts", "Class", "Parent");
        var m812Contract = M812Node("ts/types.ts", "Interface", "IService");
        var m812RootInterface = M812Node("ts/types.ts", "Interface", "IRoot");
        Check(m812Inherits.Any(e => e.SourceId == m812Child.Id &&
            e.TargetId == m812Base.Id) &&
            m812Implements.Any(e => e.SourceId == m812Child.Id &&
                e.TargetId == m812Contract.Id) &&
            m812Implements.Any(e => e.SourceId == m812Child.Id &&
                e.TargetId == m812RootInterface.Id),
            "aliases connect a JS/TS class to actual direct exported type nodes");
        var m812Interface = M812Node("ts/main.ts", "Interface", "IChild");
        Check(m812Inherits.Any(e => e.SourceId == m812Interface.Id &&
            e.TargetId == m812Contract.Id) &&
            m812Inherits.Any(e => e.SourceId == m812Interface.Id &&
                e.TargetId == m812RootInterface.Id) &&
            m812Inherits.Any(e =>
                e.SourceId == M812Node("ts/main.ts", "Class", "LocalChild").Id &&
                e.TargetId == M812Node("ts/main.ts", "Class", "LocalBase").Id) &&
            m812Inherits.Any(e =>
                e.SourceId == M812Node("ts/main.ts", "Interface", "IDerived").Id &&
                e.TargetId == M812Node("ts/main.ts", "Interface", "ILocal").Id),
            "same-file classes and interface extensions retain source ownership");
        Check(m812Graph.Edges.Where(e =>
            e.Kind is "Inherits" or "Implements").All(e =>
            e.Resolution == "ExplicitEcmaTypeClause" &&
            e.EvidencePath == "ts/main.ts" && e.EvidenceLine > 0),
            "each relationship identifies the exact source type clause");
        Check(!m812Graph.Edges.Any(e => e.Kind == "Calls") &&
            !m812Graph.Nodes.Any(n => n.Name is "Fake" or "Comment"),
            "strings, comments, dynamic mixins and unknown calls remain inert");
        var m812Trace = CodeAtlasPathFinder.Trace(m812Graph,
            m812Child.Id, m812Base.Id);
        Check(m812Trace.Found && m812Trace.Edges.Count == 1 &&
            m812Trace.Edges[0].Kind == "Inherits",
            "bounded graph path tracing follows explicit type clause evidence");
        var m812Reordered = CodeAtlasIndexer.Index("ecma-types-run",
            m812Sources.Reverse().ToArray());
        Check(m812Graph.SourceRevision == m812Reordered.SourceRevision &&
            m812Graph.Edges.Select(e => (e.Kind, e.SourceId, e.TargetId))
                .SequenceEqual(m812Reordered.Edges.Select(e =>
                    (e.Kind, e.SourceId, e.TargetId))),
            "type relations stay deterministic across reordered source files");
        var m812Ambiguous = CodeAtlasIndexer.Index("ambiguous-types", new[]
        {
            File("src/main.ts", """
                import { Parent as Duplicated } from './types';
                import { Parent as Duplicated } from './types';
                class DuplicatedUser extends Duplicated {}
                class Other extends Factory<Thing> {}
                class Parent {}
                class Parent {}
                class Conflict extends Parent {}
                class BadContract implements Parent {}
                """),
            File("src/types.ts", "export class Parent {}")
        });
        Check(!m812Ambiguous.Edges.Any(e =>
            e.Kind is "Inherits" or "Implements"),
            "repeated imports, duplicate declarations, generics and wrong kinds fail closed");
        var m812Private = CodeAtlasIndexer.Index("private-types", new[]
        {
            File("main.ts", """
                import { Private } from './other';
                class Child extends Private {}
                const Mask = class Internal {};
                class ShouldNotResolve extends Internal {}
                """),
            File("other.ts", "class Private {}")
        });
        Check(!m812Private.Edges.Any(e => e.Kind == "Inherits"),
            "private imported types and class expressions cannot resolve as inheritance");
    }

    [Fact]
    public void M8_13_direct_named_function_calls_are_source_backed()
    {
        // M8.13: direct, source-backed named function invocation relationships.
        var directCallSources = new[]
        {
            File("src/main.ts", """
                import { work as remote, type IWorker } from './service';
                import type { typeCall } from './service';
                function local() {}
                export function orchestrate() {
                    local();
                    remote();
                    local();
                    typeCall();
                    obj.local();
                    new local();
                    const fake = "local(); remote();";
                    // remote();
                }
                export function facade() {
                    return local();
                }
                export async function asyncStart() {
                    await remote();
                }
                export function shadowed() {
                    const local = () => 5;
                    local();
                }
                export function nested() {
                    const callback = () => remote();
                }
                export function withParameter(local) {
                    local();
                }
                """),
            File("src/service.ts", """
                export function work() { return true; }
                export function typeCall() { return false; }
                export const arrow = () => true;
                """)
        };
        var directCallGraph = CodeAtlasIndexer.Index("direct-call-run", directCallSources);
        var directCalls = directCallGraph.Edges.Where(e => e.Kind == "Calls").ToArray();
        Check(directCallGraph.Coverage == "ECMA_STRUCTURE_ONLY" &&
            directCalls.Length == 4,
            "four uniquely proven direct JS/TS function call relationships");
        var directCallNodes = directCallGraph.Nodes;
        var orchestrateNode = directCallNodes.Single(n =>
            n.Kind == "Function" && n.Path == "src/main.ts" &&
            n.Name.StartsWith("orchestrate(", StringComparison.Ordinal));
        var localFunction = directCallNodes.Single(n =>
            n.Kind == "Function" && n.Path == "src/main.ts" &&
            n.Name.StartsWith("local(", StringComparison.Ordinal));
        var workFunction = directCallNodes.Single(n =>
            n.Kind == "Function" && n.Path == "src/service.ts" &&
            n.Name.StartsWith("work(", StringComparison.Ordinal));
        Check(directCalls.Any(e => e.SourceId == orchestrateNode.Id &&
            e.TargetId == localFunction.Id) &&
            directCalls.Any(e => e.SourceId == orchestrateNode.Id &&
            e.TargetId == workFunction.Id),
            "local function calls and named imported aliases resolve to actual functions");
        Check(directCalls.All(e => e.EvidencePath == "src/main.ts" &&
            e.EvidenceLine > 0 &&
            e.Resolution == "ExplicitEcmaDirectCallSyntax"),
            "every call edge carries exact source syntax provenance");
        Check(!directCalls.Any(e => directCallNodes.Any(n =>
            n.Id == e.SourceId && n.Name.StartsWith("shadowed(",
                StringComparison.Ordinal))) &&
            !directCalls.Any(e => directCallNodes.Any(n =>
            n.Id == e.SourceId && n.Name.StartsWith("nested(",
                StringComparison.Ordinal))) &&
            !directCalls.Any(e => directCallNodes.Any(n =>
            n.Id == e.SourceId && n.Name.StartsWith("withParameter(",
                StringComparison.Ordinal))),
            "shadowed names, nested arrows and parameterized callers yield no guesses");
        Check(!directCalls.Any(e => directCallNodes.Any(n =>
            n.Id == e.TargetId && n.Name.StartsWith("typeCall(",
                StringComparison.Ordinal))),
            "type-only imports cannot be mistaken for executable call targets");
        var directCallTrace = CodeAtlasPathFinder.Trace(directCallGraph,
            orchestrateNode.Id, workFunction.Id);
        Check(directCallTrace.Found && directCallTrace.Edges.Count == 1 &&
            directCallTrace.Edges[0].Kind == "Calls",
            "verified syntax-level caller/callee edges are navigable");
        var directCallReordered = CodeAtlasIndexer.Index("direct-call-run",
            directCallSources.Reverse().ToArray());
        Check(directCallGraph.SourceRevision == directCallReordered.SourceRevision &&
            directCallGraph.Edges.Select(e => (e.Kind, e.SourceId, e.TargetId))
                .SequenceEqual(directCallReordered.Edges.Select(e =>
                    (e.Kind, e.SourceId, e.TargetId))),
            "call evidence stays deterministic after source file reordering");
        var directCallAmbiguous = CodeAtlasIndexer.Index("ambiguous-calls", new[]
        {
            File("main.js", """
                function duplicate() {}
                function duplicate(value) {}
                function start() { duplicate(); }
                function mutable() {}
                mutable = other;
                function dangerous() { mutable(); }
                function unsafe() { eval("function helper() {}"); helper(); }
                function destructured() {
                    const { helper } = object;
                    helper();
                }
                """)
        });
        Check(!directCallAmbiguous.Edges.Any(e => e.Kind == "Calls"),
            "ambiguous, reassigned, eval and destructured callable names fail closed");
    }

    [Fact]
    public void M8_14_parameterized_callers_and_immutable_arrows()
    {
        // M8.14: safely parsed parameterized callers and immutable arrows.
        var m814Sources = new[]
        {
            File("src/runner.ts", """
                import { arrowRemote as aliasArrow, service } from './service';
                function local(value: number) { return value; }
                const localArrow = (value: number) => value;
                export function run(value: number) {
                    local(value);
                    localArrow(value);
                    aliasArrow(value);
                    service(value);
                }
                export function typed(value: number): void {
                    aliasArrow(value);
                }
                function zero() {
                    localArrow();
                }
                function shadowed(local) {
                    local();
                }
                function otherParam(local: number) {
                    aliasArrow();
                }
                function defaultParam(local = 1) {
                    aliasArrow();
                }
                function destructured({ local }) {
                    aliasArrow();
                }
                function generic(value: Array<number>) {
                    aliasArrow();
                }
                """),
            File("src/service.ts", """
                export const arrowRemote = (value) => value;
                export function service(value) { return value; }
                """)
        };
        var m814Graph = CodeAtlasIndexer.Index("ecma-parameter-call-run", m814Sources);
        var m814Calls = m814Graph.Edges.Where(e => e.Kind == "Calls").ToArray();
        Check(m814Graph.Coverage == "ECMA_STRUCTURE_ONLY" &&
            m814Calls.Length == 7,
            "parameterized callers and immutable arrows yield seven direct call edges: " +
            "coverage=" + m814Graph.Coverage +
            " count=" + m814Calls.Length +
            " edges=" + string.Join(" | ", m814Calls.Select(e =>
                m814Graph.Nodes.Single(n => n.Id == e.SourceId).Name +
                " -> " + m814Graph.Nodes.Single(n => n.Id == e.TargetId).Name)) +
            " nodes=" + string.Join(" | ", m814Graph.Nodes.Where(n =>
                n.Kind == "Function").Select(n => n.Path + ":" + n.Name)));
        AtlasNode M814Function(string path, string name) =>
            m814Graph.Nodes.Single(n => n.Kind == "Function" &&
                n.Path == path && n.Name.StartsWith(name + "(",
                    StringComparison.Ordinal));
        var m814Run = M814Function("src/runner.ts", "run");
        var m814Typed = M814Function("src/runner.ts", "typed");
        var m814Local = M814Function("src/runner.ts", "local");
        var m814Arrow = M814Function("src/runner.ts", "localArrow");
        var m814Remote = M814Function("src/service.ts", "arrowRemote");
        var m814Service = M814Function("src/service.ts", "service");
        Check(new[] { m814Local.Id, m814Arrow.Id, m814Remote.Id,
            m814Service.Id }.All(id =>
            m814Calls.Any(e => e.SourceId == m814Run.Id &&
                e.TargetId == id)),
            "parameterized callers resolve local, arrow and imported callable targets");
        Check(m814Calls.Any(e => e.SourceId == m814Typed.Id &&
            e.TargetId == m814Remote.Id) &&
            m814Calls.All(e =>
                e.Resolution == "ExplicitEcmaDirectCallSyntax" &&
                e.EvidencePath == "src/runner.ts" && e.EvidenceLine > 0),
            "simple typed return annotation and evidence are preserved");
        Check(new[] { "shadowed", "defaultParam", "destructured", "generic" }
            .All(name => !m814Calls.Any(e =>
                e.SourceId == M814Function("src/runner.ts", name).Id)),
            "shadowed and unsupported parameter grammars never create calls");
        var m814Trace = CodeAtlasPathFinder.Trace(m814Graph,
            m814Run.Id, m814Remote.Id);
        Check(m814Trace.Found && m814Trace.Edges.Count == 1 &&
            m814Trace.Edges[0].Kind == "Calls",
            "direct calls to imported immutable arrows remain navigable");
        var m814Reordered = CodeAtlasIndexer.Index("ecma-parameter-call-run",
            m814Sources.Reverse().ToArray());
        Check(m814Graph.SourceRevision == m814Reordered.SourceRevision &&
            m814Graph.Edges.Select(e => (e.Kind, e.SourceId, e.TargetId))
                .SequenceEqual(m814Reordered.Edges.Select(e =>
                    (e.Kind, e.SourceId, e.TargetId))),
            "parameterized-call evidence stable under source file reordering");
        var m814Unsafe = CodeAtlasIndexer.Index("unsafe-targets", new[]
        {
            File("main.ts", """
                import { changed as named } from './service';
                function call() { named(); }
                function original() { return 1; }
                const immutableArrow = () => 1;
                function mutates() {
                    immutableArrow();
                    original();
                }
                """),
            File("service.ts", """
                export const changed = () => 1;
                changed = another;
                """)
        });
        Check(!m814Unsafe.Edges.Any(e => e.Kind == "Calls" &&
            m814Unsafe.Nodes.Any(n => n.Id == e.TargetId &&
                n.Path == "service.ts")),
            "reassigned named exports cannot become imported call links");
    }
}
