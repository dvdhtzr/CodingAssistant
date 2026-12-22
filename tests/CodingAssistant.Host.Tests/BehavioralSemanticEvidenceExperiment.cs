using System.Text.Json;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Tests;

public sealed class BehavioralSemanticEvidenceExperiment(TestHost testHost) : VerificationScopeFixture(testHost)
{
}
