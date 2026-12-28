using System.Net;

namespace CodingAssistant.Host.Tests;

public sealed class KnowledgeEvaluationPairPlanEndpointTests
{
    [Fact]
    public async Task Pair_plan_lifecycle_is_owner_authenticated_and_has_no_trial_route()
    {
        using var host = TestHost.Open(knowledgeEnabled: true);
        using var anonymous = host.CreateClient();
        using var owner = host.CreateAuthenticatedClient();
        var planId = new string('a', 32);
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(HttpStatusCode.Unauthorized,
            (await anonymous.GetAsync("/api/knowledge/evaluation-plans/" + planId, token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.GetAsync("/api/knowledge/evaluation-plans/" + planId, token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.GetAsync("/api/knowledge/evaluation-plans/" + planId + "/readiness", token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await owner.PostAsync("/api/knowledge/evaluation-plans/" + planId + "/run", null, token)).StatusCode);
    }
}
