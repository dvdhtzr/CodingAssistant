using CodingAssistant.Application.Delegation;
using CodingAssistant.Domain;
using CodingAssistant.Domain.Activity;
using CodingAssistant.Domain.Delegation;
using CodingAssistant.Domain.Primitives;
using CodingAssistant.Domain.Projects;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodingAssistant.Infrastructure.Persistence;

/// <summary>
/// Owner of <c>delegation_policies</c>. The planning state comes from the Planning module's own query
/// (<see cref="EfPlanningStore.LoadAsync(AppDbContext, ProjectId, CancellationToken)"/>) on the same transaction.
/// </summary>
internal sealed class EfDelegationStore(IDbContextFactory<AppDbContext> contexts) : IDelegationStore
{
    public async Task<DelegationState> LoadAsync(ProjectId projectId, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        context.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
        return await LoadAsync(context, projectId, cancellation);
    }

    public async Task<T> UpdateAsync<T>(ProjectId projectId,
        Func<DelegationState, (T Result, IReadOnlyList<ActivityEvent> Activity)> change, CancellationToken cancellation)
    {
        await using var context = await contexts.CreateDbContextAsync(cancellation);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellation);
        var state = await LoadAsync(context, projectId, cancellation);
        var (result, activity) = change(state);
        context.AddRange(state.Added);
        context.ActivityEvents.AddRange(activity);
        try
        {
            await context.SaveChangesAsync(cancellation);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new DomainException(ErrorCode.StaleDelegationPolicy); // Changed concurrently.
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 })
        {
            throw new DomainException(ErrorCode.StaleDelegationPolicy); // Another proposal took the same revision.
        }

        await transaction.CommitAsync(cancellation);
        return result;
    }

    internal static async Task<DelegationState> LoadAsync(AppDbContext context, ProjectId projectId, CancellationToken cancellation)
    {
        var planning = await EfPlanningStore.LoadAsync(context, projectId, cancellation);
        var policies = await context.DelegationPolicies.Where(p => p.ProjectId == projectId).ToListAsync(cancellation);
        return new DelegationState(planning, policies);
    }
}

internal sealed class DelegationPolicyConfiguration : IEntityTypeConfiguration<DelegationPolicy>
{
    public void Configure(EntityTypeBuilder<DelegationPolicy> entity)
    {
        entity.ToTable("delegation_policies", t =>
        {
            t.HasCheckConstraint("ck_delegation_policies_revision", "revision > 0");
            t.HasCheckConstraint("ck_delegation_policies_plan_revision", "plan_revision > 0");
        });
        entity.HasKey(p => new { p.ProjectId, p.Revision });
        entity.Property(p => p.ProjectId).HasConversion(Conversions.ProjectId).HasMaxLength(HexId.Length).HasColumnName("project_id");
        entity.Property(p => p.Revision).ValueGeneratedNever().HasColumnName("revision");
        entity.Property(p => p.PlanRevision).HasColumnName("plan_revision");
        entity.Property(p => p.PlanSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("plan_sha256");
        entity.Property(p => p.SpecificationVersion).HasColumnName("specification_version");
        entity.Property(p => p.SpecificationSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("specification_sha256");
        entity.Property(p => p.ArchitectureSha256).HasMaxLength(Sha256Hex.Length).HasColumnName("architecture_sha256");
        entity.Property(p => p.OperationsJson).HasMaxLength(400).HasColumnName("operations_json");
        entity.Property(p => p.PolicySha256).HasMaxLength(Sha256Hex.Length).HasColumnName("policy_sha256");

        // Concurrency token: a simultaneous approval and revocation cannot both apply.
        entity.Property(p => p.Status).AsCheckedText(entity, "delegation_policies", "status").IsConcurrencyToken();
        entity.Property(p => p.CreatedUtc).HasColumnName("created_utc");
        entity.Property(p => p.ApprovedUtc).HasColumnName("approved_utc");
        entity.Ignore(p => p.Operations);
        entity.HasOne<Project>().WithMany().HasForeignKey(p => p.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
