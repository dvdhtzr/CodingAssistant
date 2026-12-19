using CodingAssistant.Domain;
using CodingAssistant.Domain.Planning;

namespace CodingAssistant.Domain.Tests;

public sealed class WorkPlanGraphTests
{
    private static ImplementationWorkItem Task(string id, params string[] dependsOn) =>
        new(id, "Title " + id, "Description " + id, dependsOn, ["Criterion " + id]);

    private static ImplementationOutline Outline(params ImplementationWorkItem[] tasks) =>
        new("Approved summary.", tasks, ["Test strategy."], []);

    private static WorkPlanGraph Approved() =>
        WorkPlanGraph.Initial(Outline(Task("t1"), Task("t2", "t1"), Task("t3")));

    [Fact]
    public void Initial_graph_is_revision_zero_and_carries_the_approved_dependencies_as_mandatory()
    {
        var graph = Approved();

        Assert.Equal(0, graph.Revision);
        Assert.Equal(["t1"], graph.Package("t2").MandatoryDependencies);
        Assert.Empty(graph.Package("t1").MandatoryDependencies);
    }

    [Fact]
    public void Valid_reorganization_appends_one_revision_with_priority_optional_dependency_and_suspension()
    {
        var graph = Approved().Reorganize(
            [new SetPriority("t3", 1), new AddOptionalDependency("t3", "t1"), new Suspend("t2")], baseRevision: 0);

        Assert.Equal(1, graph.Revision);
        Assert.Equal(1, graph.Package("t3").Priority);
        Assert.Equal(["t1"], graph.Package("t3").OptionalDependencies);
        Assert.True(graph.Package("t2").Suspended);
    }

    [Fact]
    public void Mandatory_dependencies_survive_every_reorganization()
    {
        var graph = Approved().Reorganize([new Suspend("t2"), new SetPriority("t2", 5)], baseRevision: 0);

        Assert.Equal(["t1"], graph.Package("t2").MandatoryDependencies);
    }

    [Fact]
    public void Optional_dependency_that_forms_a_cycle_is_refused_and_changes_nothing()
    {
        var error = Assert.Throws<DomainException>(() =>
            Approved().Reorganize([new AddOptionalDependency("t1", "t2")], baseRevision: 0));

        Assert.Equal(ErrorCode.InvalidInput.Code, error.Message);
    }

    [Fact]
    public void Self_dependency_is_refused()
    {
        var error = Assert.Throws<DomainException>(() =>
            Approved().Reorganize([new AddOptionalDependency("t1", "t1")], baseRevision: 0));

        Assert.Equal(ErrorCode.InvalidInput.Code, error.Message);
    }

    [Fact]
    public void Duplicate_optional_dependency_is_refused()
    {
        var error = Assert.Throws<DomainException>(() =>
            Approved().Reorganize([new AddOptionalDependency("t3", "t1"), new AddOptionalDependency("t3", "t1")],
                baseRevision: 0));

        Assert.Equal(ErrorCode.InvalidInput.Code, error.Message);
    }

    [Theory]
    [InlineData("../escape.html")]
    [InlineData("/absolute.html")]
    [InlineData(".hidden.html")]
    [InlineData("node_modules/a.html")]
    [InlineData("a.exe")]
    [InlineData("a/b/c/d/e.html")]
    public void Narrow_scope_refuses_unsafe_paths(string path)
    {
        var error = Assert.Throws<DomainException>(() =>
            Approved().Reorganize([new NarrowScope("t3", [path])], baseRevision: 0));

        Assert.Equal(ErrorCode.InvalidInput.Code, error.Message);
    }

    [Fact]
    public void Widening_a_narrowed_scope_is_refused()
    {
        var narrowed = Approved().Reorganize([new NarrowScope("t3", ["a.html", "b.html"])], baseRevision: 0);

        var error = Assert.Throws<DomainException>(() =>
            narrowed.Reorganize([new NarrowScope("t3", ["a.html", "b.html", "c.html"])], baseRevision: 1));

        Assert.Equal(ErrorCode.InvalidInput.Code, error.Message);
    }

    [Fact]
    public void Completed_package_cannot_be_reprioritized()
    {
        var completed = Approved().MarkCompleted("t1");

        var error = Assert.Throws<DomainException>(() =>
            completed.Reorganize([new SetPriority("t1", 9)], baseRevision: completed.Revision));

        Assert.Equal(ErrorCode.InvalidState.Code, error.Message);
    }

    [Fact]
    public void Reorganization_on_a_stale_base_revision_is_refused()
    {
        var advanced = Approved().Reorganize([new SetPriority("t3", 1)], baseRevision: 0);

        var error = Assert.Throws<DomainException>(() =>
            advanced.Reorganize([new SetPriority("t3", 2)], baseRevision: 0));

        Assert.Equal(ErrorCode.StaleRevision.Code, error.Message);
    }

    [Fact]
    public void Operation_naming_an_unknown_package_is_refused()
    {
        var error = Assert.Throws<DomainException>(() =>
            Approved().Reorganize([new SetPriority("missing", 1)], baseRevision: 0));

        Assert.Equal(ErrorCode.InvalidInput.Code, error.Message);
    }

    [Fact]
    public void Completed_package_cannot_be_rescoped()
    {
        var completed = Approved().MarkCompleted("t1");

        var error = Assert.Throws<DomainException>(() =>
            completed.Reorganize([new NarrowScope("t1", ["index.html"])], baseRevision: completed.Revision));

        Assert.Equal(ErrorCode.InvalidState.Code, error.Message);
    }

    [Fact]
    public void Dependency_count_is_bounded_at_seven_per_package()
    {
        var independent = new[] { "t1", "t2", "t3", "t4", "t5", "t6", "t7", "t8" }.Select(id => Task(id)).ToArray();
        var graph = WorkPlanGraph.Initial(Outline([.. independent, Task("t9", "t1", "t2", "t3", "t4", "t5", "t6")]));

        var seventh = graph.Reorganize([new AddOptionalDependency("t9", "t7")], baseRevision: graph.Revision);
        Assert.Equal(7, seventh.Package("t9").Dependencies.Count());

        var error = Assert.Throws<DomainException>(() =>
            seventh.Reorganize([new AddOptionalDependency("t9", "t8")], baseRevision: seventh.Revision));

        Assert.Equal(ErrorCode.InvalidInput.Code, error.Message);
        Assert.Equal(7, seventh.Package("t9").Dependencies.Count());
    }

}
