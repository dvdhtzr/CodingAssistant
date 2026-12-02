using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
namespace CodingAssistant.CodeAtlas;

/// <summary>Part of <see cref="CodeAtlasEcmaIndexer"/>: type clauses, direct functions and call shadows.</summary>
public static partial class CodeAtlasEcmaIndexer
{
    private sealed record TypeClause(string Owner, string OwnerKind,
        string Target, string Relation, int Line);

    // Only declarations at file scope. A class expression assigned to
    // a const must not be treated as a declaration for type binding.
    private static bool TypeDeclarationAt(IReadOnlyList<Token> t, int i)
    {
        if (i + 1 >= t.Count || t[i].Depth != 0 ||
            t[i].Text is not ("class" or "interface") ||
            !Word(t[i + 1].Text))
            return false;
        if (i == 0)
            return true;
        return t[i - 1].Text is ";" or "}" or "export" or
            "default" or "declare" or "abstract";
    }

    // Parse a narrow type grammar: an unqualified name in an extends or
    // implements clause, optional comma-separated interfaces. Reject all
    // generic, computed, qualified, mixed-in and unrecognized syntax.
    private static IReadOnlyList<TypeClause> TypeClauses(
        IReadOnlyList<Token> t)
    {
        var found = new List<TypeClause>();
        for (var i = 0; i + 2 < t.Count; i++)
        {
            if (!TypeDeclarationAt(t, i))
                continue;
            var end = -1;
            for (var j = i + 2; j < t.Count && j < i + 120; j++)
            {
                if (t[j].Depth != 0 || t[j].Text is ";" or "=")
                    break;
                if (t[j].Text == "{")
                { end = j; break; }
            }
            if (end < 0)
                continue;
            var kind = t[i].Text;
            var name = t[i + 1].Text;
            var cursor = i + 2;
            var pending = new List<TypeClause>();
            var valid = true;

            bool One(string relationship)
            {
                if (cursor >= end || !Word(t[cursor].Text) ||
                    t[cursor].Text is "new" or "this" or "super")
                    return false;
                pending.Add(new TypeClause(name, kind, t[cursor++].Text,
                    relationship, t[i].Line));
                return true;
            }

            if (cursor < end && t[cursor].Text == "extends")
            {
                cursor++;
                if (kind == "class")
                    valid = One("Inherits");
                else
                {
                    valid = One("Inherits");
                    while (valid && cursor < end && t[cursor].Text == ",")
                    {
                        cursor++;
                        valid = One("Inherits");
                    }
                }
            }
            if (valid && kind == "class" && cursor < end &&
                t[cursor].Text == "implements")
            {
                cursor++;
                valid = One("Implements");
                while (valid && cursor < end && t[cursor].Text == ",")
                {
                    cursor++;
                    valid = One("Implements");
                }
            }
            if (valid && cursor == end)
                found.AddRange(pending);
        }
        return found;
    }


    private sealed record DirectFunction(string Name, int BodyOpen,
        int BodyClose, int ParametersOpen, int ParametersClose);

    // M8.13: Only named file-scoped declarations with ordinary brace bodies.
    // No arrow/callback, function expression, overload or inferred scope.
    private static IReadOnlyList<DirectFunction> DirectFunctions(
        IReadOnlyList<Token> t)
    {
        var found = new List<DirectFunction>();
        for (var i = 0; i + 3 < t.Count; i++)
        {
            if (t[i].Depth != 0 || t[i].Text != "function" ||
                !Word(t[i + 1].Text))
                continue;
            if (i > 0 && t[i - 1].Text is not
                (";" or "}" or "export" or "default" or "async"))
                continue;
            if (i >= 2 && t[i - 1].Text == "async" &&
                t[i - 2].Text is not
                    (";" or "}" or "export" or "default"))
                continue;
            var open = ParametersAt(t, i + 2, t.Count);
            if (open < 0)
                continue;
            var close = Closing(t, open, "(", ")", t.Count);
            if (close < 0 || close + 1 >= t.Count)
                continue;
            var bodyOpen = close + 1;
            // Only a simple TS return type is supported.
            if (bodyOpen + 2 < t.Count && t[bodyOpen].Text == ":" &&
                Word(t[bodyOpen + 1].Text) &&
                t[bodyOpen + 2].Text == "{")
                bodyOpen += 2;
            if (t[bodyOpen].Text != "{")
                continue;
            var end = Closing(t, bodyOpen, "{", "}", t.Count);
            if (end < 0)
                continue;
            found.Add(new DirectFunction(t[i + 1].Text, bodyOpen,
                end, open, close));
        }
        return found;
    }


