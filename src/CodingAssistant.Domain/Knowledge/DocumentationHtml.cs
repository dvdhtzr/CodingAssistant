using System.Text;

namespace CodingAssistant.Domain.Knowledge;

/// <summary>One stretch of documentation text, under the headings it appeared beneath.</summary>
public sealed record DocumentationSection(IReadOnlyList<string> HeadingPath, string Text);

/// <summary>
/// Turns a documentation page into plain text under its headings. Documentation is untrusted data, so
/// this reads a page rather than running one: markup is discarded instead of interpreted, every
/// attribute is dropped before it can be read, scripts and styles are skipped without their contents
/// ever reaching the text, no link is followed and no further address is produced. It is a reader, not
/// a browser and not an HTML implementation; anything it cannot read plainly, it refuses.
///
/// It does not decide what a person would have seen. Text a page hides with styling is read like any
/// other text, because the attributes that hid it are dropped before anything reads them. That is on
/// purpose: this reader does not pretend to sanitize a page, and hidden text therefore reaches the
/// owner in the passage they approve instead of reaching a model unseen.
/// </summary>
public static class DocumentationHtml
{
    /// <summary>The parser identity a snapshot records. Change the behaviour, change this.</summary>
    public const string ParserVersion = "html-text.1";

    public const int MaximumCharacters = 524_288;
    public const int MaximumTextCharacters = 200_000;
    public const int MaximumSections = 128;

