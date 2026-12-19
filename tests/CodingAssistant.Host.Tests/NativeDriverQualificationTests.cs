using System.Text.Json;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;
using CodingAssistant.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.Host.Tests;

public sealed class NativeDriverQualificationTests
{
    [Fact]
    public void Driver_receipt_wire_requires_exact_binding_and_never_authorizes()
    {
        var digest = new string('a', 64);
        var driver = new string('b', 64);
        var json = JsonSerializer.Serialize(new
        {
            status = "TRUSTED_FIXTURE_BINDING_INSPECTED",
            qualification = new
            {
                receiptSha256 = digest,
                recordedAtUtc = "2026-12-07T00:00:00Z",
                imageId = "sha256:" + digest,
                registryDigest = "mcr.microsoft.com/playwright@sha256:" + digest,
                seccompSha256 = digest,
                fixturePidLimit = 256,
                evaluatorSha256 = digest,
                driverSha256 = driver,
                guestSha256 = digest,
                hostProvenanceEstablished = false,
                runtimeQualified = false,
                executionEnabled = false,
            },
            executionEnabled = false,
            runtimeQualified = false,
            generatedArtifactVerified = false,
        });
        const string name = "windows-static-web-012345abcdef.json";
        var result = NativeDriverQualification.Parse(json, name, digest, digest, driver);
        Assert.Equal(new[] { "FreshIsolatedSession", "NewBrowserProcessSamePrivateProfile" }, result.HistoricallyQualifiedCapabilities);
        Assert.False(result.HostProvenanceEstablished);
        Assert.False(result.CoverageAuthorized);
        Assert.False(result.ExecutionEnabled);
        Assert.False(result.RuntimeQualified);
        Assert.False(result.ProductAccepted);
        foreach (var changed in new[]
        {
            json.Replace("TRUSTED_FIXTURE_BINDING_INSPECTED", "BLOCKED", StringComparison.Ordinal),
            json.Replace("\"hostProvenanceEstablished\":false", "\"hostProvenanceEstablished\":true", StringComparison.Ordinal),
            json.Replace("\"fixturePidLimit\":256", "\"fixturePidLimit\":512", StringComparison.Ordinal),
            json.Replace("\"runtimeQualified\":false", "\"runtimeQualified\":true", StringComparison.Ordinal),
            json.Replace("\"driverSha256\":", "\"unexpected\":", StringComparison.Ordinal),
            json.Replace("\"driverSha256\":", "\"guestSha256\":", StringComparison.Ordinal),
        })
        {
            Assert.Throws<DomainException>(() => NativeDriverQualification.Parse(changed, name, digest, digest, driver));
        }

        Assert.Throws<DomainException>(() => NativeDriverQualification.Parse(json, name, digest, digest, digest));
        Assert.Throws<DomainException>(() => NativeDriverQualification.Parse(json, name, digest, driver, driver));
        Assert.Throws<DomainException>(() => NativeDriverQualification.Parse(json, name, "invalid", digest, driver));
    }

    [Fact]
    public async Task Actual_driver_receipt_is_inspected_without_candidate_or_execution()
    {
        if (Environment.GetEnvironmentVariable("CA_V8_DRIVER_QUALIFICATION") != "1")
        {
            Assert.Skip("Explicit owner-local read-only driver qualification only.");
            return;
        }

        Assert.True(OperatingSystem.IsWindows());
        var token = TestContext.Current.CancellationToken;
        string Required(string key) => Environment.GetEnvironmentVariable(key) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing qualification input: " + key);
        var root = Required("CA_V8_REPO");
        string Hash(string file) => Sha256Hex.Of(File.ReadAllBytes(file)).Value;
        var pins = new NativeEvaluationBinderPins(root, Required("CA_V8_NODE"), Required("CA_V8_NODE_SHA256"),
            Required("CA_V8_DOCKER"), Required("CA_V8_DOCKER_SHA256"),
            EvaluationBinderPins.PilotFiles.ToDictionary(name => name, name => Hash(Path.Combine(root, name)), StringComparer.Ordinal),
            Required("CA_V8_RECEIPT_NAME"), Required("CA_V8_RECEIPT_SHA256"));
        using var host = new TestHost();
        var contexts = host.Services.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await contexts.CreateDbContextAsync(token);
        var result = await NativeDriverQualification.InspectAsync(context, pins, BehavioralAssertionProjector.EvaluatorSha256, token);
        Assert.Equal(pins.ReceiptSha256, result.RawReceiptSha256);
        Assert.Contains("NewBrowserProcessSamePrivateProfile", result.HistoricallyQualifiedCapabilities);
        Assert.False(result.HostProvenanceEstablished);
        Assert.False(result.CoverageAuthorized);
        Assert.False(result.ExecutionEnabled);
        Assert.False(result.RuntimeQualified);
        Assert.False(result.ProductAccepted);
        Assert.Empty(await context.NativePilotAdmissions.ToListAsync(token));
        Assert.Empty(await context.NativeDispatchObligations.ToListAsync(token));
        var report = Required("CA_V8_REPORT");
        await File.WriteAllTextAsync(report, JsonSerializer.Serialize(new
        {
            passed = true,
            commit = Required("CA_V8_COMMIT"),
            evidence = result,
        }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }), token);
    }
}
