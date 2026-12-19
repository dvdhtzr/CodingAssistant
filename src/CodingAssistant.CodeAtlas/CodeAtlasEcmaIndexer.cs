using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
namespace CodingAssistant.CodeAtlas;

/// <summary>
/// M8.2: conservative TypeScript/JavaScript declaration indexing.
/// This is a bounded lexical source-structure projection, NOT a JS/TS
/// semantic compiler. No source, packages, scripts, imports or build steps
/// are executed, and no calls/inheritance are invented from syntax.
/// </summary>
public static partial class CodeAtlasEcmaIndexer
{
    public static AtlasSnapshot Enrich(AtlasSnapshot graph,
        IReadOnlyList<EngineeringSourceFile> source)
    {
        var files = graph.Nodes.Where(n => n.Kind == "File" &&
            n.Path is not null).ToDictionary(n => n.Path!, n => n,
                StringComparer.Ordinal);
        var candidates = source.Where(f => files.ContainsKey(f.Path) &&
            Extensions.Contains(Path.GetExtension(f.Path)))
            .OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        if (candidates.Length == 0)
            return graph;

        var nodes = graph.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        var edges = graph.Edges.ToDictionary(e =>
            e.Kind + "|" + e.SourceId + "|" + e.TargetId,
            StringComparer.Ordinal);
        var diagnostics = graph.Diagnostics.ToList();
        var incomplete = false;
        var tokenCache = new Dictionary<string, List<Token>>(
            StringComparer.Ordinal);

        string Add(string kind, string identity, string label,
            string parent, string path, int line)
        {
            var id = CodeAtlasIndexer.Id(kind, identity);
            if (nodes.ContainsKey(id))
                return id;
            if (nodes.Count >= CodeAtlasIndexer.MaximumNodes)
            {
                if (!diagnostics.Contains("ECMA_NODE_LIMIT"))
                    diagnostics.Add("ECMA_NODE_LIMIT");
                incomplete = true;
                return "";
            }
            var node = new AtlasNode(id, kind, label, identity,
                parent, path, line);
            nodes.Add(id, node);
            return id;
        }
        void Link(string from, string to, string kind,
            string? evidencePath = null, int? evidenceLine = null,
            string resolution = "Syntax")
        {
            if (!nodes.ContainsKey(from) || !nodes.ContainsKey(to))
                return;
            var key = kind + "|" + from + "|" + to;
            if (edges.ContainsKey(key))
                return;
            if (edges.Count >= CodeAtlasIndexer.MaximumEdges)
            {
                if (!diagnostics.Contains("ECMA_EDGE_LIMIT"))
                    diagnostics.Add("ECMA_EDGE_LIMIT");
                incomplete = true;
                return;
            }
            edges.Add(key, new AtlasEdge(from, to, kind,
                evidencePath, evidenceLine, resolution));
        }

        foreach (var file in candidates)
        {
            var fileNode = files[file.Path];
            var tokens = Lex(file.Content, file.Path, diagnostics,
                out var lexIncomplete);
            tokenCache[file.Path] = tokens;
            incomplete |= lexIncomplete;
            var identity = graph.RunId + "|" + file.Path + "|";
            foreach (var (literal, line) in Imports(tokens))
            {
                var (target, problem) = Resolve(file.Path, literal, files);
                if (target is not null)
                {
                    Link(fileNode.Id, files[target].Id, "ModuleImports",
                        file.Path, line, "LiteralLocalModule");
                }
                else if (problem is not null && diagnostics.Count < 64)
                {
                    diagnostics.Add("ECMA_LOCAL_IMPORT_" + problem +
                        ":" + file.Path + ":" + line);
                }
            }

            void Declare(string kind, string qualified, string name,
                string parentId, int line)
            {
                var node = Add(kind, identity + qualified, name,
                    parentId, file.Path, line);
                Link(parentId, node, "Contains");
                if (parentId != fileNode.Id)
                    Link(fileNode.Id, node, "Declares");
            }

            for (var i = 0; i < tokens.Count; i++)
            {
                var token = tokens[i];
                if (token.Depth != 0)
                    continue;
                if (token.Text is "class" or "interface" &&
                    i + 1 < tokens.Count && Word(tokens[i + 1].Text))
                {
                    // A named class/interface and a matching body at top level.
                    var name = tokens[i + 1].Text;
                    var body = -1;
                    for (var j = i + 2; j < tokens.Count &&
                        j < i + 100; j++)
                    {
                        if (tokens[j].Depth != 0)
                            break;
                        if (tokens[j].Text is ";" or "=")
                            break;
                        if (tokens[j].Text == "{")
                        { body = j; break; }
                    }
                    if (body < 0)
                        continue;
                    var end = Closing(tokens, body, "{", "}", tokens.Count);
                    if (end < 0)
                    { incomplete = true; continue; }
                    var kind = token.Text == "class" ? "Class" : "Interface";
                    var typeKey = name;
                    var typeId = Add(kind, identity + typeKey, name,
                        fileNode.Id, file.Path, token.Line);
                    Link(fileNode.Id, typeId, "Contains");

                    for (var j = body + 1; j < end; j++)
                    {
                        if (tokens[j].Depth != 1 ||
                            !Word(tokens[j].Text))
                            continue;
                        var previous = j > body + 1 ? tokens[j - 1].Text : "{";
                        if (previous is "=" or "." or ":" or "new" or
                            "return" or "=>" or "(" or ",")
                            continue;
                        var param = ParametersAt(tokens, j + 1, end);
                        if (param < 0)
                            continue;
                        var close = Closing(tokens, param, "(", ")", end);
                        if (close < 0)
                            continue;
                        // Only a member declaration: a semicolon, a method
                        // body, or a TS return annotation after parameters.
                        if (close + 1 >= end ||
                            tokens[close + 1].Text is not ("{" or ":" or ";" or "?"))
                            continue;
                        var memberName = tokens[j].Text;
                        var constructor = memberName == "constructor";
                        var memberKind = constructor ? "Constructor" : "Method";
                        var label = memberName + "(" + Signature(tokens,
                            param, close) + ")";
                        var memberKey = name + "." + label;
                        var memberId = Add(memberKind, identity + memberKey,
                            label, typeId, file.Path, tokens[j].Line);
                        Link(typeId, memberId, "Contains");
                        Link(fileNode.Id, memberId, "Declares");
                    }
                    i = end;
                    continue;
                }
                if (token.Text == "function" && i + 1 < tokens.Count &&
                    Word(tokens[i + 1].Text))
                {
                    var name = tokens[i + 1].Text;
                    var open = ParametersAt(tokens, i + 2, tokens.Count);
                    if (open < 0)
                        continue;
                    var close = Closing(tokens, open, "(", ")", tokens.Count);
                    if (close < 0)
                        continue;
                    var label = name + "(" + Signature(tokens, open, close) + ")";
                    Declare("Function", label, label, fileNode.Id, token.Line);
                    i = close;
                    continue;
                }
                if (token.Text is not ("const" or "let" or "var") ||
                    i + 1 >= tokens.Count || !Word(tokens[i + 1].Text))
                    continue;
                var binding = tokens[i + 1].Text;
                var arrow = -1;
                for (var j = i + 2; j < tokens.Count && j < i + 120; j++)
                {
                    if (tokens[j].Depth != 0 || tokens[j].Text == ";")
                        break;
                    if (tokens[j].Text == "=>")
                    { arrow = j; break; }
                }
                if (arrow < 0)
                    continue;
                // A top-level named arrow assignment is source structure,
                // not proof of React component behavior or any call edge.
                var signature = binding + "(arrow)";
                Declare("Function", signature, signature, fileNode.Id, token.Line);
                i = arrow;
            }
        }

        // M8.11: A named import can target only a DIRECT, uniquely indexed
        // export in the same saved graph. This is a source-level symbol
        // reference, not a call edge or compiler-backed semantic binding.
        var exported = new Dictionary<string,
            Dictionary<string, AtlasNode>>(StringComparer.Ordinal);
        foreach (var file in candidates)
        {
            var exports = new Dictionary<string, AtlasNode>(
                StringComparer.Ordinal);
            var ambiguous = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (name, kind) in DirectExports(tokenCache[file.Path]))
            {
                var matches = nodes.Values.Where(n => n.Path == file.Path &&
                    n.Kind == kind &&
                    (kind == "Function"
                        ? n.Name.StartsWith(name + "(", StringComparison.Ordinal)
                        : n.Name == name)).ToArray();
                // Constants without an indexed callable declaration are
                // unsupported symbol kinds, not ambiguous source. Once a
                // name is ambiguous it cannot become resolvable again.
                if (matches.Length == 0 || ambiguous.Contains(name))
                    continue;
                if (matches.Length != 1 || !exports.TryAdd(name, matches[0]))
                {
                    ambiguous.Add(name);
                    exports.Remove(name);
                }
            }
            foreach (var name in ambiguous)
            {
                incomplete = true;
                if (diagnostics.Count < 64)
                    diagnostics.Add("ECMA_EXPORT_AMBIGUOUS:" + file.Path +
                        ":" + name);
            }
            exported[file.Path] = exports;
        }

