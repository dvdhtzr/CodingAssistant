using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using static CodingAssistant.CodeAtlas.Tests.Smoke;

namespace CodingAssistant.CodeAtlas.Tests;

/// <summary>v1 Code Atlas smoke checks, ported section by section unchanged (27 checks).</summary>
public sealed class JavaAtlasTests
{
    [Fact]
    public void M8_7_java_declarations_are_source_evidence()
    {
        // M8.7: Java source declarations are source evidence, not compiled code.
        var javaFiles = new[]
        {
            File("src/demo/Worker.java", """
                package demo.app;
                // class Ghost {}
                public class Worker {
                    private int value;
                    public Worker(int value) { this.value = value; }
                    public void run() {}
                    public String label() { return "class Phantom {}"; }
                    class Inner {
                        void ping() {}
                    }
                }
                interface Service {
                    void save();
                }
                enum Mode {
                    A, B;
                }
                """),
            File("src/demo/Other.java", """
                package demo.app;
                public class Other {}
                """)
        };
        var javaGraph = CodeAtlasIndexer.Index("java-run", javaFiles);
        Check(javaGraph.Coverage == "JAVA_STRUCTURE_ONLY" &&
            javaGraph.Diagnostics.Count == 0,
            "Java-only source is explicitly structural, not executable or semantic");
        Check(javaGraph.Nodes.Count(n => n.Kind == "Namespace" &&
            n.Name == "demo.app") == 1,
            "Java package is a stable, shared source-backed namespace");
        var javaWorker = javaGraph.Nodes.Single(n =>
            n.Kind == "Class" && n.Name == "Worker");
        Check(javaWorker.Line == 3 &&
            javaWorker.Path == "src/demo/Worker.java",
            "Java class is bound to exact source file and line");
        var javaCtor = javaGraph.Nodes.Single(n =>
            n.Kind == "Constructor" &&
            n.Name.StartsWith("Worker(", StringComparison.Ordinal));
        Check(javaCtor.ParentId == javaWorker.Id && javaCtor.Line == 5,
            "Java constructor is attached to its declaring class");
        Check(javaGraph.Nodes.Any(n => n.Kind == "Method" &&
            n.Name.StartsWith("run(", StringComparison.Ordinal) &&
            n.ParentId == javaWorker.Id && n.Line == 6),
            "Java method is declared with source line and owning class");
        var javaInner = javaGraph.Nodes.Single(n =>
            n.Kind == "Class" && n.Name == "Inner");
        Check(javaInner.ParentId == javaWorker.Id &&
            javaGraph.Nodes.Any(n =>
                n.Kind == "Method" &&
                n.Name.StartsWith("ping(", StringComparison.Ordinal) &&
                n.ParentId == javaInner.Id),
            "nested Java class and its method retain source containment");
        Check(javaGraph.Nodes.Any(n => n.Kind == "Interface" &&
            n.Name == "Service") &&
            javaGraph.Nodes.Any(n => n.Kind == "Enum" && n.Name == "Mode") &&
            javaGraph.Nodes.Any(n => n.Kind == "Method" &&
                n.Name.StartsWith("save(", StringComparison.Ordinal)),
            "Java interfaces, enums, and interface member declarations are indexed");
        Check(!javaGraph.Nodes.Any(n =>
            n.Name is "Ghost" or "Phantom") &&
            !javaGraph.Edges.Any(e =>
                e.Kind is "Calls" or "Inherits" or "Implements" or
                "ConstructorDependsOn"),
            "Java comment/string decoys and unresolved relationships stay absent");
        Check(javaGraph.Edges.All(e =>
            javaGraph.Nodes.Any(n => n.Id == e.SourceId) &&
            javaGraph.Nodes.Any(n => n.Id == e.TargetId)),
            "Java graph contains no dangling source edges");
        var javaReordered = CodeAtlasIndexer.Index("java-run",
            javaFiles.Reverse().ToArray());
        Check(javaReordered.SourceRevision == javaGraph.SourceRevision &&
            javaReordered.Nodes.Select(n => n.Id).SequenceEqual(
                javaGraph.Nodes.Select(n => n.Id)),
            "Java nodes and revisions are deterministic across source order");
        var pyJava = CodeAtlasIndexer.Index("mixed-py-java", new[]
        {
            File("pkg/helper.py", "def helper(): pass"),
            File("pkg/Worker.java", "class Worker {}")
        });
        Check(pyJava.Coverage ==
            "PYTHON_STRUCTURE_ONLY+JAVA_STRUCTURE_ONLY" &&
            pyJava.Nodes.Any(n => n.Kind == "Function" && n.Name == "helper") &&
            pyJava.Nodes.Any(n => n.Kind == "Class" && n.Name == "Worker"),
            "Python and Java language coverage compose without invented linking");
        var brokenJava = CodeAtlasIndexer.Index("broken-java", new[]
        {
            File("app/Broken.java", """"
                public class Broken {
                  String description = """
                  class Fake {}
                """"),
            File("../escape.java", "public class Escaped {}")
        });
        Check(brokenJava.Coverage == "PARTIAL_JAVA_STRUCTURE" &&
            brokenJava.Diagnostics.Any(d =>
                d.StartsWith("JAVA_UNBALANCED_BRACES:", StringComparison.Ordinal)) &&
            brokenJava.Diagnostics.Any(d =>
                d.StartsWith("JAVA_UNCLOSED_TEXT_BLOCK:", StringComparison.Ordinal)),
            "unbalanced Java scopes and text blocks report partial coverage");
        Check(brokenJava.Diagnostics.Contains("UNSAFE_PATH_EXCLUDED") &&
            !brokenJava.Nodes.Any(n => n.Name is "Fake" or "Escaped"),
            "untrusted Java paths and text-block decoys cannot enter the graph");
    }

    [Fact]
    public void M8_15_java_class_and_interface_clauses_without_classpath()
    {
        // M8.15: explicit Java class/interface clauses, never classpath inference.
        var javaTypeRelationSources = new[]
        {
            File("app/Consumer.java", """
                package app;
                import contracts.Ready;
                import contracts.Base;
                import contracts.Traceable;
                // class Fake extends Base {}
                public class Consumer extends Base implements Ready, Traceable {
                    public void run() {}
                }
                class LocalBase {}
                class LocalChild extends LocalBase {}
                interface LocalContract {}
                interface LocalExtended extends LocalContract {}
                class Missing extends External {}
                """),
            File("contracts/Base.java", """
                package contracts;
                public class Base {}
                """),
            File("contracts/Ready.java", """
                package contracts;
                public interface Ready {}
                """),
            File("contracts/Traceable.java", """
                package contracts;
                public interface Traceable {}
                """)
        };
        var javaTypeRelations = CodeAtlasIndexer.Index("java-type-run",
            javaTypeRelationSources);
        var javaTypeEdges = javaTypeRelations.Edges.Where(e =>
            e.Kind is "Inherits" or "Implements").ToArray();
        Check(javaTypeRelations.Coverage == "JAVA_STRUCTURE_ONLY" &&
            javaTypeEdges.Length == 5 &&
            javaTypeEdges.Count(e => e.Kind == "Inherits") == 3 &&
            javaTypeEdges.Count(e => e.Kind == "Implements") == 2,
            "five explicit Java class/interface relationships resolve locally");
        AtlasNode JavaType(string path, string name, string kind) =>
            javaTypeRelations.Nodes.Single(n => n.Path == path &&
                n.Name == name && n.Kind == kind);
        var consumerJava = JavaType("app/Consumer.java", "Consumer", "Class");
        var importedBase = JavaType("contracts/Base.java", "Base", "Class");
        var importedReady = JavaType("contracts/Ready.java", "Ready", "Interface");
        Check(javaTypeEdges.Any(e => e.SourceId == consumerJava.Id &&
            e.TargetId == importedBase.Id && e.Kind == "Inherits") &&
            javaTypeEdges.Any(e => e.SourceId == consumerJava.Id &&
            e.TargetId == importedReady.Id && e.Kind == "Implements"),
            "explicit Java type imports connect to actual qualified saved symbols");
        Check(javaTypeEdges.All(e => e.Resolution == "ExplicitJavaTypeClause" &&
            e.EvidencePath == "app/Consumer.java" && e.EvidenceLine > 0),
            "Java type relationships carry exact source-line provenance");
        var javaTypeTrace = CodeAtlasPathFinder.Trace(javaTypeRelations,
            consumerJava.Id, importedBase.Id);
        Check(javaTypeTrace.Found && javaTypeTrace.Edges.Count == 1 &&
            javaTypeTrace.Edges[0].Kind == "Inherits",
            "bounded path tracing follows resolved Java inheritance");
        Check(!javaTypeRelations.Nodes.Any(n => n.Name == "Fake") &&
            !javaTypeEdges.Any(e => javaTypeRelations.Nodes.Any(n =>
                n.Id == e.SourceId && n.Name == "Missing")),
            "comment decoys and missing external Java types remain unlinked");
        var reversedJavaTypes = CodeAtlasIndexer.Index("java-type-run",
            javaTypeRelationSources.Reverse().ToArray());
        Check(javaTypeRelations.SourceRevision == reversedJavaTypes.SourceRevision &&
            javaTypeRelations.Edges.Select(e => (e.Kind, e.SourceId, e.TargetId))
                .SequenceEqual(reversedJavaTypes.Edges.Select(e =>
                    (e.Kind, e.SourceId, e.TargetId))),
            "Java relationship identities remain stable across source order");
        var javaTypeUnsafe = CodeAtlasIndexer.Index("java-type-unsafe", new[]
        {
            File("site/Main.java", """
                package site;
                import other.Duplicate;
                import other.Ambiguous;
                import other.*;
                class Duplicate {}
                class Ambiguous {}
                class Conflict extends Duplicate {}
                class Wrong implements Duplicate {}
                class Generic extends Parent<String> {}
                class Unsupported extends Builder.factory() {}
                class ExternalOnly extends ThirdParty {}
                """),
            File("site/Repeated.java", """
                package site;
                class Conflicted {}
                class Conflicted {}
                class Unresolved extends Conflicted {}
                """),
            File("other/Duplicate.java", """
                package other;
                class Duplicate {}
                """),
            File("other/Ambiguous.java", """
                package other;
                interface Ambiguous {}
                """)
        });
        Check(!javaTypeUnsafe.Edges.Any(e =>
            e.Kind is "Inherits" or "Implements") &&
            javaTypeUnsafe.Diagnostics.Any(d => d.StartsWith(
                "JAVA_TYPE_CLAUSE_UNSUPPORTED:", StringComparison.Ordinal)) &&
            javaTypeUnsafe.Diagnostics.Any(d => d.StartsWith(
                "JAVA_TYPE_CLAUSE_AMBIGUOUS:", StringComparison.Ordinal)),
            "generic, computed, conflicting and duplicate Java clauses fail closed");
    }

    [Fact]
    public void M8_10_java_imports_point_only_to_unique_local_types()
    {
        // M8.10: Java imports can point only to uniquely declared local types.
        var javaImportSources = new[]
        {
            File("project/application/Main.java", """
                package application;
                import vendor.Widget;
                import vendor.Contract;
                import vendor.Ambiguous;
                import java.util.ArrayList;
                import vendor.*;
                import static vendor.Widget.run;
                // import vendor.Decoy;
                public class Main {
                    public void start() {}
                }
                """),
            File("project/library/Widget.java", """
                package vendor;
                public class Widget {
                    public void run() {}
                }
                """),
            File("project/library/Contract.java", """
                package vendor;
                public interface Contract {
                    void work();
                }
                """),
            File("project/one/Alternative.java", """
                package vendor;
                class Ambiguous {
                }
                """),
            File("project/two/Alternative.java", """
                package vendor;
                class Ambiguous {
                }
                """),
            File("project/library/Decoy.java", """
                package vendor;
                public class Decoy {
                }
                """)
        };
        var javaImports = CodeAtlasIndexer.Index("java-import-run",
            javaImportSources);
        var javaImportFiles = javaImports.Nodes.Where(n => n.Kind == "File" &&
            n.Path is not null).ToDictionary(n => n.Path!, n => n.Id);
        var javaLinks = javaImports.Edges.Where(e =>
            e.Kind == "ModuleImports").ToArray();
        Check(javaLinks.Length == 2 &&
            javaLinks.All(e => e.SourceId == javaImportFiles[
                "project/application/Main.java"] &&
                e.EvidencePath == "project/application/Main.java" &&
                e.EvidenceLine is 2 or 3 &&
                e.Resolution == "ExplicitJavaTypeSource"),
            "Java import edges have exact source line and explicit type provenance");
        Check(new[] { "project/library/Widget.java",
            "project/library/Contract.java" }.All(path =>
            javaLinks.Any(e => e.TargetId == javaImportFiles[path])),
            "Java imported type names match declared packages across folder layouts");
        Check(!javaLinks.Any(e =>
            e.TargetId == javaImportFiles["project/library/Decoy.java"] ||
            e.TargetId == javaImportFiles["project/one/Alternative.java"] ||
            e.TargetId == javaImportFiles["project/two/Alternative.java"]),
            "wildcard, static, comment decoy and ambiguous Java imports stay unlinked");
        Check(javaImports.Coverage == "PARTIAL_JAVA_STRUCTURE" &&
            javaImports.Diagnostics.Any(d => d.StartsWith(
                "JAVA_IMPORT_AMBIGUOUS:", StringComparison.Ordinal)),
            "duplicate package/type declarations report partial Java import coverage");
        var javaTrace = CodeAtlasPathFinder.Trace(javaImports,
            javaImportFiles["project/application/Main.java"],
            javaImportFiles["project/library/Widget.java"]);
        Check(javaTrace.Found && javaTrace.Edges.Count == 1 &&
            javaTrace.Edges[0].Kind == "ModuleImports",
            "read-only dependency traversal follows exact Java type imports");
        var javaImportsReordered = CodeAtlasIndexer.Index("java-import-run",
            javaImportSources.Reverse().ToArray());
        Check(javaImports.SourceRevision == javaImportsReordered.SourceRevision &&
            javaImports.Edges.Select(e => (e.Kind, e.SourceId, e.TargetId))
                .SequenceEqual(javaImportsReordered.Edges.Select(e =>
                    (e.Kind, e.SourceId, e.TargetId))),
            "Java import relationships and identity are deterministic across source order");
        var javaExternalOnly = CodeAtlasIndexer.Index("java-external", new[]
        {
            File("pkg/Main.java", """
                package pkg;
                import java.util.Map;
                import third.party.Adapter;
                import static java.lang.System.out;
                public class Main {
                }
                """)
        });
        Check(javaExternalOnly.Coverage == "JAVA_STRUCTURE_ONLY" &&
            !javaExternalOnly.Edges.Any(e => e.Kind == "ModuleImports"),
            "standard-library and external Java imports are not guessed or marked verified");
    }
}