    // Restrict supported parameters to names, optional markers and simple
    // one-token type annotations. Defaults, generic/qualified types and
    // destructuring fail closed to avoid missing shadowing bindings.
    private static HashSet<string>? SimpleParameters(
        IReadOnlyList<Token> t, DirectFunction caller)
    {
        var parameters = new HashSet<string>(StringComparer.Ordinal);
        var i = caller.ParametersOpen + 1;
        while (i < caller.ParametersClose)
        {
            if (!Word(t[i].Text) ||
                t[i].Text is "this" or "new" or "return" or
                    "const" or "let" or "var")
                return null;
            var name = t[i++].Text;
            if (!parameters.Add(name))
                return null;
            if (i < caller.ParametersClose && t[i].Text == "?")
                i++;
            if (i < caller.ParametersClose && t[i].Text == ":")
            {
                i++;
                if (i >= caller.ParametersClose || !Word(t[i].Text))
                    return null;
                i++;
            }
            if (i == caller.ParametersClose)
                break;
            if (t[i].Text != ",")
                return null;
            i++;
        }
        return parameters;
    }

    // Top-level const arrow declarations are callee candidates, but not
    // parsed arrow caller bodies. Require an immediate arrow token.
    private static IReadOnlyList<string> ConstantArrows(
        IReadOnlyList<Token> t)
    {
        var names = new List<string>();
        for (var i = 0; i + 4 < t.Count; i++)
        {
            if (t[i].Depth != 0 || t[i].Text != "const" ||
                !Word(t[i + 1].Text) || t[i + 2].Text != "=" ||
                (i > 0 && t[i - 1].Text is not
                    (";" or "}" or "export")))
                continue;
            var at = i + 3;
            if (t[at].Text == "(")
            {
                var close = Closing(t, at, "(", ")",
                    Math.Min(t.Count, i + 80));
                if (close < 0 || close + 1 >= t.Count ||
                    t[close + 1].Text != "=>")
                    continue;
            }
            else if (!Word(t[at].Text) || at + 1 >= t.Count ||
                t[at + 1].Text != "=>")
                continue;
            names.Add(t[i + 1].Text);
        }
        return names;
    }

    // The caller's lexical region may shadow or rebind any callee. Reject
    // those names for the whole caller, irrespective of declaration order.
    // Unresolved destructuring, eval, or with rejects the whole caller.
    private static (bool Unsafe, HashSet<string> Blocked) CallShadows(
        IReadOnlyList<Token> t, DirectFunction caller)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var unsafeScope = false;
        for (var i = caller.BodyOpen + 1; i < caller.BodyClose; i++)
        {
            var word = t[i].Text;
            var next = i + 1 < caller.BodyClose ? t[i + 1].Text : "";
            if (word is "eval" && next == "(" || word == "with")
                unsafeScope = true;
            if (word is "const" or "let" or "var" &&
                next is "{" or "[")
                unsafeScope = true;
            if (word is "const" or "let" or "var" or "function" or
                "class" or "interface" or "catch" &&
                Word(next))
                names.Add(next);
            // Any assignment or update to an otherwise-resolved name may
            // change call behavior. Conservative false negatives are safer.
            if (Word(word) && next is "=" or "+" or "-")
                names.Add(word);
        }
        return (unsafeScope, names);
    }
}
