using System.Text.Json;
using System.Text.RegularExpressions;
using CodingAssistant.Application.Execution;
using CodingAssistant.Domain.Primitives;

namespace CodingAssistant.Host.Tests;

public sealed class BehavioralAssertionProjection(TestHost testHost) : VerificationScopeFixture(testHost)
{
}
