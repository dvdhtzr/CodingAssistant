using CodingAssistant.Domain;
using CodingAssistant.Domain.Planning;

namespace CodingAssistant.Domain.Tests;

public sealed class TechnicalLeadReorganizationTests
{
    private static ImplementationWorkItem Task(string id, params string[] dependsOn) =>
        new(id, "Title " + id, "Description " + id, dependsOn, ["Criterion " + id]);

    private static WorkPlanGraph Approved() =>
        WorkPlanGraph.Initial(new("Approved summary.", [Task("t1"), Task("t2", "t1"), Task("t3")], ["Test strategy."], []));

    private const string ValidReply = """
        {"baseRevision":0,"rationale":"Run the independent task first and pause the dependent one.",
         "operations":[
           {"kind":"SetPriority","packageId":"t3","priority":1},
           {"kind":"AddOptionalDependency","packageId":"t3","dependsOnId":"t1"},
           {"kind":"Suspend","packageId":"t2"},
           {"kind":"NarrowScope","packageId":"t3","paths":["index.html"]}]}
        """;

    private static string Reply(string operations, string baseRevision = "0", string rationale = "Reorder the work.") =>
        "{\"baseRevision\":" + baseRevision + ",\"rationale\":\"" + rationale + "\",\"operations\":[" + operations + "]}";

    [Fact]
    public void Valid_reply_parses_into_the_four_allowed_operations_and_applies_as_one_revision()
    {
        var reorganization = TechnicalLeadReorganization.Parse(Approved(), ValidReply);

        Assert.Equal(0, reorganization.BaseRevision);
        Assert.Equal(4, reorganization.Operations.Count);
        Assert.IsType<SetPriority>(reorganization.Operations[0]);
        Assert.IsType<AddOptionalDependency>(reorganization.Operations[1]);
        Assert.IsType<Suspend>(reorganization.Operations[2]);
        Assert.IsType<NarrowScope>(reorganization.Operations[3]);
        Assert.Equal(1, reorganization.Apply(Approved()).Revision);
    }

    [Fact]
    public void Operation_kind_that_would_remove_a_mandatory_dependency_cannot_be_expressed()
    {
        var error = Assert.Throws<DomainException>(() => TechnicalLeadReorganization.Parse(Approved(),
            Reply("""{"kind":"RemoveMandatoryDependency","packageId":"t2","dependsOnId":"t1"}""")));

        Assert.Equal(ErrorCode.ModelOutputRejected.Code, error.Message);
    }

    [Fact]
    public void Operation_naming_an_unknown_package_is_rejected_as_model_output()
    {
        var error = Assert.Throws<DomainException>(() => TechnicalLeadReorganization.Parse(Approved(),
            Reply("""{"kind":"Suspend","packageId":"missing"}""")));

        Assert.Equal(ErrorCode.ModelOutputRejected.Code, error.Message);
    }

    [Fact]
    public void Truncated_reply_is_rejected_as_model_output()
    {
        var error = Assert.Throws<DomainException>(() => TechnicalLeadReorganization.Parse(Approved(),
            "{\"baseRevision\":0,\"rationale\":\"Cut off mid-operation\",\"operations\":[{\"kind\":\"Suspend\",\"packageId\":\"t2\""));

        Assert.Equal(ErrorCode.ModelOutputRejected.Code, error.Message);
    }

    [Fact]
    public void Reply_without_a_base_revision_is_rejected_as_model_output()
    {
        var error = Assert.Throws<DomainException>(() => TechnicalLeadReorganization.Parse(Approved(),
            """{"rationale":"No revision given.","operations":[{"kind":"Suspend","packageId":"t2"}]}"""));

        Assert.Equal(ErrorCode.ModelOutputRejected.Code, error.Message);
    }

    [Fact]
    public void Empty_operation_list_is_rejected_as_model_output()
    {
        var error = Assert.Throws<DomainException>(() => TechnicalLeadReorganization.Parse(Approved(), Reply("")));

        Assert.Equal(ErrorCode.ModelOutputRejected.Code, error.Message);
    }

    [Fact]
    public void Negative_priority_is_rejected_as_model_output()
    {
        var error = Assert.Throws<DomainException>(() => TechnicalLeadReorganization.Parse(Approved(),
            Reply("""{"kind":"SetPriority","packageId":"t3","priority":-1}""")));

        Assert.Equal(ErrorCode.ModelOutputRejected.Code, error.Message);
    }

    [Fact]
    public void Empty_narrowed_scope_is_rejected_as_model_output()
    {
        var error = Assert.Throws<DomainException>(() => TechnicalLeadReorganization.Parse(Approved(),
            Reply("""{"kind":"NarrowScope","packageId":"t3","paths":[]}""")));

        Assert.Equal(ErrorCode.ModelOutputRejected.Code, error.Message);
    }

    [Fact]
    public void Blank_rationale_is_rejected_as_model_output()
    {
        var error = Assert.Throws<DomainException>(() => TechnicalLeadReorganization.Parse(Approved(),
            Reply("""{"kind":"Suspend","packageId":"t2"}""", rationale: "   ")));

        Assert.Equal(ErrorCode.ModelOutputRejected.Code, error.Message);
    }

    [Fact]
    public void Eight_operations_are_accepted_and_nine_are_rejected()
    {
        var eight = string.Join(",", Enumerable.Repeat("""{"kind":"SetPriority","packageId":"t3","priority":2}""", 8));
        var nine = string.Join(",", Enumerable.Repeat("""{"kind":"SetPriority","packageId":"t3","priority":2}""", 9));

        Assert.Equal(8, TechnicalLeadReorganization.Parse(Approved(), Reply(eight)).Operations.Count);

        var error = Assert.Throws<DomainException>(() => TechnicalLeadReorganization.Parse(Approved(), Reply(nine)));
        Assert.Equal(ErrorCode.ModelOutputRejected.Code, error.Message);
    }
}