        foreach (var file in candidates)
        {
            foreach (var imported in NamedImports(tokenCache[file.Path]))
            {
                var (target, _) = Resolve(file.Path, imported.Module, files);
                if (target is null || !exported.TryGetValue(target,
                    out var declarations) ||
                    !declarations.TryGetValue(imported.Name, out var symbol))
                    continue;
                Link(files[file.Path].Id, symbol.Id, "SymbolImports",
                    file.Path, imported.Line, "ExplicitLocalNamedExport");
            }
        }

        // M8.12: file-scoped bare-name extends/implements relationships.
        // Bind only uniquely declared types or uniquely named local imports
        // with direct exports. Never infer a call or runtime implementation.
        foreach (var file in candidates)
        {
            var tokens = tokenCache[file.Path];
            var typeClauses = TypeClauses(tokens);
            if (typeClauses.Count == 0)
                continue;
            var ownTypes = tokens.Select((token, index) => (token, index))
                .Where(x => TypeDeclarationAt(tokens, x.index))
                .GroupBy(x => x.token.Text + "|" + tokens[x.index + 1].Text,
                    StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(),
                    StringComparer.Ordinal);
            var localBindings = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i + 1 < tokens.Count; i++)
                if (tokens[i].Depth == 0 &&
                    (tokens[i].Text is "class" or "interface" or
                        "function" or "const" or "let" or "var") &&
                    Word(tokens[i + 1].Text))
                    localBindings.Add(tokens[i + 1].Text);

