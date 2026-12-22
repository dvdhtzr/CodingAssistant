using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
namespace CodingAssistant.CodeAtlas;

/// <summary>Part of <see cref="CodeAtlasEcmaIndexer"/>: the bounded lexer.</summary>
public static partial class CodeAtlasEcmaIndexer
{
    internal sealed record Token(string Text, int Line, int Depth,
        string? Literal = null, string? Spelling = null);
    private const string LiteralToken = "#literal";
    private static readonly string[] LocalModuleExtensions =
        [".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs"];
    private const int MaximumTokensPerFile = 20000;
    internal static readonly HashSet<string> Extensions = new(
        [".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs"],
        StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> RegexPrefixes = new(
        ["=", "(", "[", "{", ":", ",", "return", "=>", "!", "?", ";"],
        StringComparer.Ordinal);
    private static bool WordStart(char c) => char.IsLetter(c) ||
        c is '_' or '$';
    private static bool WordPart(char c) => WordStart(c) || char.IsDigit(c);
    internal static bool Word(string name) => name.Length > 0 &&
        WordStart(name[0]) && name.Skip(1).All(WordPart);

    // Source is input DATA. Comments, quoted text, templates and regexp
    // literals never become declarations, even if they contain keywords.
    internal static List<Token> Lex(string source, string path,
        List<string> diagnostics, out bool incomplete)
    {
        var tokens = new List<Token>();
        var partial = false;
        var line = 1;
        var depth = 0;
        var i = 0;
        void Partial(string reason)
        {
            partial = true;
            var code = "ECMA_" + reason + ":" + path;
            if (!diagnostics.Contains(code))
                diagnostics.Add(code);
        }
        while (i < source.Length)
        {
            var ch = source[i];
            if (ch == '\n')
            { line++; i++; continue; }
            if (char.IsWhiteSpace(ch))
            { i++; continue; }
            if (ch == '/' && i + 1 < source.Length &&
                source[i + 1] == '/')
            {
                i += 2;
                while (i < source.Length && source[i] != '\n')
                    i++;
                continue;
            }
            if (ch == '/' && i + 1 < source.Length &&
                source[i + 1] == '*')
            {
                i += 2;
                var closed = false;
                while (i < source.Length)
                {
                    if (source[i] == '\n')
                        line++;
                    if (source[i] == '*' && i + 1 < source.Length &&
                        source[i + 1] == '/')
                    { i += 2; closed = true; break; }
                    i++;
                }
                if (!closed)
                    Partial("UNCLOSED_COMMENT");
                continue;
            }
            if (ch is '"' or '\'' || ch == (char)96)
            {
                var quote = ch;
                var literalLine = line;
                var begin = ++i;
                var closed = false;
                var escaped = false;
                var interpolation = false;
                while (i < source.Length)
                {
                    if (source[i] == '\\')
                    {
                        escaped = true;
                        i = Math.Min(source.Length, i + 2);
                        continue;
                    }
                    if (source[i] == '\n')
                        line++;
                    if (quote == (char)96 && source[i] == '$' &&
                        i + 1 < source.Length && source[i + 1] == '{')
                        interpolation = true;
                    if (source[i] == quote)
                    { i++; closed = true; break; }
                    i++;
                }
                if (!closed)
                    Partial("UNCLOSED_LITERAL");
                if (interpolation)
                    Partial("TEMPLATE_EXPRESSIONS_NOT_INDEXED");
                // Retain only small, unescaped ordinary strings as inert
                // tokens. A template/escape must never be resolved as a path.
                var length = closed ? i - begin - 1 : 0;
                var literal = closed && !escaped && quote != (char)96 &&
                    length is > 0 and <= 240
                    ? source.Substring(begin, length) : null;
                tokens.Add(new(LiteralToken, literalLine, depth, literal,
                    closed ? source[(begin - 1)..i] : null));
                if (tokens.Count >= MaximumTokensPerFile)
                {
                    Partial("TOKEN_LIMIT");
                    break;
                }
                continue;
            }
            if (ch == '/' && (tokens.Count == 0 ||
                RegexPrefixes.Contains(tokens[^1].Text)))
            {
                var at = i + 1;
                var inClass = false;
                var closed = false;
                while (at < source.Length && source[at] != '\n')
                {
                    if (source[at] == '\\')
                    { at = Math.Min(source.Length, at + 2); continue; }
                    if (source[at] == '[')
                        inClass = true;
                    else if (source[at] == ']')
                        inClass = false;
                    else if (source[at] == '/' && !inClass)
                    { closed = true; break; }
                    at++;
                }
                if (closed)
                {
                    i = at + 1;
                    while (i < source.Length && char.IsLetter(source[i]))
                        i++;
                    continue;
                }
            }
            var start = i;
            if (WordStart(ch))
            {
                i++;
                while (i < source.Length && WordPart(source[i]))
                    i++;
            }
            else if (ch == '=' && i + 1 < source.Length &&
                source[i + 1] == '>')
                i += 2;
            else
                i++;
            var text = source[start..i];
            tokens.Add(new(text, line, depth));
            if (text == "{")
                depth++;
            else if (text == "}")
            {
                depth--;
                if (depth < 0)
                { Partial("UNBALANCED_BRACES"); depth = 0; }
            }
            if (tokens.Count >= MaximumTokensPerFile)
            {
                Partial("TOKEN_LIMIT");
                break;
            }
        }
        if (depth != 0)
            Partial("UNBALANCED_BRACES");
        incomplete = partial;
        return tokens;
    }
}
