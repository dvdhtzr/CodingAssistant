using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace CodingAssistant.Architecture.Tests;

/// <summary>Keeps methods short enough to review (ADR V2-001 §7). The listed ceilings may only go down.</summary>
public sealed class MethodLengthTests
{
    private const int MaxLines = 150;

    // Longer methods that are left as they are, each at its exact length. Shorten the method and lower its ceiling, or
    // remove the entry once the method fits. Never raise a ceiling or add an entry for new code.
    private static readonly Dictionary<string, int> Ceilings = new(StringComparer.Ordinal)
    {
        // Language analysers ported line by line from v1. Their closures share one graph.
        ["CodeAtlasEcmaIndexer.Enrich"] = 528,
        ["CodeAtlasEcmaIndexer.Lex"] = 151,
        ["CodeAtlasJavaIndexer.Enrich"] = 374,
        ["CodeAtlasSemanticIndexer.Enrich"] = 234,
        ["CodeAtlasMarkupIndexer.Enrich"] = 207,
        ["CodeAtlasPythonIndexer.Enrich"] = 187,
        // Causal investigation research code. The application does not use it.
        ["CausalFactCollector.Collect"] = 234,
        ["CausalInvestigationProjection.Project"] = 220,
    };

    [Fact]
    public void Methods_stay_within_the_line_budget_and_ceilings_only_go_down()
    {
        var root = Path.Combine(Repository.Root, "src");
        var separator = Path.DirectorySeparatorChar;
        var tooLong = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{separator}obj{separator}") && !file.Contains($"{separator}Migrations{separator}"))
            .SelectMany(file => Methods(File.ReadAllText(file)))
            .Where(method => method.Lines > MaxLines)
            .Select(method => $"{method.Name}: {method.Lines}")
            .Order(StringComparer.Ordinal);

        Assert.Equal(Ceilings.Select(entry => $"{entry.Key}: {entry.Value}").Order(StringComparer.Ordinal), tooLong);
    }

    [Fact]
    public void Length_counts_from_the_first_line_of_the_method_to_its_last()
    {
        var methods = Methods("""
            class Sample
            {
                void Short() { }

                [Obsolete]
                int Long()
                {
                    int Local()
                    {
                        return 1;
                    }

                    return Local();
                }
            }
            """);

        Assert.Equal([("Sample.Short", 1), ("Sample.Long", 10), ("Sample.Local", 4)], methods);
    }

    private static IEnumerable<(string Name, int Lines)> Methods(string source) =>
        CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes()
            .Where(node => node is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax)
            .Select(node =>
            {
                var span = node.GetLocation().GetLineSpan();
                var type = node.Ancestors().OfType<BaseTypeDeclarationSyntax>().First().Identifier.ValueText;
                return ($"{type}.{NameOf(node)}", span.EndLinePosition.Line - span.StartLinePosition.Line + 1);
            });

    private static string NameOf(SyntaxNode node) => node switch
    {
        MethodDeclarationSyntax method => method.Identifier.ValueText,
        LocalFunctionStatementSyntax local => local.Identifier.ValueText,
        ConstructorDeclarationSyntax => ".ctor",
        AccessorDeclarationSyntax { Parent.Parent: PropertyDeclarationSyntax property } => property.Identifier.ValueText,
        _ => node.Kind().ToString(),
    };
}
