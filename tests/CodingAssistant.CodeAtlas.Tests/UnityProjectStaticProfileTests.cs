using System.IO.Compression;
using System.Text;
using CodingAssistant.CodeAtlas;
using CodingAssistant.Domain.Atlas;

namespace CodingAssistant.CodeAtlas.Tests;

public sealed class UnityProjectStaticProfileTests
{
    private static GuideFile File(string path, string content) => new(path, content);

    [Fact]
    public void Archive_parser_keeps_bounded_unity_project_data_and_still_rejects_traversal()
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            foreach (var (path, content) in new[]
            {
                ("Unity-root/ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 6000.7.1f1\n"),
                ("Unity-root/Packages/manifest.json", "{\"dependencies\":{}}"),
                ("Unity-root/Assets/Main.unity", "%YAML 1.1\n"),
                ("Unity-root/Assets/Main.prefab", "%YAML 1.1\n"),
                ("Unity-root/Assets/Main.asset", "%YAML 1.1\n"),
                ("Unity-root/Assets/Main.asmdef", "{\"name\":\"Main\"}"),
            })
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                writer.Write(content);
            }
        }

        var parsed = CodeAtlasRepositoryArchive.Parse(output.ToArray());

        Assert.True(parsed.Files.Count == 6, string.Join(",", parsed.Files.Select(file => file.Path)));
        Assert.Contains(parsed.Files, file => file.Path == "Assets/Main.unity");
        Assert.Contains(parsed.Files, file => file.Path == "ProjectSettings/ProjectVersion.txt");
        Assert.DoesNotContain(parsed.Files, file => file.Path.Contains("ProjectSettings/ProjectVersion.txt", StringComparison.Ordinal) &&
            file.Path.StartsWith("Unity-root/", StringComparison.Ordinal));
    }

    [Fact]
    public void Reads_editor_version_package_provenance_and_static_structure_without_runtime_claims()
    {
        var report = UnityProjectStaticProfile.Inspect([
            File("ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 6000.7.1f1\n"),
            File("Packages/manifest.json", "{\"dependencies\":{\"com.unity.textmeshpro\":\"3.0.6\"}}"),
            File("Packages/packages-lock.json", "{\"dependencies\":{\"com.unity.textmeshpro\":{\"version\":\"3.0.6\",\"depth\":0,\"source\":\"registry\",\"hash\":\"abc\"}}}"),
            File("Assets/Main.unity", "%YAML 1.1\n--- !u!1 &1\n"),
            File("Assets/Main.cs", "using UnityEngine;\npublic sealed class Main : MonoBehaviour {}\n"),
            File("Assets/Main.asmdef", "{\"name\":\"Main\"}"),
        ], "unity-revision");

        Assert.Equal("unity-static-v1", report.ProfileId);
        Assert.Equal("6000.7.1f1", report.EditorVersion);
        Assert.Equal("UNITY_STATIC_REVIEW", report.Status);
        Assert.Equal("NOT_RUNTIME_VERIFIED", report.VerificationStatus);
        Assert.False(report.ExecutionAvailable);
        Assert.Equal("com.unity.textmeshpro", Assert.Single(report.Packages).Id);
        Assert.True(Assert.Single(report.Packages).Locked);
        Assert.Contains(report.Files, file => file.Kind == "Scene");
        Assert.Empty(report.Findings);
        Assert.NotNull(report.SourceSha256);
    }

    [Fact]
    public void Refuses_path_traversal_oversized_files_and_untrusted_serialized_data_as_data()
    {
        var report = UnityProjectStaticProfile.Inspect([
            File("ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 6000.7.1f1\n"),
            File("Packages/manifest.json", "{\"dependencies\":{\"com.example.local\":\"file:../outside\"}}"),
            File("Packages/packages-lock.json", "{\"dependencies\":{\"com.example.local\":{\"version\":\"file:../outside\",\"source\":\"embedded\"}}}"),
            File("Assets/../escape.unity", "%YAML 1.1"),
            File("Assets/Hostile.prefab", "bad\0data"),
            File("Assets/Huge.asset", new string('x', UnityProjectStaticProfile.MaxFileCharacters + 1)),
        ], "unity-revision");

        Assert.Equal("UNITY_STATIC_INCOMPLETE", report.Status);
        Assert.Contains(report.Findings, finding => finding.Code == "UNSAFE_SOURCE_PATH");
        Assert.Contains(report.Findings, finding => finding.Code == "HOSTILE_SERIALIZED_DATA");
        Assert.Contains(report.Findings, finding => finding.Code == "UNITY_FILE_TOO_LARGE");
        Assert.Contains(report.Findings, finding => finding.Code == "PACKAGE_SOURCE_REVIEW_REQUIRED");
        Assert.Equal("NOT_RUNTIME_VERIFIED", report.VerificationStatus);
        Assert.False(report.ExecutionAvailable);
    }

    [Fact]
    public void Missing_lock_entry_is_an_explicit_provenance_failure()
    {
        var report = UnityProjectStaticProfile.Inspect([
            File("ProjectSettings/ProjectVersion.txt", "m_EditorVersion: 6000.7.1f1\n"),
            File("Packages/manifest.json", "{\"dependencies\":{\"com.unity.inputsystem\":\"1.14.0\"}}"),
            File("Packages/packages-lock.json", "{\"dependencies\":{}}"),
        ], "unity-revision");

        Assert.Equal("UNITY_STATIC_INCOMPLETE", report.Status);
        Assert.Contains(report.Findings, finding => finding.Code == "PACKAGE_NOT_LOCKED");
        Assert.False(Assert.Single(report.Packages).Locked);
    }
}
