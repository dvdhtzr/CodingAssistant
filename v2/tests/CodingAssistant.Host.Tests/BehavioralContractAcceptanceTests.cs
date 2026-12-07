using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Application.Jobs;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Jobs;
using CodingAssistant.Domain.Planning;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed partial class VerificationScopeTests
{
    private static readonly ImplementationOutline CalculatorOutline = new("Implement the Calculation Journal.",
        [new ImplementationWorkItem("calculation", "Calculator", "Implement calculator and history.", [],
            ["Mouse and keyboard arithmetic produce the expected results, decimal addition is exact, backspace and division by zero recover, back recall and history recall work, and history survives reload and browser restart."])],
        ["Run the trusted Calculation Journal evaluator."], []);

    [Theory]
    [InlineData("Addressed", "Reviewed")]
    [InlineData("UnableToDetermine", "CoverageRefused")]
    public async Task Behavioral_review_requires_real_role_receipts_for_exact_evaluator_and_never_authorizes_execution(string verdict, string expected)
    {
        var (project, run, _) = await SeedAsync(outline: CalculatorOutline, sourceModel: "qwen3-coder:30b");
        using var client = host.CreateAuthenticatedClient();
        var source = await ReadSourceAsync(project, run);
        var scope = StaticWebVerificationScope.Preview(source);
        Assert.Equal("SCOPE_CANDIDATE", scope.Status);
        var request = new BehavioralReviewRequest(run, source.State.SourceFingerprint(), source.LineageSha256,
            [new BehavioralMapping("calculation:1", EvaluationCases)]);
        var url = $"/api/projects/{project}/behavioral-reviews";
        var original = host.Chat.BehavioralReviewReply;
        try
        {
            host.Chat.BehavioralReviewReply = JsonSerializer.Serialize(new
            {
                verdict,
                rationale = "The assessment considers the actual mapped evaluator checks against the approved criterion.",
            });
            using var incomplete = await client.PostAsJsonAsync(url, request with
            {
                Mappings = [new BehavioralMapping("calculation:1", EvaluationCases.Take(6).ToArray())],
            }, Token);
            Assert.Equal(HttpStatusCode.Conflict, incomplete.StatusCode);
            using var admitted = await client.PostAsJsonAsync(url, request, Token);
            admitted.EnsureSuccessStatusCode();
            var started = (await admitted.Content.ReadFromJsonAsync<BehavioralReviewView>(Token))!;
            var jobs = host.Services.GetRequiredService<JobRunner>();
            Assert.Equal(JobState.Succeeded, (await jobs.WaitAsync(JobId.Parse(started.Id), Token)
                .WaitAsync(TimeSpan.FromSeconds(30), Token)).State);
            var review = (await client.GetFromJsonAsync<BehavioralReviewView>(url + "/" + started.Id, Token))!;
            Assert.Equal(expected, review.State);
            Assert.True(review.Current);
            Assert.Equal("small:3b", review.Binding.Model);
            Assert.True(Sha256Hex.IsValid(review.Binding.EvaluatorSha256));
            var receipt = Assert.Single(review.Receipts);
            Assert.Equal("calculation:1", receipt.CriterionId);
            Assert.Equal(verdict, receipt.Verdict);
            Assert.False(review.ExecutionEnabled);
            Assert.False(review.RuntimeQualified);
            Assert.False(review.Verified);

            var store = host.Services.GetRequiredService<IBehavioralReviewStore>();
            if (expected == "Reviewed")
            {
                var contract = await store.RequireReviewedContractAsync(project, run, JobId.Parse(review.Id), Token);
                Assert.Equal(review.Binding.ContractSha256, contract.ContractSha256);
                var planning = host.Services.GetRequiredService<INativeEvaluationPlanning>();
                const string receiptName = "windows-static-web-aaaaaaaaaaaa.json";
                var binderInput = planning.Capture(source, contract, receiptName);
                Assert.Equal(binderInput, planning.Capture(source, contract, receiptName));
                using var payload = JsonDocument.Parse(binderInput.Payload);
                Assert.Equal("prepare-admission", Field(payload.RootElement, "operation"));
                Assert.Equal(receiptName, Field(payload.RootElement, "receiptName"));
                Assert.False(payload.RootElement.GetProperty("currentScope").GetProperty("executionEnabled").GetBoolean());
                Assert.Equal(contract.Contract.GetRawText(), payload.RootElement.GetProperty("reviewedContract").GetRawText());
                Assert.Throws<CodingAssistant.Domain.DomainException>(() =>
                    planning.Capture(source, contract with { RunId = HexId.New() }, receiptName));
                Assert.Throws<CodingAssistant.Domain.DomainException>(() =>
                    planning.Capture(source, contract with { ContractSha256 = new string('a', 64) }, receiptName));
            }
            else
            {
                await Assert.ThrowsAsync<CodingAssistant.Domain.DomainException>(() =>
                    store.RequireReviewedContractAsync(project, run, JobId.Parse(review.Id), Token));
            }

            _ = await RunLeadAsync(project, run, client);
            _ = await RunQaAsync(project, run, client);
            var delivery = await client.GetFromJsonAsync<JsonElement>(DeliveryUrl(project), Token);
            var blockers = delivery.GetProperty("blockers").EnumerateArray().Select(v => v.GetString()).ToArray();
            Assert.Equal(expected == "Reviewed" ? "AWAIT_QUALIFIED_VERIFICATION" : "SOURCE_GENERATED",
                Field(delivery.GetProperty("verification"), "stage"));
            Assert.Equal(expected != "Reviewed", blockers.Contains("BEHAVIORAL_CONTRACT_REVIEW_REQUIRED"));
            Assert.Contains("QUALIFIED_VERIFICATION_REQUIRED", blockers);
            Assert.Contains("PRODUCT_ACCEPTANCE_REQUIRED", blockers);
            Assert.False(delivery.GetProperty("deliveryAllowed").GetBoolean());
            Assert.False(delivery.GetProperty("productAccepted").GetBoolean());
            var preparation = delivery.GetProperty("acceptancePreparation");
            Assert.False(preparation.GetProperty("nativePlanRevalidated").GetBoolean());
            Assert.False(preparation.GetProperty("runtimeResultsAccepted").GetBoolean());
            Assert.False(preparation.GetProperty("productAcceptanceAvailable").GetBoolean());
            var other = await host.SeedProjectAsync();
            using var anonymous = host.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url + "/" + review.Id, Token)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(
                $"/api/projects/{other.Id}/behavioral-reviews/{review.Id}", Token)).StatusCode);
            using var incorrect = await client.PostAsJsonAsync(url + "/" + review.Id + "/revoke", new { confirmation = "REVOKE BEHAVIOR wrong" }, Token);
            Assert.Equal(HttpStatusCode.Conflict, incorrect.StatusCode);

            await using (var db = await host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContextAsync(Token))
            {
                await db.InferenceLeases.Where(l => l.Id == receipt.LeaseId).ExecuteDeleteAsync(Token);
            }

            var damaged = (await client.GetFromJsonAsync<BehavioralReviewView>(url + "/" + review.Id, Token))!;
            Assert.False(damaged.Current);
            Assert.Empty(damaged.Receipts);
            await Assert.ThrowsAsync<CodingAssistant.Domain.DomainException>(() =>
                store.RequireReviewedContractAsync(project, run, JobId.Parse(review.Id), Token));
            using var revoked = await client.PostAsJsonAsync(url + "/" + review.Id + "/revoke",
                new { confirmation = "REVOKE BEHAVIOR " + review.BindingSha256 }, Token);
            revoked.EnsureSuccessStatusCode();
            Assert.Equal("Revoked", (await revoked.Content.ReadFromJsonAsync<BehavioralReviewView>(Token))!.State);
            var after = await client.GetFromJsonAsync<JsonElement>(DeliveryUrl(project), Token);
            Assert.Contains("BEHAVIORAL_CONTRACT_REVIEW_REQUIRED", after.GetProperty("blockers").EnumerateArray().Select(v => v.GetString()));
            Assert.False(after.GetProperty("deliveryAllowed").GetBoolean());
        }
        finally
        {
            host.Chat.BehavioralReviewReply = original;
        }
    }
}
