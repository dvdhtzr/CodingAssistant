using CodingAssistant.Application.Jobs;
using CodingAssistant.Domain.Primitives;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

/// <summary>Which interrupted jobs an owner may run again. Work with one approved attempt never repeats its inference.</summary>
public sealed class JobResumeRuleTests(TestHost host) : IClassFixture<TestHost>
{
    [Theory]
    [InlineData("engineering.repair", "{}", false)]
    [InlineData("engineering.run", """{"projectId":"p","runId":"r"}""", true)]
    [InlineData("engineering.run", """{"projectId":"p","runId":"r","boundedAdmissionSha256":"a"}""", false)]
    [InlineData("engineering.run", """{"projectId":"p","runId":"r","knowledgeGrant":{}}""", false)]
    [InlineData("engineering.run", """{"projectId":"p","runId":"r","coordinationAdmissionSha256":"a"}""", false)]
    [InlineData("review.lead", "{}", true)]
    [InlineData("review.lead", """{"knowledgeGrant":{}}""", false)]
    [InlineData("review.lead", """{"coordinationOrigin":{}}""", false)]
    [InlineData("review.qa", "{}", true)]
    [InlineData("review.qa", """{"knowledgeGrant":{}}""", false)]
    [InlineData("review.qa", """{"coordinationOrigin":{}}""", false)]
    [InlineData("engineering.recheck", "{}", true)]
    public void The_handler_decides_from_the_jobs_own_payload(string kind, string payload, bool expected)
    {
        var handler = host.Services.GetServices<IJobHandler>().Single(h => h.Kind == kind);

        Assert.Equal(expected, handler.MayResume(new JobContext(JobId.New(), kind, ProjectId.New(), 1, payload, null)));
    }

    [Fact]
    public void Only_these_kinds_always_have_a_single_attempt()
    {
        var refused = host.Services.GetServices<IJobHandler>()
            .Where(h => h.Kind is not "engineering.run")
            .Where(h => !h.MayResume(new JobContext(JobId.New(), h.Kind, ProjectId.New(), 1, "{}", null)))
            .Select(h => h.Kind).Order(StringComparer.Ordinal);

        Assert.Equal(["atlas.guide", "coordination.planning", "coordination.repair-proposal", "engineering.repair",
            "project-change.propose", "project-review.report", "repository.clean-up", "repository.run",
            "web-tests.propose", "web-tests.run"], refused);
    }
}
