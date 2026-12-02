namespace CodingAssistant.Domain.Engineering;

/// <summary>One saved source file of an engineering run or repository import (v1 <c>EngineeringSourceFile</c>).</summary>
public sealed record EngineeringSourceFile(
    string Path,
    string Purpose,
    string Content,
    string Sha256,
    string LastWorkItemId,
    string UpdatedUtc);

/// <summary>Source bounds shared by engineering runs and the Code Atlas (v1 <c>EngineeringRunStore</c>).</summary>
public static class EngineeringLimits
{
    /// <summary>The most distinct files one engineering run may hold.</summary>
    public const int MaxDistinctFiles = 12;

    /// <summary>The longest source file, in characters (v1 <c>ProjectDraftStore.MaxFileCharacters</c>).</summary>
    public const int MaxFileCharacters = 16000;
}
