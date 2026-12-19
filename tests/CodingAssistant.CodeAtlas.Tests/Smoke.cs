using CodingAssistant.Domain.Engineering;

namespace CodingAssistant.CodeAtlas.Tests;

/// <summary>The v1 smoke harness's two helpers, so ported checks read exactly as they did in v1.</summary>
internal static class Smoke
{
    public static void Check(bool ok, string message) => Assert.True(ok, "Code Atlas: " + message);

    public static EngineeringSourceFile File(string path, string content) =>
        new(path, "Test", content, "fixture-hash", "fixture-task", "2026-11-22T00:00:00Z");
}
