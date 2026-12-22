namespace CodingAssistant.Host.Tests;

// The campaign files are parts of this class. They must stay byte-identical, so it keeps the name
// and namespace it had when they ran.
public sealed partial class VerificationScopeTests(TestHost testHost) : VerificationScopeFixture(testHost);
