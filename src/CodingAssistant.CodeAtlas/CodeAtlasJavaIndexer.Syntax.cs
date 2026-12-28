using System.Text.RegularExpressions;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;

namespace CodingAssistant.CodeAtlas;

/// <summary>Part of <see cref="CodeAtlasJavaIndexer"/>: patterns, relations and comment/string masking.</summary>
public static partial class CodeAtlasJavaIndexer
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private static readonly Regex Package = new(
        @"^package\s+([A-Za-z_$][A-Za-z_$0-9]*(?:\.[A-Za-z_$][A-Za-z_$0-9]*)*)\s*;",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex TypeDeclaration = new(
        @"^(?:(?:public|protected|private|abstract|static|final|sealed|non-sealed|strictfp)\s+)*(class|interface|enum|record)\s+([A-Za-z_$][A-Za-z_$0-9]*)\b",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, RegexTimeout);
    private static readonly Regex NameBeforeParen = new(
        @"([A-Za-z_$][A-Za-z_$0-9]*)$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, RegexTimeout);
    private sealed record TypeScope(string Name, string Qualified,
        string Id, int Depth);
    // Explicit non-static, non-wildcard imports only. The name is matched
    // against packages/types actually declared in accepted Java files.
    private static readonly Regex TypeImport = new(
        @"^import\s+(?<type>[A-Za-z_$][A-Za-z_$0-9]*(?:\.[A-Za-z_$][A-Za-z_$0-9]*)+)\s*;\s*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled, RegexTimeout);


    // M8.15: only bare Java type names in a single-line class/interface
    // header. Parameterized, qualified, annotated and expression-based
    // clauses are deliberately not recognized as semantic relationships.
    private const string SimpleName = @"[A-Za-z_$][A-Za-z_$0-9]*";
    private static readonly Regex ClassRelations = new(
        @"^(?:extends\s+(?<base>" + SimpleName +
        @")\s*)?(?:implements\s+(?<interfaces>" + SimpleName +
        @"(?:\s*,\s*" + SimpleName + @")*))?\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);
    private static readonly Regex InterfaceRelations = new(
        @"^extends\s+(?<interfaces>" + SimpleName +
        @"(?:\s*,\s*" + SimpleName + @")*)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, RegexTimeout);

    private sealed record TypeHead(string Path, string Package,
        string Name, string Kind, string Id, string Tail, int Line);
    private sealed record TypeRelation(TypeHead Owner, string Name,
        string ExpectedKind, string Kind);

    private static IReadOnlyList<TypeRelation>? Relations(TypeHead head)
    {
        if (head.Tail.Length == 0)
            return [];
        if (head.Kind == "Class")
        {
            var match = ClassRelations.Match(head.Tail);
            if (!match.Success)
                return null;
            var result = new List<TypeRelation>();
            if (match.Groups["base"].Success)
                result.Add(new(head, match.Groups["base"].Value,
                    "Class", "Inherits"));
            if (match.Groups["interfaces"].Success)
                result.AddRange(match.Groups["interfaces"].Value
                    .Split(',').Select(name => new TypeRelation(head,
                        name.Trim(), "Interface", "Implements")));
            return result;
        }
        if (head.Kind == "Interface")
        {
            var match = InterfaceRelations.Match(head.Tail);
            if (!match.Success)
                return null;
            return match.Groups["interfaces"].Value.Split(',')
                .Select(name => new TypeRelation(head, name.Trim(),
                    "Interface", "Inherits")).ToArray();
        }
        return [];
    }
    private static int Closing(string line, int start)
    {
        var depth = 0;
        for (var i = start; i < line.Length; i++)
        {
            if (line[i] == '(')
                depth++;
            else if (line[i] == ')' && --depth == 0)
                return i;
        }
        return -1;
    }

    // Mask Java comments, character/string literals and text blocks; keep
    // structural punctuation and source-line positions intact.
    private static string Mask(string line, ref bool blockComment,
        ref bool textBlock, ref bool incomplete)
    {
        var chars = line.ToCharArray();
        void Blank(int from, int to)
        {
            for (var j = from; j < to; j++)
                chars[j] = ' ';
        }
        var i = 0;
        while (i < line.Length)
        {
            if (blockComment)
            {
                var from = i;
                var end = line.IndexOf("*/", i, StringComparison.Ordinal);
                i = end < 0 ? line.Length : end + 2;
                Blank(from, i);
                if (end >= 0)
                    blockComment = false;
                continue;
            }
            if (textBlock)
            {
                var from = i;
                var end = line.IndexOf("\"\"\"", i, StringComparison.Ordinal);
                i = end < 0 ? line.Length : end + 3;
                Blank(from, i);
                if (end >= 0)
                    textBlock = false;
                continue;
            }
            if (line[i] == '/' && i + 1 < line.Length &&
                line[i + 1] == '/')
            {
                Blank(i, line.Length);
                break;
            }
            if (line[i] == '/' && i + 1 < line.Length &&
                line[i + 1] == '*')
            {
                blockComment = true;
                var from = i;
                i += 2;
                Blank(from, i);
                continue;
            }
            if (line[i] is not ('"' or '\''))
            {
                i++;
                continue;
            }
            var quote = line[i];
            var fromQuote = i;
            if (quote == '"' && i + 2 < line.Length &&
                line[i + 1] == '"' && line[i + 2] == '"')
            {
                textBlock = true;
                i += 3;
                Blank(fromQuote, i);
                continue;
            }
            i++;
            var closed = false;
            while (i < line.Length)
            {
                if (line[i] == '\\')
                {
                    i = Math.Min(i + 2, line.Length);
                    continue;
                }
                if (line[i] == quote)
                {
                    i++;
                    closed = true;
                    break;
                }
                i++;
            }
            if (!closed)
                incomplete = true;
            Blank(fromQuote, i);
        }
        return new string(chars);
    }
}
