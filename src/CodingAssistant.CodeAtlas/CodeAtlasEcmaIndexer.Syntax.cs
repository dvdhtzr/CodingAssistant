using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
namespace CodingAssistant.CodeAtlas;

/// <summary>Part of <see cref="CodeAtlasEcmaIndexer"/>: brackets, signatures, imports and exports.</summary>
public static partial class CodeAtlasEcmaIndexer
{
    internal static int Closing(IReadOnlyList<Token> tokens, int opening,
        string open, string close, int limit)
    {
        if (opening < 0 || opening >= limit ||
            tokens[opening].Text != open)
            return -1;
        var nesting = 0;
        for (var i = opening; i < limit; i++)
        {
            if (tokens[i].Text == open)
                nesting++;
            else if (tokens[i].Text == close && --nesting == 0)
                return i;
        }
        return -1;
    }

    private static int ParametersAt(IReadOnlyList<Token> tokens, int index,
        int end)
    {
        if (index >= end)
            return -1;
        if (tokens[index].Text == "?")
            index++;
        if (index < end && tokens[index].Text == "<")
        {
            var close = Closing(tokens, index, "<", ">", end);
            if (close < 0)
                return -1;
            index = close + 1;
        }
        return index < end && tokens[index].Text == "(" ? index : -1;
    }

    private static string Signature(IReadOnlyList<Token> tokens,
        int open, int close)
    {
        var content = string.Concat(tokens.Skip(open + 1)
            .Take(close - open - 1).Select(t => t.Text));
        // Content is a textual signature only, never resolved type identity.
        return content.Length <= 160 ? content : content[..160] + "…";
    }

    /// <summary>
    /// Recognize only top-level ES import/export-from declarations and
    /// side-effect imports. Dynamic import(), require(), package names,
    /// macros, aliases and type resolution are intentionally not inferred.
    /// </summary>
    private static IReadOnlyList<(string Literal, int Line)> Imports(
        IReadOnlyList<Token> tokens)
    {
        var found = new List<(string Literal, int Line)>();
        for (var i = 0; i + 1 < tokens.Count; i++)
        {
            var marker = tokens[i];
            if (marker.Depth != 0 ||
                marker.Text is not ("import" or "export") ||
                (i > 0 && tokens[i - 1].Text == "."))
                continue;
            var next = tokens[i + 1].Text;
            if (marker.Text == "import" && next == LiteralToken)
            {
                if (tokens[i + 1].Literal is { } sideEffect)
                    found.Add((sideEffect, marker.Line));
                continue;
            }
            if (marker.Text == "import" && next is "(" or ".")
                continue;
            if (marker.Text == "export" && next is not ("{" or "*" or "type"))
                continue;
            for (var j = i + 1; j + 1 < tokens.Count &&
                j < i + 96; j++)
            {
                if (tokens[j].Depth == 0 &&
                    tokens[j].Text is (";" or "import" or "export"))
                    break;
                if (tokens[j].Depth == 0 && tokens[j].Text == "from" &&
                    tokens[j + 1].Text == LiteralToken)
                {
                    if (tokens[j + 1].Literal is { } name)
                        found.Add((name, marker.Line));
                    break;
                }
            }
        }
        return found;
    }

    /// <summary>
    /// Canonicalize relative specifiers lexically, without reading disk.
    /// Neither a path escape nor an ambiguous extension guess may create
    /// a graph link. The only targets are already indexed source files.
    /// </summary>
    private static (string? Target, string? Problem) Resolve(
        string path, string literal,
        IReadOnlyDictionary<string, AtlasNode> indexedFiles)
    {
        if (!(literal.StartsWith("./", StringComparison.Ordinal) ||
              literal.StartsWith("../", StringComparison.Ordinal)) ||
            literal.Length > 200 || literal.Contains('\\') ||
            literal.Any(c => !char.IsAsciiLetterOrDigit(c) &&
                c is not ('/' or '.' or '_' or '-')))
            return (null, null);

        var parts = path.Split('/').SkipLast(1).ToList();
        foreach (var component in literal.Split('/'))
        {
            if (component is "" or ".")
                continue;
            if (component == "..")
            {
                if (parts.Count == 0)
                    return (null, "OUTSIDE_ROOT");
                parts.RemoveAt(parts.Count - 1);
            }
            else
                parts.Add(component);
        }
        if (parts.Count == 0)
            return (null, "UNRESOLVED");
        var target = string.Join("/", parts);
        var options = new List<string> { target };
        if (Path.GetExtension(target).Length == 0)
        {
            options.AddRange(LocalModuleExtensions.Select(ext => target + ext));
            options.AddRange(LocalModuleExtensions.Select(ext =>
                target + "/index" + ext));
        }
        var matched = options.Where(indexedFiles.ContainsKey)
            .Distinct(StringComparer.Ordinal).ToArray();
        return matched.Length switch
        {
            1 => (matched[0], null),
            0 => (null, "UNRESOLVED"),
            _ => (null, "AMBIGUOUS")
        };
    }