            var bindings = NamedImports(tokens);
            var uniqueImports = bindings.GroupBy(b => b.LocalName,
                    StringComparer.Ordinal)
                .Where(g => g.Count() == 1 &&
                    !localBindings.Contains(g.Key))
                .ToDictionary(g => g.Key, g => g.Single(),
                    StringComparer.Ordinal);

            AtlasNode? ResolveType(string name, string kind)
            {
                // Local declarations shadow imported bindings; duplicates
                // and incompatible kinds cannot be safely linked.
                if (localBindings.Contains(name))
                {
                    var declarationKind = kind == "Class" ?
                        "class" : "interface";
                    if (!ownTypes.TryGetValue(
                        declarationKind + "|" + name, out var count)
                        || count != 1 ||
                        bindings.Any(b => b.LocalName == name))
                        return null;
                    return nodes.Values.SingleOrDefault(n =>
                        n.Path == file.Path && n.Kind == kind &&
                        n.Name == name && n.ParentId == files[file.Path].Id);
                }
                if (!uniqueImports.TryGetValue(name, out var imported))
                    return null;
                var (target, _) = Resolve(file.Path, imported.Module, files);
                return target is not null &&
                    exported.TryGetValue(target, out var symbols) &&
                    symbols.TryGetValue(imported.Name, out var symbol) &&
                    symbol.Kind == kind ? symbol : null;
            }