    /// <summary>Tags after which text starts a new paragraph.</summary>
    private static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase)
    {
        "address", "article", "aside", "blockquote", "dd", "div", "dl", "dt", "figure", "footer", "form",
        "header", "hr", "li", "main", "nav", "ol", "p", "pre", "section", "table", "tbody", "td", "th",
        "thead", "tr", "ul",
    };

    private static readonly Dictionary<string, char> Entities = new(StringComparer.Ordinal)
    {
        ["amp"] = '&',
        ["lt"] = '<',
        ["gt"] = '>',
        ["quot"] = '"',
        ["apos"] = '\'',
        ["nbsp"] = ' ',
        // The punctuation a documentation page writes by name. Anything else stays as the page wrote
        // it: a name this reader does not know is text, never a guess.
        ["copy"] = '\u00a9',
        ["reg"] = '\u00ae',
        ["trade"] = '\u2122',
        ["deg"] = '\u00b0',
        ["times"] = '\u00d7',
        ["middot"] = '\u00b7',
        ["bull"] = '\u2022',
        ["ndash"] = '\u2013',
        ["mdash"] = '\u2014',
        ["hellip"] = '\u2026',
        ["laquo"] = '\u00ab',
        ["raquo"] = '\u00bb',
        ["larr"] = '\u2190',
        ["rarr"] = '\u2192',
    };

    /// <summary>
    /// The page as sections, in the order they appear. The document title, when it has one, is the root
    /// of every heading path, so a passage can always say which page it came from.
    /// </summary>
    public static IReadOnlyList<DocumentationSection> Read(string? html)
    {
        var reader = new PageReader(Require(html));
        return reader.Run();
    }

    private static string Require(string? html)
    {
        if (html is not { Length: > 0 } || html.Length > MaximumCharacters)
        {
            throw new DomainException(ErrorCode.InvalidInput);
        }

        for (var index = 0; index < html.Length; index++)
        {
            if (char.IsHighSurrogate(html[index]) && index + 1 < html.Length && char.IsLowSurrogate(html[index + 1]))
            {
                index++;
            }
            else if (char.IsSurrogate(html[index]))
            {
                // Ill-formed UTF-16 would hash as a replacement character and alias another page.
                throw new DomainException(ErrorCode.InvalidInput);
            }
        }

        return html;
    }

    /// <summary>Normalizes one section's text: single spaces, blank line between paragraphs, no edges.</summary>
    private static string Normalize(string text)
    {
        var paragraphs = new List<string>();
        foreach (var paragraph in text.Split('\n'))
        {
            var words = paragraph.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 0)
            {
                paragraphs.Add(string.Join(' ', words));
            }
        }

        return string.Join("\n\n", paragraphs);
    }

    /// <summary>One pass over one page. Holds the open headings and the text collected under them.</summary>
    private sealed class PageReader(string html)
    {
        private readonly StringBuilder _text = new();
        private readonly StringBuilder _heading = new();
        private readonly string?[] _headings = new string?[7];
        private readonly List<DocumentationSection> _sections = [];
        private string? _title;
        private int _capturing;
        private bool _inTitle;
        private int _index;

        public IReadOnlyList<DocumentationSection> Run()
        {
            while (_index < html.Length)
            {
                var character = html[_index];
                if (character == '<')
                {
                    Tag();
                }
                else if (character == '&')
                {
                    Entity();
                }
                else
                {
                    Append(character);
                    _index++;
                }
            }

            Close();
            return _sections.Count > 0
                ? _sections.AsReadOnly()
                : throw new DomainException(ErrorCode.InvalidInput);
        }

        private void Append(char character)
        {
            var target = _capturing > 0 || _inTitle ? _heading : _text;
            if (target.Length > MaximumTextCharacters)
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            target.Append(char.IsControl(character) && character is not ('\n' or '\t') ? ' ' : character);
        }

        private void Break()
        {
            if (_capturing == 0 && !_inTitle)
            {
                _text.Append('\n');
            }
        }

        private void Tag()
        {
            if (html.AsSpan(_index).StartsWith("<!--", StringComparison.Ordinal))
            {
                _index = End("-->", _index + 4) + 3;
                return;
            }

            if (html.AsSpan(_index).StartsWith("<!", StringComparison.Ordinal) ||
                html.AsSpan(_index).StartsWith("<?", StringComparison.Ordinal))
            {
                _index = End(">", _index + 2) + 1;
                return;
            }

            var cursor = _index + 1;
            var closing = cursor < html.Length && html[cursor] == '/';
            cursor += closing ? 1 : 0;
            var start = cursor;
            while (cursor < html.Length && char.IsAsciiLetterOrDigit(html[cursor]))
            {
                cursor++;
            }

            if (cursor == start)
            {
                // Not a tag at all: a bare "<" in prose stays in the text.
                Append('<');
                _index++;
                return;
            }

            var name = html[start..cursor];
            _index = Attributes(cursor) + 1;
            Element(name, closing);
        }

        /// <summary>Skips a tag's attributes without reading one, so no href, src or handler is seen.</summary>
        private int Attributes(int cursor)
        {
            var quote = '\0';
            for (; cursor < html.Length; cursor++)
            {
                var character = html[cursor];
                if (quote != '\0')
                {
                    quote = character == quote ? '\0' : quote;
                }
                else if (character is '"' or '\'')
                {
                    quote = character;
                }
                else if (character == '>')
                {
                    return cursor;
                }
            }

            throw new DomainException(ErrorCode.InvalidInput);
        }

        private void Element(string name, bool closing)
        {
            if (!closing && (name.Equals("script", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("style", StringComparison.OrdinalIgnoreCase)))
            {
                // The contents never reach the text, not even as characters.
                var end = html.IndexOf("</" + name, _index, StringComparison.OrdinalIgnoreCase);
                _index = end < 0 ? throw new DomainException(ErrorCode.InvalidInput) : Attributes(end + 2) + 1;
                return;
            }

            if (name.Equals("title", StringComparison.OrdinalIgnoreCase))
            {
                Title(closing);
                return;
            }

            if (name.Length == 2 && (name[0] is 'h' or 'H') && name[1] is >= '1' and <= '6')
            {
                Heading(name[1] - '0', closing);
                return;
            }

            if (Blocks.Contains(name) || name.Equals("br", StringComparison.OrdinalIgnoreCase))
            {
                Break();
            }
        }

        private void Title(bool closing)
        {
            if (closing)
            {
                _title = Normalize(_heading.ToString());
                _heading.Clear();
                _inTitle = false;
            }
            else
            {
                _heading.Clear();
                _inTitle = true;
            }
        }

        private void Heading(int level, bool closing)
        {
            if (closing)
            {
                if (_capturing == 0)
                {
                    return;
                }

                _headings[_capturing] = Normalize(_heading.ToString());
                for (var deeper = _capturing + 1; deeper < _headings.Length; deeper++)
                {
                    _headings[deeper] = null;
                }

                _heading.Clear();
                _capturing = 0;
                return;
            }

            // The text gathered so far belongs to the headings that were open while it was read.
            Close();
            _heading.Clear();
            _capturing = level;
        }

        /// <summary>Ends the current section, keeping it only when it has text of its own.</summary>
        private void Close()
        {
            var text = Normalize(_text.ToString());
            _text.Clear();
            if (text.Length == 0)
            {
                return;
            }

            var path = new List<string>();
            if (_title is { Length: > 0 })
            {
                path.Add(_title);
            }

            for (var level = 1; level < _headings.Length; level++)
            {
                if (_headings[level] is { Length: > 0 } heading)
                {
                    path.Add(heading);
                }
            }

            if (path.Count == 0 || path.Count > DocumentationSnapshot.MaximumHeadings ||
                _sections.Count == MaximumSections)
            {
                throw new DomainException(ErrorCode.InvalidInput);
            }

            _sections.Add(new DocumentationSection(path.AsReadOnly(), text));
        }

        private void Entity()
        {
            var semicolon = html.IndexOf(';', _index);
            if (semicolon > _index && semicolon - _index <= 10 && Decode(html[(_index + 1)..semicolon]) is { } decoded)
            {
                Append(decoded);
                _index = semicolon + 1;
                return;
            }

            // An entity this reader does not know stays exactly as the page wrote it.
            Append('&');
            _index++;
        }

        private static char? Decode(string name)
        {
            if (Entities.TryGetValue(name, out var character))
            {
                return character;
            }

            if (name.Length < 2 || name[0] != '#')
            {
                return null;
            }

            var hex = name[1] is 'x' or 'X';
            var digits = name[(hex ? 2 : 1)..];
            var value = 0;
            foreach (var digit in digits)
            {
                var place = hex ? System.Globalization.CultureInfo.InvariantCulture.CompareInfo
                    .IndexOf("0123456789abcdef", char.ToLowerInvariant(digit)) : digit - '0';
                if (digits.Length is 0 or > 6 || place < 0 || (!hex && digit is < '0' or > '9'))
                {
                    return null;
                }

                value = (value * (hex ? 16 : 10)) + place;
            }

            // Only a plain character: never a surrogate half, never a control.
            return value is > 0x20 and < 0xD800 or > 0xDFFF and <= 0xFFFD ? (char)value : null;
        }

        private int End(string terminator, int from)
        {
            var end = html.IndexOf(terminator, from, StringComparison.Ordinal);
            return end < 0 ? throw new DomainException(ErrorCode.InvalidInput) : end;
        }
    }
}
