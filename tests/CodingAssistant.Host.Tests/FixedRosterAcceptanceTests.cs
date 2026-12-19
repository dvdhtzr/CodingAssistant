using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Agents;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class FixedRosterAcceptanceTests
{
    [Fact]
    public async Task Production_roster_ignores_project_selection_and_fails_closed_for_missing_models()
    {
        var token = TestContext.Current.CancellationToken;
        using var host = TestHost.Open(qualificationServices: services => services.AddSingleton(new ModelDefaults()));
        var project = await host.SeedProjectAsync();
        using var client = host.CreateAuthenticatedClient();
        var url = $"/api/projects/{project.Id}/agent-models";
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ProductOwner"] = "qwen3.5:9b",
            ["SolutionArchitect"] = "qwen3.5:9b",
            ["TechnicalLead"] = "qwen3.5:9b",
            ["LeadSoftwareEngineer"] = "qwen3.5:9b",
            ["SoftwareEngineer"] = "qwen2.5-coder:14b",
            ["QaEngineer"] = "qwen3.6:35b-a3b",
        };
        // Historical rows are retained but cannot override the current roster.
        var choices = host.Services.GetRequiredService<IRoleModelStore>();
        await choices.SetAsync(CodingAssistant.Domain.Inference.AgentRoleModel.Choose(project.Id,
            AgentRole.SoftwareEngineer, "small:3b", DateTimeOffset.UtcNow), token);
        var result = await client.GetFromJsonAsync<JsonElement>(url, token);
        var agents = result.GetProperty("agents").EnumerateArray().ToArray();
        Assert.Equal(6, agents.Length);
        Assert.All(agents, row =>
        {
            Assert.Equal(expected[row.GetProperty("role").GetString()!], row.GetProperty("model").GetString());
            Assert.False(row.GetProperty("overridden").GetBoolean());
        });
        using var rejected = await client.PutAsJsonAsync(url + "/SoftwareEngineer", new { model = "small:3b" }, token);
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        var models = host.Services.GetRequiredService<RoleModelService>();
        Assert.Equal("qwen2.5-coder:14b", await models.InstalledAsync(project.Id, AgentRole.SoftwareEngineer, token));
        var missing = await Assert.ThrowsAsync<DomainException>(() => models.InstalledAsync(project.Id, AgentRole.QaEngineer, token));
        Assert.Equal(ErrorCode.ModelNotInstalled, missing.Error);
        Assert.Single(await choices.ListAsync(project.Id, token));
        using var interview = await client.PostAsJsonAsync($"/api/projects/{project.Id}/interview/turns",
            new { expectedSequence = 0, model = "small:3b" }, token);
        Assert.Equal(HttpStatusCode.Conflict, interview.StatusCode);
    }
}
