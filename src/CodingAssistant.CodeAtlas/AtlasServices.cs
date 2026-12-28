using System.IO.Compression;
using System.Text;
using System.Text.Json;
using CodingAssistant.Application.Atlas;
using CodingAssistant.Application.Engineering;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Engineering;
using Microsoft.Extensions.DependencyInjection;

namespace CodingAssistant.CodeAtlas;

/// <summary>The v1 <c>AgentAtlasInspectionGateway</c> behind the Application contract.</summary>
public sealed class AtlasInspector : IAtlasInspector, INativeAtlasInspector
{
    public int MaximumPerTask => AgentAtlasInspectionGateway.MaximumRequestsPerTask;

    public bool IsRequest(string text)
    {
        try
        {
            return AgentAtlasInspectionGateway.TryParseRequest(text, out _);
        }
        catch (Domain.DomainException)
        {
            return true; // A malformed request is still a request; TryInspect reports it.
        }
    }

    public AtlasInspectionReply? TryInspect(string text, string planSha256, IReadOnlyList<EngineeringSourceFile> files)
    {
        if (!AgentAtlasInspectionGateway.TryParseRequest(text, out var request))
        {
            return null;
        }

        return Inspect(request!.Name, request.Argument, planSha256, files, CancellationToken.None);
    }

    public AtlasInspectionReply Inspect(string operation, string argument, string planSha256,
        IReadOnlyList<EngineeringSourceFile> files, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var result = AgentAtlasInspectionGateway.Execute(planSha256, files, new AtlasInspectionRequest(operation, argument));
        cancellation.ThrowIfCancellationRequested();
        return new AtlasInspectionReply(new AtlasInspection(result.Name, result.SourceRevision, result.ResultCount),
            JsonSerializer.Serialize(result));
    }
}

/// <summary>Builds an imported commit's graph (v1 <c>ImportAsync</c> parse and index steps).</summary>
public sealed class AtlasImportBuilder : IAtlasImportBuilder
{
    /// <summary>
    /// Files already in hand, packed into an archive in memory and then read by the one archive parser.
    /// Going through the parser rather than around it is the point: a pinned snapshot gets the same
    /// path, entry, size and encoding rules a downloaded one does, and the same index.
    /// </summary>
    public AtlasImportBuild BuildPinned(string importId, IReadOnlyList<(string Path, string Content)> files, string label)
    {
        ArgumentNullException.ThrowIfNull(files);
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                using var writer = new StreamWriter(zip.CreateEntry("pinned/" + path).Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }

        return Build(importId, stream.ToArray(), label);
    }

    public AtlasImportBuild Build(string importId, byte[] archive, string label)
    {
        var parsed = CodeAtlasRepositoryArchive.Parse(archive);
        var graph = CodeAtlasIndexer.Index(importId, parsed.Files, label);
        if (parsed.Diagnostics.Count > 0)
        {
            graph = graph with
            {
                Coverage = "PARTIAL_SOURCE:" + graph.Coverage,
                Diagnostics = [.. graph.Diagnostics, .. parsed.Diagnostics],
            };
        }

        return new AtlasImportBuild([.. parsed.Files.Select(f => (f.Path, f.Sha256, f.Content))], graph.SourceRevision,
            graph.Coverage, parsed.ExcludedFiles, JsonSerializer.Serialize(graph));
    }
}

public static class AtlasServices
{
    /// <summary>Same bounded saved-source gateway, exposed to the separately admitted initial engineer.</summary>
    public static IServiceCollection AddInitialEngineerNativeAtlas(this IServiceCollection services)
    {
        services.AddSingleton<INativeAtlasInspector>(provider =>
            (INativeAtlasInspector)provider.GetRequiredService<IAtlasInspector>());
        return services;
    }

    /// <summary>Registers the atlas ledger and the read-only inspector.</summary>
    public static IServiceCollection AddCodeAtlas(this IServiceCollection services)
    {
        services.AddSingleton<IAtlasLedger, AtlasLedger>();
        services.AddSingleton<IAtlasInspector, AtlasInspector>();
        services.AddSingleton<IAtlasImportBuilder, AtlasImportBuilder>();
        services.AddSingleton<ISourceSmokeScopeInspector, SourceSmokeScopeInspector>();
        services.AddSingleton<IBehavioralContractInspector, BehavioralContractInspector>();
        services.AddSingleton<IBehavioralAssertionProjector, BehavioralAssertionProjector>();
        services.AddSingleton<INativeEvaluationPlanning, NativeEvaluationPlanning>();
        services.AddSingleton<INativeEvaluationInspector, NativeEvaluationInspector>();
        return services;
    }
}
