using System.Text.RegularExpressions;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;

namespace CodingAssistant.CodeAtlas;

/// <summary>
/// M8.7: bounded Java source declaration projection in the API host.
/// Parses only persisted text. Never launches javac, builds, restores
/// dependencies, resolves the classpath or claims runtime call semantics.
/// </summary>
public static partial class CodeAtlasJavaIndexer
{
    public static AtlasSnapshot Enrich(AtlasSnapshot graph,
        IReadOnlyList<EngineeringSourceFile> source)
    {
        var indexedFiles = graph.Nodes.Where(n => n.Kind == "File" &&
            n.Path is not null).ToDictionary(n => n.Path!,
                StringComparer.Ordinal);
        var candidates = source.Where(f =>
            indexedFiles.ContainsKey(f.Path) &&
            f.Path.EndsWith(".java", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        if (candidates.Length == 0)
            return graph;

        var nodes = graph.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        var edges = graph.Edges.ToDictionary(e =>
            e.Kind + "|" + e.SourceId + "|" + e.TargetId,
            StringComparer.Ordinal);
        var diagnostics = graph.Diagnostics.ToList();
        var partial = false;
        var importStatements = new List<(string Path, string TypeName, int Line)>();
        var typeHeads = new List<TypeHead>();
        var root = graph.Nodes.FirstOrDefault(n => n.Kind == "Repository")
            ?? throw new DomainException(ErrorCode.AtlasSnapshotCorrupt);

        void Problem(string reason, string path)
        {
            partial = true;
            if (diagnostics.Count < 80)
                diagnostics.Add("JAVA_" + reason + ":" + path);
        }
        string Add(string kind, string name, string qualified,
            string parent, string path, int line)
        {
            var id = CodeAtlasIndexer.Id(kind, qualified);
            if (nodes.ContainsKey(id))
                return id;
            if (nodes.Count >= CodeAtlasIndexer.MaximumNodes)
            {
                Problem("NODE_LIMIT", path);
                return "";
            }
            nodes.Add(id, new AtlasNode(id, kind, name, qualified,
                parent, path, line));
            return id;
        }
        void Link(string from, string to, string kind, string path)
        {
            if (from.Length == 0 || to.Length == 0)
                return;
            var key = kind + "|" + from + "|" + to;
            if (edges.ContainsKey(key))
                return;
            if (edges.Count >= CodeAtlasIndexer.MaximumEdges)
            {
                Problem("EDGE_LIMIT", path);
                return;
            }
            edges.Add(key, new AtlasEdge(from, to, kind));
        }

        foreach (var file in candidates)
        {
            var fileId = indexedFiles[file.Path].Id;
            var lines = file.Content.Split('\n');
            var maxLines = Math.Min(lines.Length, 12000);
            if (maxLines < lines.Length)
                Problem("LINE_LIMIT", file.Path);
            var blockComment = false;
            var textBlock = false;
            var depth = 0;
            var packageName = "";
            var namespaceId = "";
            var types = new Stack<TypeScope>();

            for (var n = 0; n < maxLines; n++)
            {
                var literalError = false;
                var line = Mask(lines[n].TrimEnd('\r'),
                    ref blockComment, ref textBlock, ref literalError);
                if (literalError)
                    Problem("UNCLOSED_LITERAL", file.Path);
                var code = line.Trim();
                if (code.Length == 0)
                    continue;
                while (types.Count > 0 && depth < types.Peek().Depth)
                    types.Pop();

                if (depth == 0)
                {
                    if (code.Length <= 400)
                    {
                        var imported = TypeImport.Match(code);
                        if (imported.Success)
                            importStatements.Add((file.Path,
                                imported.Groups["type"].Value, n + 1));
                    }
                    var pkg = Package.Match(code);
                    if (pkg.Success)
                    {
                        packageName = pkg.Groups[1].Value;
                        namespaceId = Add("Namespace", packageName,
                            graph.RunId + "|java-package:" + packageName,
                            root.Id, file.Path, n + 1);
                        Link(root.Id, namespaceId, "Contains", file.Path);
                        Link(fileId, namespaceId, "Declares", file.Path);
                    }
                }

                var owningType = types.Count == 0 ? null : types.Peek();
                var declarationPosition = owningType is null ?
                    depth == 0 : depth == owningType.Depth;
                var foundType = false;
                if (declarationPosition)
                {
                    var match = TypeDeclaration.Match(code);
                    if (match.Success)
                    {
                        var open = code.IndexOf('{', match.Length);
                        if (open < 0)
                        {
                            Problem("UNSUPPORTED_TYPE", file.Path);
                        }
                        else
                        {
                            var kind = match.Groups[1].Value switch
                            {
                                "interface" => "Interface",
                                "enum" => "Enum",
                                _ => "Class"
                            };
                            var name = match.Groups[2].Value;
                            var relative = owningType is null ? name :
                                owningType.Qualified + "." + name;
                            var fq = (packageName.Length == 0 ? "" :
                                packageName + ".") + relative;
                            var id = Add(kind, name,
                                graph.RunId + "|" + file.Path + "|" + fq,
                                owningType?.Id ?? (namespaceId.Length == 0 ?
                                    fileId : namespaceId),
                                file.Path, n + 1);
                            Link(owningType?.Id ?? (namespaceId.Length == 0 ?
                                fileId : namespaceId),
                                id, "Contains", file.Path);
                            Link(fileId, id, "Declares", file.Path);
                            if (owningType is null && depth == 0 &&
                                id.Length > 0)
                                typeHeads.Add(new TypeHead(file.Path,
                                    packageName, name, kind, id,
                                    code[match.Length..open].Trim(), n + 1));
                            if (id.Length > 0)
                                types.Push(new TypeScope(name, relative, id,
                                    depth + 1));
                            foundType = true;
                            var inline = code[(open + 1)..].Trim();
                            if (inline.Length > 0 && inline != "}")
                                Problem("INLINE_BODY_PARTIAL", file.Path);
                        }
                    }
                }

                if (!foundType && owningType is not null &&
                    depth == owningType.Depth &&
                    !code.Contains("->", StringComparison.Ordinal))
                {
                    var open = code.IndexOf('(');
                    if (open > 0)
                    {
                        var close = Closing(code, open);
                        if (close < 0)
                        {
                            Problem("UNSUPPORTED_SIGNATURE", file.Path);
                        }
                        else
                        {
                            var prefix = code[..open].TrimEnd();
                            var nameMatch = NameBeforeParen.Match(prefix);
                            if (nameMatch.Success)
                            {
                                var name = nameMatch.Groups[1].Value;
                                var modifiersOrType = prefix[..nameMatch.Index]
                                    .Trim();
                                var tail = code[(close + 1)..].TrimStart();
                                var validBody = tail.StartsWith('{') ||
                                    tail.StartsWith(';') ||
                                    (tail.StartsWith("throws ", StringComparison.Ordinal) &&
                                     (tail.Contains('{') || tail.Contains(';')));
                                var constructor = name == owningType.Name;
                                var callable = !prefix.Contains('=') &&
                                    !modifiersOrType.EndsWith('.') &&
                                    modifiersOrType != "return" &&
                                    modifiersOrType != "new" &&
                                    modifiersOrType != "throw" &&
                                    (constructor || modifiersOrType.Length > 0);
                                if (validBody && callable &&
                                    name is not ("if" or "while" or "for" or
                                        "switch" or "catch" or "super" or "this"))
                                {
                                    var args = code[(open + 1)..close]
                                        .Replace(" ", "", StringComparison.Ordinal);
                                    if (args.Length > 128)
                                        args = args[..128] + "…";
                                    var kind = constructor ?
                                        "Constructor" : "Method";
                                    var label = name + "(" + args + ")";
                                    var qualified = graph.RunId + "|" +
                                        file.Path + "|" + owningType.Qualified +
                                        "." + label;
                                    var id = Add(kind, label, qualified,
                                        owningType.Id, file.Path, n + 1);
                                    Link(owningType.Id, id, "Contains", file.Path);
                                    Link(fileId, id, "Declares", file.Path);
                                }
                            }
                        }
                    }
                }

                depth += code.Count(c => c == '{') -
                    code.Count(c => c == '}');
                if (depth < 0)
                {
                    Problem("UNBALANCED_BRACES", file.Path);
                    depth = 0;
                    types.Clear();
                }
                while (types.Count > 0 && depth < types.Peek().Depth)
                    types.Pop();
            }
            if (depth != 0)
                Problem("UNBALANCED_BRACES", file.Path);
            if (blockComment)
                Problem("UNCLOSED_COMMENT", file.Path);
            if (textBlock)
                Problem("UNCLOSED_TEXT_BLOCK", file.Path);
        }

        // Build the lookup AFTER all declarations are indexed. Java source
        // directories are not necessarily the package root; use the
        // declared package and type, never a guessed folder mapping.
        var javaTypes = nodes.Values.Where(n =>
                (n.Kind is "Class" or "Interface" or "Enum") &&
                n.Path is not null &&
                n.Path.EndsWith(".java", StringComparison.OrdinalIgnoreCase) &&
                n.QualifiedName.StartsWith(graph.RunId + "|" + n.Path + "|",
                    StringComparison.Ordinal))
            .GroupBy(n => n.QualifiedName[
                (graph.RunId.Length + n.Path!.Length + 2)..],
                StringComparer.Ordinal)
            .ToDictionary(g => g.Key,
                g => g.Select(n => n.Path!)
                    .Distinct(StringComparer.Ordinal).ToArray(),
                StringComparer.Ordinal);

        foreach (var reference in importStatements)
        {
            if (!javaTypes.TryGetValue(reference.TypeName, out var paths))
                continue; // external dependency, not a saved-source link
            if (paths.Length != 1)
            {
                Problem("IMPORT_AMBIGUOUS:" + reference.Line, reference.Path);
                continue;
            }
            if (paths[0] == reference.Path)
                continue;
            var from = indexedFiles[reference.Path].Id;
            var to = indexedFiles[paths[0]].Id;
            var key = "ModuleImports|" + from + "|" + to;
            if (edges.ContainsKey(key))
                continue;
            if (edges.Count >= CodeAtlasIndexer.MaximumEdges)
            {
                Problem("EDGE_LIMIT", reference.Path);
                continue;
            }
            edges.Add(key, new AtlasEdge(from, to, "ModuleImports",
                reference.Path, reference.Line,
                "ExplicitJavaTypeSource"));
        }

        // M8.15: resolve direct extends/implements only against saved,
        // unique top-level declarations. Java source folders do not establish
        // packages, and an import is not a compiled classpath binding.
        var typesByQualifiedName = typeHeads
            .GroupBy(head => (head.Package.Length == 0 ? "" :
                head.Package + ".") + head.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(),
                StringComparer.Ordinal);
        var importsByFile = importStatements
            .GroupBy(reference => reference.Path, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(),
                StringComparer.Ordinal);

        foreach (var head in typeHeads)
        {
            var ownName = (head.Package.Length == 0 ? "" :
                head.Package + ".") + head.Name;
            if (typesByQualifiedName[ownName].Length != 1)
                continue; // Duplicate owners are not unique source symbols.
            var relations = Relations(head);
            if (relations is null)
            {
                Problem("TYPE_CLAUSE_UNSUPPORTED:" + head.Line,
                    head.Path);
                continue;
            }
            foreach (var relation in relations)
            {
                var candidateName = (head.Package.Length == 0 ? "" :
                    head.Package + ".") + relation.Name;
                var samePackage = typesByQualifiedName.TryGetValue(
                    candidateName, out var available) ? available : [];
                var imported = importsByFile.GetValueOrDefault(head.Path,
                    []).Where(reference => reference.TypeName.EndsWith(
                        "." + relation.Name, StringComparison.Ordinal))
                    .ToArray();
                if (samePackage.Length > 1 || imported.Length > 1 ||
                    (samePackage.Length > 0 && imported.Length > 0 &&
                     imported[0].TypeName != candidateName))
                {
                    Problem("TYPE_CLAUSE_AMBIGUOUS:" + head.Line, head.Path);
                    continue;
                }
                var matched = samePackage;
                if (matched.Length == 0 && imported.Length == 1)
                    matched = typesByQualifiedName.GetValueOrDefault(
                        imported[0].TypeName, []);
                if (matched.Length > 1)
                {
                    Problem("TYPE_CLAUSE_AMBIGUOUS:" + head.Line, head.Path);
                    continue;
                }
                if (matched.Length != 1 ||
                    matched[0].Kind != relation.ExpectedKind ||
                    matched[0].Id == head.Id)
                    continue;
                var to = matched[0].Id;
                var key = relation.Kind + "|" + head.Id + "|" + to;
                if (edges.ContainsKey(key))
                    continue;
                if (edges.Count >= CodeAtlasIndexer.MaximumEdges)
                {
                    Problem("EDGE_LIMIT", head.Path);
                    continue;
                }
                edges.Add(key, new AtlasEdge(head.Id, to,
                    relation.Kind, head.Path, head.Line,
                    "ExplicitJavaTypeClause"));
            }
        }

        var otherLanguages = source.Any(f =>
            indexedFiles.ContainsKey(f.Path) &&
            !f.Path.EndsWith(".java", StringComparison.OrdinalIgnoreCase) &&
            (f.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ||
             f.Path.EndsWith(".ts", StringComparison.OrdinalIgnoreCase) ||
             f.Path.EndsWith(".tsx", StringComparison.OrdinalIgnoreCase) ||
             f.Path.EndsWith(".js", StringComparison.OrdinalIgnoreCase) ||
             f.Path.EndsWith(".jsx", StringComparison.OrdinalIgnoreCase) ||
             f.Path.EndsWith(".py", StringComparison.OrdinalIgnoreCase)));
        var coverage = partial ? "PARTIAL_JAVA_STRUCTURE" :
            "JAVA_STRUCTURE_ONLY";
        if (otherLanguages)
            coverage = graph.Coverage + "+" + coverage;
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
