using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using static CodingAssistant.CodeAtlas.Tests.Smoke;

namespace CodingAssistant.CodeAtlas.Tests;

/// <summary>v1 Code Atlas smoke checks, ported section by section unchanged (28 checks).</summary>
public sealed class EcmaAtlasTests
{
    [Fact]
    public void M8_2_js_ts_declarations_are_never_runtime_facts()
    {
        // M8.2: source-only JS/TS declarations are never runtime/semantic facts.
        var ecmaFiles = new[]
        {
            File("ui/Screen.tsx", """
                // class NotReal { ghost() {} }
                const trap = "function Fabricated() { }";
                export interface IHandler { process(value: string): void; }
                export class Screen {
                  constructor(handler: IHandler) {}
                  public render(value: string): void {}
                }
                export function Start() { return null; }
                export const Panel = (props: Props) => <div />;
                """),
            File("ui/Helper.js", """
                export class Helper { run(value) {} }
                export const twice = n => n * 2;
                const pattern = /class Phantom/;
                """)
        };
        var ecmaGraph = CodeAtlasIndexer.Index("ecma-run", ecmaFiles);
        Check(ecmaGraph.Coverage == "ECMA_STRUCTURE_ONLY" &&
            ecmaGraph.Diagnostics.Count == 0,
            "JS/TS coverage says structural only, without false semantic claims");
        Check(ecmaGraph.Nodes.Any(n => n.Kind == "Interface" &&
            n.Name == "IHandler" && n.Path == "ui/Screen.tsx" && n.Line == 3),
            "TypeScript interface has precise saved source location");
        Check(ecmaGraph.Nodes.Any(n => n.Kind == "Class" &&
            n.Name == "Screen" && n.Path == "ui/Screen.tsx"),
            "TSX class is indexed from source");
        Check(ecmaGraph.Nodes.Any(n => n.Kind == "Constructor" &&
            n.Name.StartsWith("constructor(", StringComparison.Ordinal)),
            "TypeScript constructor is indexed as source structure");
        Check(ecmaGraph.Nodes.Any(n => n.Kind == "Method" &&
            n.Name.StartsWith("render(", StringComparison.Ordinal)),
            "TypeScript class method is indexed without resolving calls");
        Check(ecmaGraph.Nodes.Count(n => n.Kind == "Function") == 3,
            "named function plus two arrow functions recorded across TSX and JS");
        Check(!ecmaGraph.Nodes.Any(n =>
            n.Name.Contains("NotReal", StringComparison.Ordinal) ||
            n.Name.Contains("Fabricated", StringComparison.Ordinal) ||
            n.Name.Contains("Phantom", StringComparison.Ordinal)),
            "comments, quoted strings and regexp literals never create fake nodes");
        Check(!ecmaGraph.Edges.Any(e => e.Kind is "Calls" or "Inherits" or
            "Implements" or "ConstructorDependsOn"),
            "ECMAScript declarations never invent static semantic relationships");
        Check(ecmaGraph.Edges.All(e =>
            ecmaGraph.Nodes.Any(n => n.Id == e.SourceId) &&
            ecmaGraph.Nodes.Any(n => n.Id == e.TargetId)),
            "ECMAScript graph has no dangling references");
        var ecmaReordered = CodeAtlasIndexer.Index("ecma-run",
            ecmaFiles.Reverse().ToArray());
        Check(ecmaGraph.SourceRevision == ecmaReordered.SourceRevision &&
            ecmaGraph.Nodes.Select(n => n.Id).SequenceEqual(
                ecmaReordered.Nodes.Select(n => n.Id)),
            "ECMAScript graph identities stable across source order");
        var brokenEcma = CodeAtlasIndexer.Index("ecma-run", new[]
        {
            File("ui/Broken.ts", "export class Broken { doWork() {"),
            File("../escape.ts", "export class Escape {}")
        });
        Check(brokenEcma.Coverage == "PARTIAL_ECMA_STRUCTURE" &&
            brokenEcma.Diagnostics.Any(d =>
                d.StartsWith("ECMA_UNBALANCED_BRACES:", StringComparison.Ordinal)),
            "unterminated JS/TS scopes report incomplete coverage");
        Check(brokenEcma.Diagnostics.Contains("UNSAFE_PATH_EXCLUDED") &&
            !brokenEcma.Nodes.Any(n => n.Name == "Escape"),
            "untrusted JS/TS paths are rejected before parsing");
    }

