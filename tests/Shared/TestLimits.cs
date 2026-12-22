namespace CodingAssistant.Tests.Shared;

internal static class TestLimits
{
    /// <summary>
    /// How long a test waits for something that must happen before it counts as stuck.
    /// It is not a speed check: with many tests at once, a step of one second can take more than twenty.
    /// </summary>
    public static readonly TimeSpan Stuck = TimeSpan.FromMinutes(3);
}