            foreach (var clause in typeClauses)
            {
                if (!ownTypes.TryGetValue(
                    clause.OwnerKind + "|" + clause.Owner,
                    out var ownerCount) || ownerCount != 1)
                    continue;
                var owner = nodes.Values.SingleOrDefault(n =>
                    n.Path == file.Path && n.Name == clause.Owner &&
                    n.Kind == (clause.OwnerKind == "class"
                        ? "Class" : "Interface") &&
                    n.ParentId == files[file.Path].Id);
                if (owner is null)
                    continue;
                var expectedKind = clause.Relation == "Implements" ||
                    clause.OwnerKind == "interface"
                    ? "Interface" : "Class";
                var target = ResolveType(clause.Target, expectedKind);
                if (target is null || owner.Id == target.Id)
                    continue;
                Link(owner.Id, target.Id, clause.Relation,
                    file.Path, clause.Line, "ExplicitEcmaTypeClause");
            }
        }

        // M8.13-M8.14: explicit, direct calls inside top-level named
        // functions with safely parsed parameters. Targets may also be
        // immutable const arrows in the same saved source graph.
        // Evidence is lexical source syntax, never runtime call proof.
        var direct = candidates.ToDictionary(f => f.Path,
            f => DirectFunctions(tokenCache[f.Path]), StringComparer.Ordinal);
        var arrows = candidates.ToDictionary(f => f.Path,
            f => ConstantArrows(tokenCache[f.Path]), StringComparer.Ordinal);
        var localNames = candidates.ToDictionary(f => f.Path, f =>
        {
            var t = tokenCache[f.Path];
            var names = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var i = 0; i + 1 < t.Count; i++)
            {
                if (t[i].Depth != 0 ||
                    t[i].Text is not ("function" or "class" or
                        "interface" or "const" or "let" or "var") ||
                    !Word(t[i + 1].Text))
                    continue;
                names[t[i + 1].Text] =
                    names.GetValueOrDefault(t[i + 1].Text) + 1;
            }
            return names;
        }, StringComparer.Ordinal);

        // A file-scoped assignment can replace a declared function before
        // its call site runs. Avoid presenting that mutable binding as an
        // unambiguous callee. Unresolved module-level destructuring/eval
        // invalidates this deliberately limited projection for the file.
        var rebound = new Dictionary<string, HashSet<string>>(
            StringComparer.Ordinal);
        var unsafeFiles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in candidates)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            var t = tokenCache[file.Path];
            var parens = 0;
            var brackets = 0;
            for (var i = 0; i + 1 < t.Count; i++)
            {
                // The lexical depth tracks braces only. Parameter defaults
                // and argument expressions are inside parentheses and must
                // not be mistaken for module-level assignments.
                if (t[i].Text == "(")
                { parens++; continue; }
                if (t[i].Text == ")")
                {
                    parens = Math.Max(0, parens - 1);
                    continue;
                }
                if (t[i].Text == "[")
                { brackets++; continue; }
                if (t[i].Text == "]")
                {
                    brackets = Math.Max(0, brackets - 1);
                    continue;
                }
                if (t[i].Depth != 0 || parens != 0 || brackets != 0)
                    continue;
                var word = t[i].Text;
                var next = t[i + 1].Text;
                if ((word is "let" or "const" or "var") &&
                    (next is "{" or "[") ||
                    (word == "eval" && next == "("))
                    unsafeFiles.Add(file.Path);
                // Declaration initializers do not rebind an existing
                // symbol. Later top-level assignments still disqualify it.
                var previous = i > 0 ? t[i - 1].Text : "";
                if (Word(word) && next == "=" &&
                    previous is not ("const" or "let" or "var"))
                    names.Add(word);
            }
            rebound[file.Path] = names;
        }

        AtlasNode? FunctionNode(string path, string name)
        {
            var matches = nodes.Values.Where(n =>
                n.Kind == "Function" && n.Path == path &&
                n.ParentId == files[path].Id &&
                n.Name.StartsWith(name + "(", StringComparison.Ordinal))
                .Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }

        bool UniqueCallable(string path, string name)
        {
            if (unsafeFiles.Contains(path) ||
                rebound[path].Contains(name) ||
                localNames[path].GetValueOrDefault(name) != 1)
                return false;
            var functions = direct[path].Count(f => f.Name == name);
            var constants = arrows[path].Count(n => n == name);
            if (functions + constants != 1)
                return false;
            var node = FunctionNode(path, name);
            return node is not null && (functions == 1 ||
                node.Name == name + "(arrow)");
        }

        foreach (var file in candidates)
        {
            if (unsafeFiles.Contains(file.Path))
                continue;
            var t = tokenCache[file.Path];
            var imported = NamedImports(t);
            var importsByName = imported
                .GroupBy(x => x.LocalName, StringComparer.Ordinal)
                .Where(g => g.Count() == 1 &&
                    !localNames[file.Path].ContainsKey(g.Key))
                .ToDictionary(g => g.Key, g => g.Single(),
                    StringComparer.Ordinal);
            var localDirect = direct[file.Path]
                .GroupBy(f => f.Name, StringComparer.Ordinal)
                .Where(g => g.Count() == 1 &&
                    UniqueCallable(file.Path, g.Key) &&
                    !imported.Any(x => x.LocalName == g.Key))
                .ToDictionary(g => g.Key, g => g.Single(),
                    StringComparer.Ordinal);
            foreach (var caller in direct[file.Path].Where(f =>
                localDirect.ContainsKey(f.Name)))
            {
                var callerNode = FunctionNode(file.Path, caller.Name);
                if (callerNode is null)
                    continue;
                var parameters = SimpleParameters(t, caller);
                if (parameters is null)
                    continue;
                var (unsafeScope, blocked) = CallShadows(t, caller);
                if (unsafeScope)
                    continue;
                blocked.UnionWith(parameters);

                for (var i = caller.BodyOpen + 1;
                    i + 1 < caller.BodyClose; i++)
                {
                    if (t[i].Depth != 1 || !Word(t[i].Text) ||
                        t[i + 1].Text != "(" ||
                        blocked.Contains(t[i].Text) ||
                        rebound[file.Path].Contains(t[i].Text))
                        continue;
                    var before = t[i - 1].Text;
                    if (before is not ("{" or ";" or "return" or "await"))
                        continue;
                    if (before == "{" && i - 1 != caller.BodyOpen)
                        continue;
                    var end = Closing(t, i + 1, "(", ")",
                        caller.BodyClose);
                    if (end < 0 || end + 1 >= caller.BodyClose ||
                        t[end + 1].Text != ";")
                        continue;

                    AtlasNode? target = null;
                    if (UniqueCallable(file.Path, t[i].Text) &&
                        !imported.Any(b => b.LocalName == t[i].Text))
                        target = FunctionNode(file.Path, t[i].Text);
                    else if (importsByName.TryGetValue(t[i].Text,
                        out var binding) && !binding.TypeOnly)
                    {
                        var (targetPath, _) = Resolve(file.Path,
                            binding.Module, files);
                        if (targetPath is not null &&
                            UniqueCallable(targetPath, binding.Name) &&
                            exported.TryGetValue(targetPath,
                                out var directExports) &&
                            directExports.TryGetValue(binding.Name,
                                out var exportNode) &&
                            exportNode.Kind == "Function")
                        {
                            var named = FunctionNode(targetPath,
                                binding.Name);
                            if (named?.Id == exportNode.Id)
                                target = named;
                        }
                    }
                    if (target is not null)
                        Link(callerNode.Id, target.Id, "Calls",
                            file.Path, t[i].Line,
                            "ExplicitEcmaDirectCallSyntax");
                }
            }
        }
        var hasCSharp = source.Any(f => files.ContainsKey(f.Path) &&
            f.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase));
        var coverage = hasCSharp ?
            (graph.Coverage == "STATIC_SEMANTIC" && !incomplete ?
                "MIXED_CSHARP_STATIC_ECMA_STRUCTURE" :
                "MIXED_PARTIAL_CSHARP_ECMA_STRUCTURE") :
            incomplete ? "PARTIAL_ECMA_STRUCTURE" : "ECMA_STRUCTURE_ONLY";
        return graph with
        {
            Coverage = coverage,
            Nodes = nodes.Values.OrderBy(n => n.Kind, StringComparer.Ordinal)
                .ThenBy(n => n.QualifiedName, StringComparer.Ordinal).ToArray(),
            Edges = edges.Values.OrderBy(e => e.Kind, StringComparer.Ordinal)
                .ThenBy(e => e.SourceId, StringComparer.Ordinal)
                .ThenBy(e => e.TargetId, StringComparer.Ordinal).ToArray(),
            Diagnostics = diagnostics.AsReadOnly()
        };
    }
}
