using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Tests;

public sealed class EngineerProtocolAdmissionTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly EngineerProtocolQualification Approved = new("qwen2.5-coder:14b", Sha256Hex.Of("digest").Value,
        "0.99.0", true, true, EngineerProtocolQualification.CurrentContractRevision, Sha256Hex.Of("fixture only").Value);

    [Fact]
    public async Task Both_switches_off_preserve_legacy_without_catalog_or_version_probe()
    {
        var provider = new Provider();
        var admission = new EngineerProtocolAdmission(false, false, false, [], provider, provider);
        Assert.Null(await admission.SelectAsync(Approved.Model, Token));
        Assert.Equal(0, provider.Probes);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Exact_approved_mode_requires_current_tag_digest_and_server_version(bool streaming, bool native)
    {
        var provider = new Provider();
        var expected = Approved with { Streaming = streaming, NativeAtlas = native };
        var admission = new EngineerProtocolAdmission(streaming, native, true, [expected], provider, provider);
        Assert.Equal(expected, await admission.SelectAsync(expected.Model, Token));
        await Assert.ThrowsAsync<DomainException>(() => admission.SelectAsync("other:7b", Token));
        await Assert.ThrowsAsync<DomainException>(() => admission.RequireCurrentAsync(expected with { EvidenceSha256 = Sha256Hex.Of("different").Value }, Token));
        provider.Version = "0.99.1";
        await Assert.ThrowsAsync<DomainException>(() => admission.RequireCurrentAsync(expected, Token));
        provider.Version = expected.ServerVersion;
        provider.Digest = null;
        await Assert.ThrowsAsync<DomainException>(() => admission.RequireCurrentAsync(expected, Token));
    }

    [Fact]
    public async Task Missing_ambiguous_unsupported_or_wrong_combination_never_falls_back()
    {
        var provider = new Provider();
        foreach (var admission in new[]
        {
            new EngineerProtocolAdmission(true, true, true, [], provider, provider),
            new EngineerProtocolAdmission(true, true, true, [Approved, Approved], provider, provider),
            new EngineerProtocolAdmission(true, true, false, [Approved], provider, provider),
            new EngineerProtocolAdmission(true, false, true, [Approved], provider, provider),
        })
        {
            await Assert.ThrowsAsync<DomainException>(() => admission.SelectAsync(Approved.Model, Token));
        }

        Assert.Equal(0, provider.Probes);
    }

    private sealed class Provider : IModelCatalog, ILocalOllamaVersion
    {
        internal int Probes { get; private set; }
        internal string? Digest { get; set; } = Approved.ModelDigest;
        internal string? Version { get; set; } = Approved.ServerVersion;

        public Task<IReadOnlyList<string>> ListAsync(CancellationToken cancellation) =>
            throw new InvalidOperationException("No model routing or enumeration is needed.");

        public Task<string?> DigestAsync(string model, CancellationToken cancellation)
        {
            Probes++;
            return Task.FromResult(Digest);
        }

        public Task<string?> ReadAsync(CancellationToken cancellation)
        {
            Probes++;
            return Task.FromResult(Version);
        }
    }
}
