namespace CodingAssistant.Domain.Review;

/// <summary>The repair strategies a cycle may run under. The alternate strategy is a re-scoped repair from a new proposal.</summary>
public static class RepairStrategies
{
    public const string Primary = "Primary";
    public const string Alternate = "Alternate";

    public static bool IsKnown(string strategy) => strategy is Primary or Alternate;
}
