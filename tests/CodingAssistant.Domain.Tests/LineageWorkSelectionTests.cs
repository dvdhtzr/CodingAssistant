using CodingAssistant.Domain.Collaboration;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Domain.Tests;

public sealed partial class DelegatedRepairGrantTests
{
    [Fact]
    public void Serial_work_selection_partitions_assignments_and_keeps_all_other_concerns_open()
    {
        var scope = LineageScope(8);
        scope = scope with { Root = scope.Root with { AllowedPaths = ["index.html", "app.js"] } };
        var a = Concern("a");
        var b = Concern("b", "app.js");
        var proposal = HexId.New();
        var fresh = new LineageWorkConcern[] { new(b, proposal, "b-task"), new(a, proposal, "a-task") };
        var selection = Assert.IsType<LineageWorkSelection>(LineageWorkSelection.Select(scope, [a, b], fresh, ["index.html", "app.js"]));
        Assert.Equal(proposal, selection.ProposalId);
        Assert.Equal("a-task", selection.WorkItemId);
        Assert.Equal(["index.html"], selection.Paths);
        Assert.Empty(selection.AdditionalConcerns);
        var reversed = Assert.IsType<LineageWorkSelection>(LineageWorkSelection.Select(scope, [b, a], fresh.Reverse().ToArray(), ["app.js", "index.html"]));
        Assert.Equal(selection.ProposalId, reversed.ProposalId);
        Assert.Equal(selection.WorkItemId, reversed.WorkItemId);
        Assert.Equal(selection.Paths, reversed.Paths);
        Assert.Equal(selection.AdditionalConcerns, reversed.AdditionalConcerns);
    }

    [Fact]
    public void Additional_grounded_concerns_require_explicit_digest_bound_opt_in_and_do_not_expand_paths()
    {
        var scope = LineageScope(8);
        var optedIn = scope with { AllowInScopeAdditionalConcerns = true };
        Assert.NotEqual(scope.Digest(), optedIn.Digest());
        Assert.Throws<DomainException>(() => optedIn.RequireApproval(scope.Digest(), "AUTHORIZE LINEAGE REPAIR " + scope.Digest()));
        var a = Concern("a");
        var b = Concern("b");
        var lead = HexId.New();
        var qa = HexId.New();
        var fresh = new LineageWorkConcern[] { new(a, lead, "notes-page"), new(b, qa, "notes-page") };
        Assert.Null(LineageWorkSelection.Select(scope, [a], fresh, ["index.html"]));
        var selected = Assert.IsType<LineageWorkSelection>(LineageWorkSelection.Select(optedIn, [a], fresh, ["index.html"]));
        Assert.Equal(lead, selected.ProposalId);
        Assert.Equal(b, Assert.Single(selected.AdditionalConcerns));
        Assert.Null(LineageWorkSelection.Select(optedIn, [a], [fresh[1]], ["index.html"]));
        Assert.Null(LineageWorkSelection.Select(optedIn, [a], [fresh[0], new(Concern("outside", "app.js"), qa, "notes-page")],
            ["index.html", "app.js"]));
        Assert.Null(LineageWorkSelection.Select(optedIn, [a], [fresh[0], fresh[0]], ["index.html"]));
    }
}