    [Fact]
    public void M8_4_literal_local_imports_resolve_only_to_indexed_files()
    {
        // M8.4: literal local imports resolve only to indexed files, not runtime calls.
        var moduleSources = new[]
        {
            File("src/main.tsx", """
                import { View } from './components/View';
                import './init';
                export { Helper } from '../shared/Helper';
                import config from './config.json';
                import pkg from 'react';
                import { Maybe } from './ambiguous';
                import { Missing } from './missing';
                import { Escaped } from '../../outside';
                const decoy = "import './spoof'";
                // import './spoof';
                const dynamic = import('./spoof');
                const pattern = /import '.\/spoof'/;
                """),
            File("src/components/View.tsx", "export class View { render() {} }"),
            File("src/init.js", "export function initialize() {}"),
            File("shared/Helper/index.js", "export function Helper() {}"),
            File("src/config.json", "{\"name\":\"fixture\"}"),
            File("src/ambiguous.ts", "export const alpha = 1;"),
            File("src/ambiguous.js", "export const beta = 1;"),
            File("src/spoof.ts", "export function Spoof() {}")
        };
        var moduleGraph = CodeAtlasIndexer.Index("module-run", moduleSources);
        var moduleNodes = moduleGraph.Nodes.Where(n => n.Kind == "File" &&
            n.Path is not null).ToDictionary(n => n.Path!, n => n.Id);
        var imports = moduleGraph.Edges.Where(e => e.Kind == "ModuleImports").ToArray();
        Check(imports.Length == 4 &&
            imports.All(e => e.SourceId == moduleNodes["src/main.tsx"] &&
                e.Resolution == "LiteralLocalModule" &&
                e.EvidencePath == "src/main.tsx" && e.EvidenceLine > 0),
            "only four literal local ESM dependencies become source-backed edges");
        Check(new[] { "src/components/View.tsx", "src/init.js",
            "shared/Helper/index.js", "src/config.json" }.All(path =>
            imports.Any(e => e.TargetId == moduleNodes[path])),
            "relative imports resolve existing files and unambiguous index modules");
        Check(!imports.Any(e => e.TargetId == moduleNodes["src/spoof.ts"] ||
            e.TargetId == moduleNodes["src/ambiguous.ts"] ||
            e.TargetId == moduleNodes["src/ambiguous.js"]),
            "string/comment/regex/dynamic decoys and ambiguous paths invent no links");
        Check(moduleGraph.Diagnostics.Any(d => d.StartsWith(
            "ECMA_LOCAL_IMPORT_UNRESOLVED:", StringComparison.Ordinal)) &&
            moduleGraph.Diagnostics.Any(d => d.StartsWith(
            "ECMA_LOCAL_IMPORT_AMBIGUOUS:", StringComparison.Ordinal)) &&
            moduleGraph.Diagnostics.Any(d => d.StartsWith(
            "ECMA_LOCAL_IMPORT_OUTSIDE_ROOT:", StringComparison.Ordinal)),
            "unresolved, ambiguous and escaping module references are diagnosed");
        var tracedImport = CodeAtlasPathFinder.Trace(moduleGraph,
            moduleNodes["src/main.tsx"], moduleNodes["src/components/View.tsx"]);
        Check(tracedImport.Found && tracedImport.Edges.Count == 1 &&
            tracedImport.Edges[0].Kind == "ModuleImports",
            "bounded read-only path tracing follows an actual local import edge");
        var moduleReordered = CodeAtlasIndexer.Index("module-run",
            moduleSources.Reverse().ToArray());
        Check(moduleGraph.SourceRevision == moduleReordered.SourceRevision &&
            moduleGraph.Edges.Select(e => (e.Kind, e.SourceId, e.TargetId))
                .SequenceEqual(moduleReordered.Edges.Select(e =>
                    (e.Kind, e.SourceId, e.TargetId))),
            "module edges and revisions are stable across source-file order");
    }

