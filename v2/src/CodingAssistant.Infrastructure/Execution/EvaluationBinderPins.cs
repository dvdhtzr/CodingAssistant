using System.Security.Cryptography;
using System.Text;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Infrastructure.Execution;

/// <summary>Read-only verification of owner-supplied pins. Not process attestation, enrollment or execution.</summary>
internal static class EvaluationBinderPins
{
    internal static IReadOnlyList<string> PlanningModules { get; } = Array.AsReadOnly(new[]
    {
        "calculation_journal_contract.mjs",
        "smoke_generated_zip.mjs",
        "static_web_evaluation_admission.mjs",
        "static_web_evaluation_candidate.mjs",
        "windows_aet8_trusted_guest.mjs",
        "windows_aet8_trusted_qualification.mjs",
        "windows_calculator_evaluator_guest.mjs",
        "windows_calculator_evaluator_qualification.mjs",
        "windows_chromium_sandbox_guest.mjs",
        "windows_chromium_sandbox_qualification.mjs",
        "windows_docker_guest.mjs",
        "windows_docker_qualification.mjs",
    });

    internal static IReadOnlyList<string> PilotFiles { get; } = Array.AsReadOnly(new[]
    {
        "tools/m4/calculation_journal_contract.mjs",
        "tools/m4/smoke_generated_zip.mjs",
        "tools/m4/generated_zip_smoke_guest.mjs",
        "tools/m4/static_web_evaluation_admission.mjs",
        "tools/m4/static_web_evaluation_candidate.mjs",
        "tools/m4/static_web_evaluation_host_bridge.mjs",
        "tools/m4/windows_aet8_trusted_guest.mjs",
        "tools/m4/windows_aet8_trusted_qualification.mjs",
        "tools/m4/windows_aet8_pipe_driver.mjs",
        "tools/m4/windows_calculator_evaluator_guest.mjs",
        "tools/m4/windows_calculator_evaluator_qualification.mjs",
        "tools/m4/windows_calculator_harness.js",
        "tools/m4/windows_chromium_sandbox_guest.mjs",
        "tools/m4/windows_chromium_sandbox_qualification.mjs",
        "tools/m4/windows_docker_guest.mjs",
        "tools/m4/windows_docker_qualification.mjs",
        "tools/m4/static_web_pilot_policy.mjs",
        "tools/m4/static_web_pilot_attempt_journal.mjs",
        "tools/m4/windows_pilot_lifecycle_qualification.mjs",
        "tools/m4/windows_candidate_fixture_qualification.mjs",
        "tools/m4/windows_candidate_fixture_guest.mjs",
        "tools/m4/static_web_candidate_assets.mjs",
        "tools/m4/static_web_candidate_server.mjs",
        "tools/m4/static_web_candidate_driver.mjs",
        "tools/m4/static_web_candidate_observations.mjs",
        "tools/m4/static_web_candidate_lifecycle.mjs",
        "tools/m4/static_web_pilot_browser_boundary.mjs",
        "tools/m4/static_web_candidate_payload.mjs",
        "tools/m4/static_web_candidate_transport.mjs",
        "tools/m4/static_web_candidate_transport_bridge.mjs",
        "tools/m4/static_web_candidate_build.mjs",
        "tools/m4/static_web_build_qualification.mjs",
        "tools/m4/windows_pinned_dispatch_qualification.mjs",
        "tools/m4/static_web_candidate_dispatch.mjs",
        "tools/m4/windows_job_recovery_control.mjs",
        "tools/m4/windows_pilot_interruption_qualification.mjs",
        "tools/m4/windows_pilot_browser_boundary_guest.mjs",
        "tools/m4/profiles/playwright-chromium-seccomp.json",
        "tools/m4/profiles/m47-fixed-chromium-chroot-seccomp.json",
        "src/CodingAssistant.Web/tests/browser/fixtures/calculation-journal/working.html",
        "src/CodingAssistant.Web/tests/browser/fixtures/calculation-journal/working.js",
        "src/CodingAssistant.Web/tests/browser/fixtures/calculation-journal/broken.html",
        "src/CodingAssistant.Web/tests/browser/fixtures/calculation-journal/broken.js",
    });

    internal static string RequireFile(string? file, string? digest)
    {
        if (string.IsNullOrWhiteSpace(file) || !Path.IsPathFullyQualified(file) || !Sha256Hex.IsValid(digest))
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceRequired);
        }

        try
        {
            var full = Path.GetFullPath(file);
            if (OperatingSystem.IsWindows() && !System.Text.RegularExpressions.Regex.IsMatch(
                    Path.GetPathRoot(full) ?? "", @"^[A-Za-z]:\\\z"))
            {
                throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
            }

            if ((File.GetAttributes(full) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
            }

            for (var parent = Directory.GetParent(full); parent is not null; parent = parent.Parent)
            {
                if ((parent.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
                }
            }

            using var stream = File.OpenRead(full);
            if (Convert.ToHexStringLower(SHA256.HashData(stream)) != digest)
            {
                throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
            }

            return full;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new DomainException(ErrorCode.EvaluationBinderProvenanceInvalid);
        }
    }

    internal static void RequireClosure(string root, IReadOnlyDictionary<string, string>? pins, IReadOnlyList<string> required)
    {
        var error = ReferenceEquals(required, PlanningModules)
            ? ErrorCode.EvaluationBinderModulePinsRequired : ErrorCode.PilotHostFilePinsRequired;
        if ((!ReferenceEquals(required, PlanningModules) && !ReferenceEquals(required, PilotFiles)) ||
            !Path.IsPathFullyQualified(root) || pins is null || pins.Count != required.Count ||
            !pins.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(required))
        {
            throw new DomainException(error);
        }

        foreach (var name in required)
        {
            RequireFile(Path.Combine(root, name), pins[name]);
        }
    }

    /// <summary>Bounded decoded output reader. Future transport must also cancel sibling streams on overflow.</summary>
    internal static async Task<string> ReadBoundedAsync(TextReader reader, int limit, CancellationToken cancellation)
    {
        if (limit is < 1 or > 90000)
        {
            throw new DomainException(ErrorCode.EvaluationBinderResponseInvalid);
        }

        var result = new StringBuilder(Math.Min(limit, 4096));
        var buffer = new char[4096];
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            var count = await reader.ReadAsync(buffer.AsMemory(), cancellation);
            if (count == 0)
            {
                return result.ToString();
            }

            if (count > limit - result.Length)
            {
                throw new DomainException(ErrorCode.EvaluationBinderResponseInvalid);
            }

            result.Append(buffer, 0, count);
        }
    }
}
