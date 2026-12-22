using System.Text.RegularExpressions;
using CodingAssistant.Domain.Review;
using static CodingAssistant.CodeAtlas.CodeAtlasEcmaIndexer;

namespace CodingAssistant.CodeAtlas;

internal static class CausalFactCollector
{
    private sealed record CausalFunction(string Name, int Open, int Close);

    // Syntax observations only. In particular, token order is not a control
    // flow proof across branches, callbacks, loops, aliases or dynamic calls.
    internal static void Collect(InvestigationSourceContext file,
        Action<int, string, string, string, string, int, int> add, List<string> diagnostics)
    {
        if (file.Path.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
        {
            CollectMarkupFacts(file, add, diagnostics);
            return;
        }

        if (!Extensions.Contains(Path.GetExtension(file.Path)))
        {
            return;
        }

        var tokens = Lex(file.Content, file.Path, diagnostics, out _);
        var functions = new List<CausalFunction>();
        for (var i = 0; i + 3 < tokens.Count; i++)
        {
            if (tokens[i].Text != "function" || !Word(tokens[i + 1].Text) ||
                tokens[i + 2].Text != "(")
            {
                continue;
            }

            var close = Closing(tokens, i + 2, "(", ")", tokens.Count);
            if (close < 0 || close + 1 >= tokens.Count || tokens[close + 1].Text != "{")
            {
                continue;
            }

            var end = Closing(tokens, close + 1, "{", "}", tokens.Count);
            if (end < 0)
            {
                continue;
            }

            functions.Add(new(tokens[i + 1].Text, close + 1, end));
        }

        var names = functions.GroupBy(f => f.Name, StringComparer.Ordinal)
            .Where(g => g.Count() == 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        if (names.Count != functions.Count)
        {
            diagnostics.Add("CAUSAL_AMBIGUOUS_FUNCTION:" + file.Path);
        }

        // Exact lexical forwarding shapes, not a general callback resolver.
        // Repeated placeholders must be the same identifier. Literal tokens
        // cannot impersonate code or a callback name.
        bool Match(int start, string pattern, out Dictionary<string, string> bindings)
        {
            bindings = new(StringComparer.Ordinal);
            var parts = pattern.Split(' ');
            if (start + parts.Length > tokens.Count)
            {
                return false;
            }

            for (var offset = 0; offset < parts.Length; offset++)
            {
                var part = parts[offset];
                var actual = tokens[start + offset];
                if (part.StartsWith('@'))
                {
                    if (!Word(actual.Text) ||
                        (bindings.TryGetValue(part, out var previous) && previous != actual.Text))
                    {
                        return false;
                    }

                    bindings[part] = actual.Text;
                }
                else if (part.StartsWith('#') ? actual.Literal != part[1..] : actual.Text != part)
                {
                    return false;
                }
            }

            return true;
        }

        string Render(Token token) => token.Spelling ?? token.Text;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var function = functions.Where(f => f.Open < i && i < f.Close)
                .OrderByDescending(f => f.Open).FirstOrDefault();
            var scope = function is null ? "<outer>" : function.Name;
            var depth = function is null ? token.Depth : token.Depth - tokens[function.Open].Depth - 1;
            void Emit(string kind, string subject, string value) =>
                add(token.Line, kind, scope, subject, value, i, depth);
            string At(int offset) => i + offset < tokens.Count && i + offset >= 0 ? tokens[i + offset].Text : "";
            string Value(int offset) => i + offset < tokens.Count ? Render(tokens[i + offset]) : "";

            if (At(1) == "." && At(2) == "forEach" &&
                Match(i, "@collection . forEach ( @item => { @item . addEventListener ( #click , ( ) => { const @value = @item . textContent ; @handler ( @value ) ; } ) ; } ) ;", out var click) &&
                names.Contains(click["@handler"]))
            {
                Emit("ClickTextForwardingSyntax", click["@handler"], click["@collection"]);
                add(tokens[i + 17].Line, "ClickTextForwardingValueSyntax", scope,
                    click["@handler"], click["@collection"], i + 17, depth);
                add(tokens[i + 24].Line, "ClickTextForwardingCallSyntax", scope,
                    click["@handler"], click["@collection"], i + 24, depth);
            }

            if (token.Text == "document" && At(2) == "addEventListener" &&
                Match(i, "document . addEventListener ( #keydown , ( @event ) => { const @value = @event . key ; @handler ( @value ) ; } ) ;", out var key) &&
                names.Contains(key["@handler"]))
            {
                Emit("KeyboardKeyForwardingSyntax", key["@handler"], "keydown");
                add(tokens[i + 11].Line, "KeyboardKeyForwardingValueSyntax", scope,
                    key["@handler"], "keydown", i + 11, depth);
                add(tokens[i + 18].Line, "KeyboardKeyForwardingCallSyntax", scope,
                    key["@handler"], "keydown", i + 18, depth);
            }

            if (Word(token.Text) && At(-1) is not ("." or "function" or "new") &&
                At(1) == "(" && names.Contains(token.Text))
            {
                Emit("NamedCallSyntax", token.Text, "");
            }

            if (token.Text == "function" && names.Contains(At(1)))
            {
                Emit("NamedFunction", At(1), "");
            }

            if (token.Text == "addEventListener" && At(-1) == "." && At(1) == "(" &&
                i + 2 < tokens.Count && tokens[i + 2].Literal is { } eventName)
            {
                Emit("EventBinding", At(-2), eventName);
            }

            if (token.Text == "getElementById" && At(-1) == "." && At(-2) == "document" &&
                At(1) == "(" && At(3) == ")" && i + 2 < tokens.Count &&
                tokens[i + 2].Literal is { } id)
            {
                Emit("DomIdLookup", id, "");
            }

            if (token.Text == "querySelectorAll" && At(-1) == "." && At(-2) == "document" &&
                At(1) == "(" && At(3) == ")" && i + 2 < tokens.Count &&
                tokens[i + 2].Literal is { } selector)
            {
                Emit("DomCollectionLookup", selector, "");
            }

            if (Word(token.Text) && At(-1) != "." && At(1) == "=" &&
                At(2) is not ("=" or "") && i + 2 < tokens.Count)
            {
                var end = i + 2;
                while (end < tokens.Count && tokens[end].Text != ";" &&
                    tokens[end].Line == token.Line && end - i <= 64)
                {
                    end++;
                }

                if (end < tokens.Count && tokens[end].Text == ";")
                {
                    var value = string.Concat(tokens.Skip(i + 2).Take(end - i - 2).Select(Render));
                    Emit(At(-1) is "let" or "const" or "var" ? "DeclarationWrite" : "IdentifierWriteSyntax",
                        token.Text, value);
                }
            }

            if (Word(token.Text) && At(-1) != "." && At(1) == "+" && At(2) == "=")
            {
                Emit("CompoundWriteSyntax", token.Text, Value(3));
            }

            if (Word(token.Text) && At(-1) == "." && At(1) == "=" && At(2) != "=")
            {
                Emit("MemberWriteSyntax", At(-2) + "." + token.Text, Value(2));
            }

            if (token.Text == "switch" && At(1) == "(" && Word(At(2)) &&
                At(3) == ")" && At(4) == "{")
            {
                var end = Closing(tokens, i + 4, "{", "}", tokens.Count);
                for (var j = i + 5; j + 2 < end; j++)
                {
                    if (tokens[j].Depth == tokens[i + 4].Depth + 1 && tokens[j].Text == "case" &&
                        tokens[j + 1].Literal is { } label && tokens[j + 2].Text == ":")
                    {
                        add(tokens[j].Line, "SwitchLiteralCaseSyntax", scope, At(2), label, j, depth + 1);
                    }
                }
            }

            if (token.Text == "if" && At(1) == "(")
            {
                var close = Closing(tokens, i + 1, "(", ")", tokens.Count);
                if (close > i && close - i <= 64 && close + 1 < tokens.Count && tokens[close + 1].Text == "{")
                {
                    var end = Closing(tokens, close + 1, "{", "}", tokens.Count);
                    var predicate = string.Concat(tokens.Skip(i + 2).Take(close - i - 2).Select(Render));
                    Emit("BranchPredicateSyntax", predicate, "");
                    if (end == close + 4 && tokens[close + 2].Text == "return" &&
                        tokens[close + 3].Text == ";")
                    {
                        Emit("ReturnGuardSyntax", predicate, "");
                    }

                    if (end == close + 8 && names.Contains(tokens[close + 2].Text) &&
                        tokens[close + 3].Text == "(" && tokens[close + 4].Text == ")" &&
                        tokens[close + 5].Text == ";" && tokens[close + 6].Text == "return" &&
                        tokens[close + 7].Text == ";")
                    {
                        Emit("DispatchBranchSyntax", predicate, tokens[close + 2].Text);
                        for (var j = i + 2; j + 4 < close; j++)
                        {
                            if (Word(tokens[j].Text) && tokens[j + 1].Text == "=" &&
                                tokens[j + 2].Text == "=" && tokens[j + 3].Text == "=" &&
                                tokens[j + 4].Literal is { } action)
                            {
                                Emit("DispatchLiteralCandidate", action, tokens[close + 2].Text);
                            }
                        }
                    }
                }
            }

            if (token.Spelling is { } spelling && spelling.StartsWith((char)96))
            {
                // Only simple identifier interpolation is represented. More
                // complex expressions remain in the source reference itself.
                foreach (Match match in Regex.Matches(spelling, @"\$\{([A-Za-z_$][A-Za-z0-9_$]*)\}",
                    RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                {
                    Emit("TemplateIdentifierReadSyntax", match.Groups[1].Value, "");
                }
            }
        }
    }

    private static void CollectMarkupFacts(InvestigationSourceContext file,
        Action<int, string, string, string, string, int, int> add, List<string> diagnostics)
    {
        // Only quoted attributes on literal start tags. Never assert absence
        // from this projection: runtime markup, HTML recovery and scripts can
        // create additional elements.
        var source = Regex.Replace(file.Content, @"<!--[\s\S]*?(?:-->|$)|<(script|style|textarea|template)\b[^>]*>[\s\S]*?</\1\s*>",
            match => string.Concat(match.Value.Select(c => c is '\r' or '\n' ? c : ' ')),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        var tags = Regex.Matches(source, @"<([A-Za-z][A-Za-z0-9:-]*)\b(?:[^<>""']|""[^""]*""|'[^']*')*>",
            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        var line = 1;
        var prior = 0;
        foreach (Match tag in tags)
        {
            for (var i = prior; i < tag.Index; i++)
            {
                if (source[i] == '\n')
                {
                    line++;
                }
            }

            prior = tag.Index;
            // Only plain, unescaped, direct button text with an immediate
            // closing tag. Nested markup and entity decoding are unresolved.
            if (tag.Groups[1].Value.Equals("button", StringComparison.OrdinalIgnoreCase))
            {
                var tail = source[(tag.Index + tag.Length)..];
                var direct = Regex.Match(tail, @"\A([^<>&]{1,240})</button\s*>",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
                if (direct.Success && !string.IsNullOrWhiteSpace(direct.Groups[1].Value))
                {
                    add(line, "MarkupButtonDirectText", "button", direct.Groups[1].Value, "", tag.Index, 0);
                }
            }

            var attrs = Regex.Matches(tag.Value, @"([A-Za-z][A-Za-z0-9:-]*)\s*=\s*(?:""([^""]*)""|'([^']*)')",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            foreach (Match attr in attrs)
            {
                var name = attr.Groups[1].Value.ToLowerInvariant();
                if (name is not ("id" or "aria-label"))
                {
                    continue;
                }

                var value = attr.Groups[2].Success ? attr.Groups[2].Value : attr.Groups[3].Value;
                if (value.Length is > 0 and <= 240)
                {
                    add(line, name == "id" ? "MarkupIdDeclaration" : "MarkupAccessibleLabel",
                        tag.Groups[1].Value.ToLowerInvariant(), value, "", tag.Index, 0);
                }
            }
        }

        diagnostics.Add("CAUSAL_MARKUP_LITERAL_ONLY:" + file.Path);
    }
}
