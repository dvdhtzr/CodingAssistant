using System.Globalization;
using CodingAssistant.Domain.Primitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>UTC timestamps as fixed-width ISO 8601 text, so text order equals time order.</summary>
public sealed class UtcTextConverter() : ValueConverter<DateTimeOffset, string>(
    value => value.UtcDateTime.ToString(Format, CultureInfo.InvariantCulture),
    text => new DateTimeOffset(DateTime.ParseExact(text, Format, CultureInfo.InvariantCulture,
        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal), TimeSpan.Zero))
{
    public const string Format = "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'";
}

internal static class Conversions
{
    public static readonly ValueConverter<ProjectId, string> ProjectId =
        new(id => id.Value, text => new ProjectId(text));

    public static readonly ValueConverter<JobId, string> JobId =
        new(id => id.Value, text => new JobId(text));

    /// <summary>Stores an enum as its name, with a CHECK constraint listing exactly the enum's names.</summary>
    public static PropertyBuilder<TEnum> AsCheckedText<TEnum, TEntity>(this PropertyBuilder<TEnum> property,
        EntityTypeBuilder<TEntity> entity, string table, string column)
        where TEnum : struct, Enum
        where TEntity : class
    {
        var names = string.Join(",", Enum.GetNames<TEnum>().Select(name => $"'{name}'"));
        entity.ToTable(table, t => t.HasCheckConstraint($"ck_{table}_{column}", $"{column} IN ({names})"));
        return property.HasConversion<string>().HasMaxLength(40).HasColumnName(column);
    }

    /// <summary>Nullable variant of <see cref="AsCheckedText{TEnum, TEntity}"/>: NULL or one of the enum's names.</summary>
    public static PropertyBuilder<TEnum?> AsCheckedText<TEnum, TEntity>(this PropertyBuilder<TEnum?> property,
        EntityTypeBuilder<TEntity> entity, string table, string column)
        where TEnum : struct, Enum
        where TEntity : class
    {
        var names = string.Join(",", Enum.GetNames<TEnum>().Select(name => $"'{name}'"));
        entity.ToTable(table, t => t.HasCheckConstraint($"ck_{table}_{column}", $"{column} IS NULL OR {column} IN ({names})"));
        return property.HasConversion<string>().HasMaxLength(40).HasColumnName(column);
    }
}
