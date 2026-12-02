using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using static CodingAssistant.CodeAtlas.Tests.Smoke;

namespace CodingAssistant.CodeAtlas.Tests;

/// <summary>v1 Code Atlas smoke checks, ported section by section unchanged (19 checks).</summary>
public sealed class PythonAtlasTests
{
    [Fact]
    public void M8_6_python_declarations_are_indexed_without_execution()
    {
        // M8.6: read-only Python declaration indexing without Python execution.
        var pythonFiles = new[]
        {
            File("pkg/models.py", """"
                # class Fake: pass
                quoted = "def Phantom(): pass"
                script = """
                class FalsePositive:
                    def never(): pass
                """
                class Worker:
                    def __init__(self, value):
                        self.value = value
                    async def run(self, text):
                        def local():
                            return "class Strange:"
                        return local()
                def package_func(item):
                    return item
                """"),
            File("pkg/more.py", """
                class Worker:
                    def run(self): pass
                """)
        };
        var pythonGraph = CodeAtlasIndexer.Index("python-run", pythonFiles);
        Check(pythonGraph.Coverage == "PYTHON_STRUCTURE_ONLY" &&
            pythonGraph.Diagnostics.Count == 0,
            "valid Python produces explicit source-structure-only coverage");
        Check(pythonGraph.Nodes.Count(n => n.Kind == "Class" &&
            n.Name == "Worker") == 2,
            "same-named Python classes in separate files remain distinct");
        var pythonClass = pythonGraph.Nodes.Single(n =>
            n.Kind == "Class" && n.Name == "Worker" &&
            n.Path == "pkg/models.py");
        Check(pythonClass.Line == 7,
            "Python declaration includes exact persisted source line");
        var pythonConstructor = pythonGraph.Nodes.Single(n =>
            n.Kind == "Constructor" && n.Name == "__init__" &&
            n.Path == "pkg/models.py");
        Check(pythonConstructor.ParentId == pythonClass.Id &&
            pythonConstructor.Line == 8,
            "Python __init__ is a class-owned source constructor");
        var pythonMethod = pythonGraph.Nodes.Single(n =>
            n.Kind == "Method" && n.Name == "run" &&
            n.Path == "pkg/models.py");
        Check(pythonMethod.ParentId == pythonClass.Id &&
            pythonMethod.Line == 10,
            "async Python methods are linked to the containing class");
        var pythonLocal = pythonGraph.Nodes.Single(n =>
            n.Kind == "Function" && n.Name == "local");
        Check(pythonLocal.ParentId == pythonMethod.Id &&
            pythonLocal.Line == 11,
            "nested Python function scope is captured without invented calls");
        Check(pythonGraph.Nodes.Any(n =>
            n.Kind == "Function" && n.Name == "package_func" &&
            n.Path == "pkg/models.py") &&
            !pythonGraph.Nodes.Any(n =>
                n.Name is "Fake" or "Phantom" or "FalsePositive" or
                "never" or "Strange"),
            "Python comment, string and triple-quote decoys never become nodes");
        Check(!pythonGraph.Edges.Any(e => e.Kind is "Calls" or "Inherits" or
            "Implements" or "ConstructorDependsOn"),
            "Python syntax analysis never claims resolved runtime relationships");
        Check(pythonGraph.Edges.All(e =>
            pythonGraph.Nodes.Any(n => n.Id == e.SourceId) &&
            pythonGraph.Nodes.Any(n => n.Id == e.TargetId)),
            "Python structure never creates dangling graph relationships");
        var pythonReordered = CodeAtlasIndexer.Index("python-run",
            pythonFiles.Reverse().ToArray());
        Check(pythonGraph.SourceRevision == pythonReordered.SourceRevision &&
            pythonGraph.Nodes.Select(n => n.Id).SequenceEqual(
                pythonReordered.Nodes.Select(n => n.Id)),
            "Python graph identities are deterministic across input order");
        var mixedPython = CodeAtlasIndexer.Index("mixed-python-run",
            pythonFiles.Append(File("ui/app.ts", "export const app = () => 1;"))
                .ToArray());
        Check(mixedPython.Coverage ==
            "ECMA_STRUCTURE_ONLY+PYTHON_STRUCTURE_ONLY" &&
            mixedPython.Nodes.Any(n => n.Kind == "Function" &&
                n.Path == "ui/app.ts") &&
            mixedPython.Nodes.Any(n => n.Kind == "Class" &&
                n.Path == "pkg/models.py"),
            "mixed JS/TS plus Python retains distinct coverage and both structures");
        var invalidPython = CodeAtlasIndexer.Index("python-run", new[]
        {
            File("pkg/invalid.py", """"
                class Complete:
                    pass
                def unsupported(
                  arg):
                    pass
                message = """
                class Ghost:
                    pass
                """"),
            File("../escape.py", "class Escaped: pass")
        });
        Check(invalidPython.Coverage == "PARTIAL_PYTHON_STRUCTURE" &&
            invalidPython.Diagnostics.Any(d =>
                d.StartsWith("PYTHON_UNSUPPORTED_DEFINITION:",
                    StringComparison.Ordinal)) &&
            invalidPython.Diagnostics.Any(d =>
                d.StartsWith("PYTHON_UNCLOSED_TRIPLE_QUOTE:",
                    StringComparison.Ordinal)),
            "incomplete Python source reports partial coverage, never success");
        Check(invalidPython.Diagnostics.Contains("UNSAFE_PATH_EXCLUDED") &&
            !invalidPython.Nodes.Any(n => n.Name == "Escaped" ||
                n.Name == "Ghost"),
            "Python unsafe paths and unterminated strings create no graph nodes");
    }

    [Fact]
    public void M8_9_python_imports_link_only_to_saved_local_modules()
    {
        // M8.9: explicit Python imports may link ONLY to saved local module files.
        var pythonModuleSources = new[]
        {
            File("src/pkg/api/main.py", """"
                import src.pkg.api.service as service
                from .helpers import assist
                from ..common.formatter import Format
                import json
                from .missing import Missing
                from .....escape import Nope
                from .duplicate import Value
                # from .decoy import Hidden
                literal = "import src.pkg.api.decoy"
                sample = """
                from .decoy import Hidden
                """
                def dynamic():
                    import src.pkg.api.decoy
                """"),
            File("src/pkg/api/service.py", "class Service: pass"),
            File("src/pkg/api/helpers.py", "def assist(): pass"),
            File("src/pkg/common/formatter.py", "class Format: pass"),
            File("src/pkg/api/duplicate.py", "class One: pass"),
            File("src/pkg/api/duplicate/__init__.py", "class Two: pass"),
            File("src/pkg/api/decoy.py", "class Hidden: pass")
        };
        var pythonModules = CodeAtlasIndexer.Index("python-import-run",
            pythonModuleSources);
        var pythonFileIds = pythonModules.Nodes.Where(n => n.Kind == "File" &&
            n.Path is not null).ToDictionary(n => n.Path!, n => n.Id);
        var pythonLinks = pythonModules.Edges.Where(e =>
            e.Kind == "ModuleImports").ToArray();
        Check(pythonLinks.Length == 3 && pythonLinks.All(e =>
            e.SourceId == pythonFileIds["src/pkg/api/main.py"] &&
            e.EvidencePath == "src/pkg/api/main.py" &&
            e.EvidenceLine > 0 &&
            e.Resolution == "ExplicitPythonModuleSource"),
            "Python module links carry actual source path and precise line evidence");
        Check(new[] { "src/pkg/api/service.py", "src/pkg/api/helpers.py",
            "src/pkg/common/formatter.py" }.All(path =>
            pythonLinks.Any(e => e.TargetId == pythonFileIds[path])),
            "absolute and relative Python imports reference exact saved modules");
        Check(!pythonLinks.Any(e =>
            e.TargetId == pythonFileIds["src/pkg/api/decoy.py"] ||
            e.TargetId == pythonFileIds["src/pkg/api/duplicate.py"] ||
            e.TargetId == pythonFileIds["src/pkg/api/duplicate/__init__.py"]),
            "comments, quoted text, nested imports and ambiguous modules make no links");
        Check(pythonModules.Diagnostics.Any(d =>
            d.StartsWith("PYTHON_LOCAL_IMPORT_UNRESOLVED:",
                StringComparison.Ordinal)) &&
            pythonModules.Diagnostics.Any(d =>
            d.StartsWith("PYTHON_LOCAL_IMPORT_OUTSIDE_ROOT:",
                StringComparison.Ordinal)) &&
            pythonModules.Diagnostics.Any(d =>
            d.StartsWith("PYTHON_LOCAL_IMPORT_AMBIGUOUS:",
                StringComparison.Ordinal)) &&
            pythonModules.Coverage == "PARTIAL_PYTHON_STRUCTURE",
            "missing, escaping and ambiguous relative imports are explicitly partial");
        var pythonImportTrace = CodeAtlasPathFinder.Trace(pythonModules,
            pythonFileIds["src/pkg/api/main.py"],
            pythonFileIds["src/pkg/common/formatter.py"]);
        Check(pythonImportTrace.Found &&
            pythonImportTrace.Edges.Count == 1 &&
            pythonImportTrace.Edges[0].Kind == "ModuleImports",
            "Python source module links are navigable in bounded path tracing");
        var pythonSourcesReordered = CodeAtlasIndexer.Index("python-import-run",
            pythonModuleSources.Reverse().ToArray());
        Check(pythonModules.SourceRevision == pythonSourcesReordered.SourceRevision &&
            pythonModules.Edges.Select(e => (e.Kind, e.SourceId, e.TargetId))
                .SequenceEqual(pythonSourcesReordered.Edges.Select(e =>
                (e.Kind, e.SourceId, e.TargetId))),
            "Python module relationships remain deterministic across source order");
    }
}
