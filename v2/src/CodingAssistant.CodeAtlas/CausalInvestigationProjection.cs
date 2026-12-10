using System.Text.RegularExpressions;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Review;

namespace CodingAssistant.CodeAtlas;

public sealed record CausalObservation(string Kind, string CriterionId, string Subject,
    IReadOnlyList<string> EvidenceIds)
{
    public string Digest() => CanonicalJson.Hash(this).Value;
}

// These are conservative investigation candidates, not a JavaScript runtime,
// not a proof of global reachability, and never a repair admission.
public static class CausalInvestigationProjection
{
    public static IReadOnlyList<CausalObservation> Project(InvestigationEvidenceContext context,
        CausalEvidenceCatalog catalog, BehavioralAssertionProjection assertions)
    {
        if (context.Digest() != catalog.ContextSha256)
        {
            throw new DomainException(ErrorCode.SourceChanged);
        }

        var refs = catalog.References.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var facts = catalog.Facts;
        var result = new List<CausalObservation>();
        string PathOf(CausalSourceFact f) => refs[f.ReferenceId].Path;
        CausalSourceFact[] InFile(CausalSourceFact f) => facts.Where(x => PathOf(x) == PathOf(f)).ToArray();
        void Add(string kind, string criterion, string subject, IEnumerable<CausalSourceFact> evidence)
        {
            var ids = evidence.Select(f => f.ReferenceId).Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal).ToArray();
            if (ids.Length > 0)
            {
                result.Add(new(kind, criterion, subject, ids));
            }
        }

        // Positive cross-file counterevidence requires a literal script link.
        // An absent declaration in this projection never proves a missing DOM node.
        foreach (var lookup in facts.Where(f => f.Kind == "DomIdLookup"))
        {
            foreach (var link in facts.Where(f => f.Kind == "Atlas:MarkupReferences" &&
                f.Subject == PathOf(lookup) && f.Value == "LiteralMarkupReference"))
            {
                foreach (var declaration in facts.Where(f => f.Kind == "MarkupIdDeclaration" &&
                    f.Subject == lookup.Subject && PathOf(f) == PathOf(link)))
                {
                    Add("LiteralDomIdCounterevidence", "", lookup.Subject, [lookup, link, declaration]);
                }
            }
        }

