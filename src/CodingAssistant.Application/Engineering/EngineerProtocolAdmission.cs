using CodingAssistant.Application.Inference;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Engineering;

namespace CodingAssistant.Application.Engineering;

/// <summary>Fixed loopback provider version observation. No model installation or routing.</summary>
public interface ILocalOllamaVersion
{
    Task<string?> ReadAsync(CancellationToken cancellation);
}

/// <summary>Host-selected mode, never model-selected. Null only when both switches are off.</summary>
public interface IEngineerProtocolAdmission
{
    Task<EngineerProtocolQualification?> SelectAsync(string model, CancellationToken cancellation);

    Task RequireCurrentAsync(EngineerProtocolQualification qualification, CancellationToken cancellation);
}

/// <summary>Immutable owner-controlled activation and separately approved evidence inventory.
/// Until the complete AO3 path is qualified, Host production composition must not supply approved evidence.</summary>
public sealed class EngineerProtocolAdmission : IEngineerProtocolAdmission
{
    private readonly bool _streaming;
    private readonly bool _nativeAtlas;
    private readonly bool _supportedPlatform;
    private readonly EngineerProtocolQualification[] _approved;
    private readonly IModelCatalog _models;
    private readonly ILocalOllamaVersion _version;

    public EngineerProtocolAdmission(bool streaming, bool nativeAtlas, bool supportedPlatform,
        IReadOnlyList<EngineerProtocolQualification> approved, IModelCatalog models, ILocalOllamaVersion version)
    {
        _streaming = streaming;
        _nativeAtlas = nativeAtlas;
        _supportedPlatform = supportedPlatform;
        _approved = [.. approved];
        _models = models;
        _version = version;
    }

    public async Task<EngineerProtocolQualification?> SelectAsync(string model, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        if (!_streaming && !_nativeAtlas)
        {
            return null; // Exact legacy path, no new provider probes.
        }

        var candidates = _approved.Where(item => item.Model == model && item.Streaming == _streaming &&
            item.NativeAtlas == _nativeAtlas).ToArray();
        if (!_supportedPlatform || candidates.Length != 1)
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        await RequireCurrentAsync(candidates[0], cancellation);
        return candidates[0];
    }

    public async Task RequireCurrentAsync(EngineerProtocolQualification qualification, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        qualification.Validate();
        if (!_supportedPlatform || qualification.Streaming != _streaming || qualification.NativeAtlas != _nativeAtlas ||
            _approved.Count(item => item.Model == qualification.Model && item.Streaming == _streaming &&
                item.NativeAtlas == _nativeAtlas) != 1 || !_approved.Contains(qualification))
        {
            throw new DomainException(ErrorCode.InvalidState);
        }

        if (await _models.DigestAsync(qualification.Model, cancellation) != qualification.ModelDigest ||
            await _version.ReadAsync(cancellation) != qualification.ServerVersion)
        {
            throw new DomainException(ErrorCode.LocalModelUnavailable);
        }

        cancellation.ThrowIfCancellationRequested();
    }
}

/// <summary>Only the initial engineering job handler may select the admitted alternative path.</summary>
public interface IQualifiedInitialEngineer
{
    Task<EngineeringResult> ImplementAsync(SoftwareEngineerRequest request, EngineerProtocolQualification qualification,
        CancellationToken cancellation);
}