    [Fact]
    public void M8_11_named_imports_target_only_explicit_exports()
    {
        // M8.11: local named imports may target only explicitly exported symbols.
        var symbolSources = new[]
        {
            File("ui/entry.tsx", """
                import { Widget, make as renamed, IWidget, arrow } from './lib';
                import type { IWidget as AnInterface } from './lib';
                import { Hidden } from './lib';
                import { Foreign } from 'third-party';
                import { Missing } from './absent';
                import { Widget } from './ambiguous';
                // import { Fake } from './lib';
                const fake = "import { Trap } from './lib'";
                const dynamic = import('./lib');
                export { Widget } from './lib';
                """),
            File("ui/lib.ts", """
                export class Widget { render() {} }
                export interface IWidget { read(): void; }
                export function make(value: number) { return value; }
                export const arrow = (n: number) => n + 1;
                class Hidden {}
                // export class Fake {}
                const fake = "export class Trap {}";
                """),
            File("ui/ambiguous.ts", "export class Widget {}"),
            File("ui/ambiguous.js", "export class Widget {}")
        };
        var symbolGraph = CodeAtlasIndexer.Index("symbol-run", symbolSources);
        var symbolNodes = symbolGraph.Nodes.Where(n => n.Kind == "File" &&
            n.Path is not null).ToDictionary(n => n.Path!, n => n.Id);
        var symbolLinks = symbolGraph.Edges.Where(e =>
            e.Kind == "SymbolImports").ToArray();
        Check(symbolLinks.Length == 4 &&
            symbolLinks.All(e =>
                e.SourceId == symbolNodes["ui/entry.tsx"] &&
                e.Resolution == "ExplicitLocalNamedExport" &&
                e.EvidencePath == "ui/entry.tsx" && e.EvidenceLine > 0),
            "only four explicit, uniquely declared exports produce source-backed links");
        Check(new[] { ("Class", "Widget"), ("Interface", "IWidget"),
            ("Function", "make("), ("Function", "arrow(") }.All(symbol =>
            symbolLinks.Any(edge => symbolGraph.Nodes.Any(n =>
                n.Id == edge.TargetId && n.Kind == symbol.Item1 &&
                n.Path == "ui/lib.ts" &&
                n.Name.StartsWith(symbol.Item2, StringComparison.Ordinal)))),
            "named exports resolve their actual class, interface or function declarations");
        Check(!symbolLinks.Any(edge => symbolGraph.Nodes.Any(n =>
            n.Id == edge.TargetId && (n.Name.Contains("Hidden") ||
                n.Name.Contains("Fake") || n.Name.Contains("Trap") ||
                n.Path == "ui/ambiguous.ts" || n.Path == "ui/ambiguous.js"))),
            "non-exported, comment/string, ambiguous and dynamic imports invent no links");
        Check(!symbolGraph.Edges.Any(e => e.Kind is "Calls" or "Inherits" or
            "Implements" or "ConstructorDependsOn"),
            "named exports are source references, never fabricated call or type semantics");
        var classNode = symbolGraph.Nodes.Single(n => n.Kind == "Class" &&
            n.Path == "ui/lib.ts" && n.Name == "Widget");
        var symbolTrace = CodeAtlasPathFinder.Trace(symbolGraph,
            symbolNodes["ui/entry.tsx"], classNode.Id);
        Check(symbolTrace.Found && symbolTrace.Edges.Count == 1 &&
            symbolTrace.Edges[0].Kind == "SymbolImports",
            "source-level symbol import is navigable through existing path tracing");
        var reorderedSymbols = CodeAtlasIndexer.Index("symbol-run",
            symbolSources.Reverse().ToArray());
        Check(symbolGraph.SourceRevision == reorderedSymbols.SourceRevision &&
            symbolGraph.Edges.Select(e => (e.Kind, e.SourceId, e.TargetId))
                .SequenceEqual(reorderedSymbols.Edges.Select(e =>
                    (e.Kind, e.SourceId, e.TargetId))),
            "symbol-level edges are deterministic across reordered input files");
        var unexported = CodeAtlasIndexer.Index("unexported", new[]
        {
            File("main.js", "import { Secret } from './service';"),
            File("service.js", "class Secret {}")
        });
        Check(!unexported.Edges.Any(e => e.Kind == "SymbolImports"),
            "importing a private declaration does not confer a named export");
        var ambiguousExport = CodeAtlasIndexer.Index("ambiguous-export", new[]
        {
            File("main.ts", "import { duplicate } from './library';"),
            File("library.ts", """
                export function duplicate(n: number) { return n; }
                export function duplicate(value: string) { return value; }
                """)
        });
        Check(ambiguousExport.Diagnostics.Any(d =>
            d.StartsWith("ECMA_EXPORT_AMBIGUOUS:", StringComparison.Ordinal)) &&
            ambiguousExport.Coverage == "PARTIAL_ECMA_STRUCTURE" &&
            !ambiguousExport.Edges.Any(e => e.Kind == "SymbolImports"),
            "ambiguous named exports fail closed with partial-coverage diagnostics");

        var valueOnlyExport = CodeAtlasIndexer.Index("value-export", new[]
        {
            File("source.ts", "import { answer } from './values';"),
            File("values.ts", "export const answer = 42;")
        });
        Check(valueOnlyExport.Coverage == "ECMA_STRUCTURE_ONLY" &&
            !valueOnlyExport.Diagnostics.Any(d =>
                d.StartsWith("ECMA_EXPORT_AMBIGUOUS:", StringComparison.Ordinal)) &&
            !valueOnlyExport.Edges.Any(e => e.Kind == "SymbolImports"),
            "plain exported constants are not misclassified as callable symbols");
        var repeatedExport = CodeAtlasIndexer.Index("repeated-export", new[]
        {
            File("caller.ts", "import { repeat } from './provider';"),
            File("provider.ts", """
                export function repeat(n: number) { return n; }
                export function repeat(n: string) { return n; }
                export function repeat(n: boolean) { return n; }
                """)
        });
        Check(repeatedExport.Coverage == "PARTIAL_ECMA_STRUCTURE" &&
            repeatedExport.Diagnostics.Any(d =>
                d.StartsWith("ECMA_EXPORT_AMBIGUOUS:", StringComparison.Ordinal)) &&
            !repeatedExport.Edges.Any(e => e.Kind == "SymbolImports"),
            "three conflicting exported declarations cannot restore a false symbol link");
    }
}