        foreach (var criterion in context.FailedCriteria)
        {
            var test = assertions.Cases.SingleOrDefault(c => c.Name == criterion.CaseName)
                ?? throw new DomainException(ErrorCode.EvaluationContractNotCurrent);
            var steps = test.Steps.Select(s => s.Operation).ToArray();
            var candidates = new List<(int Step, CausalSourceFact Dispatch)>();
            for (var i = 0; i < steps.Length; i++)
            {
                var step = steps[i];
                if (step.Kind is not ("ClickExactButton" or "KeyboardPress"))
                {
                    continue;
                }

                var click = step.Kind == "ClickExactButton";
                var forwardingKind = click ? "ClickTextForwarding" : "KeyboardKeyForwarding";
                foreach (var forwarding in facts.Where(f => f.Kind == forwardingKind + "Syntax"))
                {
                    var same = InFile(forwarding);
                    var handler = same.Where(f => f.Kind == "NamedFunction" && f.Subject == forwarding.Subject).ToArray();
                    var value = same.Where(f => f.Kind == forwardingKind + "ValueSyntax" &&
                        f.Subject == forwarding.Subject && f.Value == forwarding.Value &&
                        f.TokenOrder == forwarding.TokenOrder + (click ? 17 : 11)).ToArray();
                    var call = same.Where(f => f.Kind == forwardingKind + "CallSyntax" &&
                        f.Subject == forwarding.Subject && f.Value == forwarding.Value &&
                        f.TokenOrder == forwarding.TokenOrder + (click ? 24 : 18)).ToArray();
                    if (handler.Length != 1 || value.Length != 1 || call.Length != 1)
                    {
                        continue;
                    }

                    var route = new[] { forwarding, value[0], call[0], handler[0] };
                    var branches = same.Where(f => f.Kind == "DispatchLiteralCandidate" &&
                        f.Scope == forwarding.Subject && f.Subject == step.Value).ToArray();
                    if (!click)
                    {
                        Add("RequirementKeyboardForwardingTrace", criterion.CriterionId, step.Value,
                            route.Concat(branches));
                        continue;
                    }

                    // This narrow adapter follows the exact button collection,
                    // not arbitrary selectors or accessible-name resolution.
                    var collection = same.Where(f => f.Kind == "DeclarationWrite" && f.Subject == forwarding.Value &&
                        f.Scope == forwarding.Scope && f.TokenOrder < forwarding.TokenOrder &&
                        f.Value is "document.querySelectorAll('button')" or "document.querySelectorAll(\"button\")").ToArray();
                    if (collection.Length != 1)
                    {
                        continue;
                    }

                    foreach (var link in facts.Where(f => f.Kind == "Atlas:MarkupReferences" &&
                        f.Subject == PathOf(forwarding) && f.Value == "LiteralMarkupReference"))
                    {
                        foreach (var button in facts.Where(f => f.Kind == "MarkupButtonDirectText" &&
                            f.Subject == step.Value && PathOf(f) == PathOf(link)))
                        {
                            var label = facts.Where(f => f.Kind == "MarkupAccessibleLabel" &&
                                f.Subject == step.Value && PathOf(f) == PathOf(button) &&
                                f.TokenOrder == button.TokenOrder).ToArray();
                            if (label.Length == 1)
                            {
                                Add("RequirementClickForwardingTrace", criterion.CriterionId, step.Value,
                                    route.Concat(collection).Concat(branches).Concat(new[] { link, button, label[0] }));
                            }
                        }
                    }
                }

                foreach (var dispatch in facts.Where(f => f.Kind == "DispatchLiteralCandidate" &&
                    f.Subject == step.Value))
                {
                    var same = InFile(dispatch);
                    var target = same.Where(f => f.Kind == "NamedFunction" && f.Subject == dispatch.Value).ToArray();
                    if (target.Length != 1)
                    {
                        continue;
                    }

                    // A literal branch is not yet a complete event-to-handler path.
                    // Include possible wiring and markup evidence rather than guessing.
                    var wiring = same.Where(f => f.Kind is "EventBinding" or "DomCollectionLookup" ||
                        (f.Kind == "NamedCallSyntax" && f.Subject == dispatch.Scope)).ToArray();
                    var markup = facts.Where(f => f.Kind == "MarkupAccessibleLabel" &&
                        f.Subject == step.Value && facts.Any(link => link.Kind == "Atlas:MarkupReferences" &&
                            PathOf(link) == PathOf(f) && link.Subject == PathOf(dispatch))).ToArray();
                    Add("RequirementDispatchCandidate", criterion.CriterionId, step.Value,
                        new[] { dispatch, target[0] }.Concat(wiring).Concat(markup));
                    candidates.Add((i, dispatch));

                    foreach (var guard in same.Where(f => f.Kind == "ReturnGuardSyntax" &&
                        f.Scope == dispatch.Value && f.Depth == 0))
                    {
                        foreach (Match match in Regex.Matches(guard.Subject, @"\b([A-Za-z_$][A-Za-z0-9_$]*)===(?:''|"""")",
                            RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
                        {
                            var name = match.Groups[1].Value;
                            var writes = same.Where(f => f.Subject == name && f.Kind is
                                "DeclarationWrite" or "IdentifierWriteSyntax" or "CompoundWriteSyntax").ToArray();
                            if (writes.Any(f => f.Kind == "DeclarationWrite") &&
                                writes.All(f => f.Kind != "CompoundWriteSyntax" && Empty(f.Value)))
                            {
                                Add("GuardWithOnlyEmptyDirectWritesObserved", criterion.CriterionId, name,
                                    new[] { dispatch, guard }.Concat(writes));
                                // A downstream call after this syntactic return
                                // guard is conditional on passing it. Never
                                // describe the later defect as already executed.
                                foreach (var later in same.Where(f => f.Kind == "NamedCallSyntax" &&
                                    f.Scope == guard.Scope && f.Depth == 0 && f.TokenOrder > guard.TokenOrder))
                                {
                                    foreach (var read in same.Where(f => f.Kind == "TemplateIdentifierReadSyntax" &&
                                        f.Scope == later.Subject && f.Subject == name))
                                    {
                                        Add("GuardPrecedesDownstreamReadCandidate", criterion.CriterionId, name,
                                            new[] { dispatch, guard, later, read }.Concat(writes));
                                    }
                                }

                                foreach (var @case in same.Where(f => f.Kind == "SwitchLiteralCaseSyntax" &&
                                    f.Scope == guard.Scope && f.Subject == name &&
                                    steps.Take(i).Any(s => s.Kind == "ClickExactButton" && s.Value == f.Value) &&
                                    !same.Any(d => d.Kind == "DispatchLiteralCandidate" &&
                                        d.Scope == dispatch.Scope && d.Subject == f.Value)))
                                {
                                    var fallback = same.Where(f => f.Kind == "CompoundWriteSyntax" &&
                                        f.Scope == dispatch.Scope && f.Depth == 0).ToArray();
                                    if (fallback.Length > 0)
                                    {
                                        Add("RequiredSwitchCaseWithoutLiteralTransitionObserved",
                                            criterion.CriterionId, name + ":" + @case.Value,
                                            new[] { dispatch, guard, @case }.Concat(writes).Concat(fallback));
                                    }
                                }
                            }
                        }
                    }

                    foreach (var call in same.Where(f => f.Kind == "NamedCallSyntax" &&
                        f.Scope == dispatch.Value && f.Depth == 0))
                    {
                        foreach (var read in same.Where(f => f.Kind == "TemplateIdentifierReadSyntax" &&
                            f.Scope == call.Subject))
                        {
                            var writes = same.Where(f => f.Kind == "IdentifierWriteSyntax" &&
                                f.Scope == call.Scope && f.Subject == read.Subject &&
                                f.TokenOrder < call.TokenOrder && f.Depth == 0).OrderBy(f => f.TokenOrder).ToArray();
                            if (writes.Length > 0 && Empty(writes[^1].Value))
                            {
                                Add("EmptyWriteBeforeCallAndTemplateRead", criterion.CriterionId, read.Subject,
                                    [dispatch, writes[^1], call, read]);
                            }
                        }
                    }
                }
            }

            // Only consecutive evaluator steps. This is a candidate state
            // transition conflict, not proof that the prior action succeeded.
            foreach (var (step, first) in candidates)
            {
                foreach (var (_, second) in candidates.Where(c => c.Step == step + 1 &&
                    PathOf(c.Dispatch) == PathOf(first)))
                {
                    var same = InFile(first);
                    foreach (var write in same.Where(f => f.Kind == "IdentifierWriteSyntax" &&
                        f.Scope == first.Value && f.Depth == 0 && f.Value == "-1"))
                    {
                        foreach (var guard in same.Where(f => f.Kind == "BranchPredicateSyntax" &&
                            f.Scope == second.Value && f.Depth == 0 &&
                            f.Subject == write.Subject + ">=0"))
                        {
                            Add("NegativeSentinelBeforeNonnegativeGuard", criterion.CriterionId, write.Subject,
                                [first, write, second, guard]);
                        }
                    }
                }
            }
        }

        return result.GroupBy(o => o.Digest(), StringComparer.Ordinal).Select(g => g.First())
            .OrderBy(o => o.Digest(), StringComparer.Ordinal).ToArray();
    }

    private static bool Empty(string value) => value is "''" or "\"\"";
}
