using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Application.Engineering;

/// <summary>
/// The saved result of the last finished test run of one exact version of the code, as bounded text for a reviewer or a
/// repair. Null when that version was not tested. The words a page showed are untrusted data.
/// </summary>
public interface IWebTestResults
{
    Task<string?> ForSourceAsync(ProjectId projectId, string runId, string sourceSha256, CancellationToken cancellation);
}
