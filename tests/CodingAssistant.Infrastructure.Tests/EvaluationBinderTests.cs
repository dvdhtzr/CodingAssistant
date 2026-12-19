using CodingAssistant.Domain;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Infrastructure.Execution;

namespace CodingAssistant.Infrastructure.Tests;

public sealed class EvaluationBinderTests
{
    [Fact]
    public void Exact_file_and_complete_import_closures_are_required()
    {
        var root = System.IO.Directory.CreateTempSubdirectory("ca-v2-pins-");
        try
        {
            var digest = Sha256Hex.Of("fixture").Value;
            foreach (var names in new[] { EvaluationBinderPins.PlanningModules, EvaluationBinderPins.PilotFiles })
            {
                var pins = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var name in names)
                {
                    var path = Path.Combine(root.FullName, name);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllText(path, "fixture", new System.Text.UTF8Encoding(false));
                    pins.Add(name, digest);
                }

                EvaluationBinderPins.RequireClosure(root.FullName, pins, names);
                var first = names[0];
                pins.Remove(first);
                Assert.Throws<DomainException>(() => EvaluationBinderPins.RequireClosure(root.FullName, pins, names));
                pins.Add("unexpected.mjs", digest);
                Assert.Throws<DomainException>(() => EvaluationBinderPins.RequireClosure(root.FullName, pins, names));
                pins.Remove("unexpected.mjs");
                pins.Add(first, digest);
                File.AppendAllText(Path.Combine(root.FullName, first), "changed");
                Assert.Equal(ErrorCode.EvaluationBinderProvenanceInvalid, Assert.Throws<DomainException>(() =>
                    EvaluationBinderPins.RequireClosure(root.FullName, pins, names)).Error);
            }

            Assert.Equal(12, EvaluationBinderPins.PlanningModules.Count);
            Assert.Equal(43, EvaluationBinderPins.PilotFiles.Count);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void Missing_relative_and_mismatched_file_pins_are_rejected()
    {
        var root = System.IO.Directory.CreateTempSubdirectory("ca-v2-pin-");
        try
        {
            var path = Path.Combine(root.FullName, "fixture.mjs");
            File.WriteAllText(path, "fixture", new System.Text.UTF8Encoding(false));
            var digest = Sha256Hex.Of("fixture").Value;
            Assert.Equal(path, EvaluationBinderPins.RequireFile(path, digest));
            Assert.Equal(ErrorCode.EvaluationBinderProvenanceRequired,
                Assert.Throws<DomainException>(() => EvaluationBinderPins.RequireFile("fixture.mjs", digest)).Error);
            Assert.Throws<DomainException>(() => EvaluationBinderPins.RequireFile(path, null));
            Assert.Throws<DomainException>(() => EvaluationBinderPins.RequireFile(root.FullName, digest));
            Assert.Throws<DomainException>(() => EvaluationBinderPins.RequireFile(path, new string('0', 64)));
            Assert.Throws<DomainException>(() => EvaluationBinderPins.RequireFile(path + ".missing", digest));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task Bounded_response_reader_rejects_overflow_and_cancellation()
    {
        var token = TestContext.Current.CancellationToken;
        using var exact = new StringReader(new string('x', 8192));
        Assert.Equal(8192, (await EvaluationBinderPins.ReadBoundedAsync(exact, 8192, token)).Length);
        using var excessive = new StringReader(new string('x', 8193));
        var error = await Assert.ThrowsAsync<DomainException>(() => EvaluationBinderPins.ReadBoundedAsync(excessive, 8192, token));
        Assert.Equal(ErrorCode.EvaluationBinderResponseInvalid, error.Error);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var reader = new StringReader("fixture");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            EvaluationBinderPins.ReadBoundedAsync(reader, 8192, cancelled.Token));
    }
}