    private sealed record NamedImport(string Module, string Name,
        string LocalName, int Line, bool TypeOnly);

    /// <summary>
    /// Only simple, top-level ES named imports with an ordinary literal
    /// relative module. No default, namespace, dynamic, re-export, alias
    /// resolution, type checking, package lookup, or executable JS.
    /// </summary>
    private static IReadOnlyList<NamedImport> NamedImports(
        IReadOnlyList<Token> tokens)
    {
        var found = new List<NamedImport>();
        for (var i = 0; i + 3 < tokens.Count; i++)
        {
            if (tokens[i].Depth != 0 || tokens[i].Text != "import" ||
                (i > 0 && tokens[i - 1].Text == "."))
                continue;
            var start = i + 1;
            var wholeTypeOnly = tokens[start].Text == "type";
            if (wholeTypeOnly)
                start++;
            if (start >= tokens.Count || tokens[start].Text != "{")
                continue;
            var end = Closing(tokens, start, "{", "}", tokens.Count);
            if (end < 0 || end + 2 >= tokens.Count ||
                tokens[end + 1].Text != "from" ||
                tokens[end + 2].Text != LiteralToken ||
                tokens[end + 2].Literal is not { } module)
                continue;
            var names = new List<(string Imported, string Local,
                bool TypeOnly)>();
            var valid = true;
            var j = start + 1;
            while (j < end)
            {
                if (names.Count == 32)
                { valid = false; break; }
                var oneTypeOnly = wholeTypeOnly ||
                    tokens[j].Text == "type";
                if (tokens[j].Text == "type")
                    j++;
                if (j >= end || !Word(tokens[j].Text) ||
                    tokens[j].Text is "as" or "default")
                { valid = false; break; }
                var importedName = tokens[j++].Text;
                var localName = importedName;
                if (j < end && tokens[j].Text == "as")
                {
                    j++;
                    if (j >= end || !Word(tokens[j].Text))
                    { valid = false; break; }
                    localName = tokens[j++].Text;
                }
                names.Add((importedName, localName, oneTypeOnly));
                if (j == end)
                    break;
                if (tokens[j].Text != ",")
                { valid = false; break; }
                j++;
            }
            if (valid)
                found.AddRange(names.Select(name =>
                    new NamedImport(module, name.Imported, name.Local,
                        tokens[i].Line, name.TypeOnly)));
            i = end + 2;
        }
        return found;
    }

    private static IReadOnlyList<(string Name, string Kind)> DirectExports(
        IReadOnlyList<Token> tokens)
    {
        var exports = new List<(string Name, string Kind)>();
        for (var i = 0; i + 2 < tokens.Count; i++)
        {
            if (tokens[i].Depth != 0 || tokens[i].Text != "export")
                continue;
            var j = i + 1;
            if (tokens[j].Text is "declare" or "async")
                j++;
            if (j + 1 >= tokens.Count || !Word(tokens[j + 1].Text))
                continue;
            var kind = tokens[j].Text switch
            {
                "class" => "Class",
                "interface" => "Interface",
                "function" or "const" => "Function",
                _ => ""
            };
            if (kind.Length > 0)
                exports.Add((tokens[j + 1].Text, kind));
        }
        return exports;
    }
}
