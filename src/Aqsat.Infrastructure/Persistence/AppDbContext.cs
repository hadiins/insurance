using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Aqsat.Application.Common;
using Aqsat.Domain;
using Aqsat.Domain.Common;
using Aqsat.Domain.Enums;
using Aqsat.Domain.Monitoring;
using Aqsat.Infrastructure.Auth;
using Aqsat.Infrastructure.Persistence.Configurations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Aqsat.Infrastructure.Persistence;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : DbContext(options)
{
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<OrgSettings> OrgSettings => Set<OrgSettings>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Role> Roles => Set<Role>();
    public DbSet<RolePermission> RolePermissions => Set<RolePermission>();
    public DbSet<UserOrgRole> UserOrgRoles => Set<UserOrgRole>();

    public DbSet<Customer> Customers => Set<Customer>();
    // مطالبه از مشتری — open debt created when a policy is cancelled (earned premium for the
    // elapsed coverage minus what was actually collected); RLS-covered via AgencyAccessPolicy.
    public DbSet<CustomerReceivable> CustomerReceivables => Set<CustomerReceivable>();
    public DbSet<CustomerPortalInvitation> CustomerPortalInvitations => Set<CustomerPortalInvitation>();
    public DbSet<PortalInvitationTokenIndex> PortalInvitationTokenIndex => Set<PortalInvitationTokenIndex>();
    public DbSet<CustomerPaymentLink> CustomerPaymentLinks => Set<CustomerPaymentLink>();
    // RLS-exempt by design, same as PortalInvitationTokenIndex above: the anonymous /pay/{token}
    // entry point resolves its agency here before any scoped read.
    public DbSet<PaymentLinkTokenIndex> PaymentLinkTokenIndex => Set<PaymentLinkTokenIndex>();
    // بله integration — BaleLinks is RLS-covered (AgencyOwnedEntity) like CustomerReceivables;
    // BaleWebhookTokenIndex is RLS-exempt by design, same reasoning as PortalInvitationTokenIndex.
    public DbSet<BaleLink> BaleLinks => Set<BaleLink>();
    public DbSet<BaleWebhookTokenIndex> BaleWebhookTokenIndex => Set<BaleWebhookTokenIndex>();
    // docs/PAYMENT-GATEWAYS.md — one row per real-PSP charge attempt (request → redirect →
    // callback → verify). Agency-scoped and RLS-covered via AgencyAccessPolicy, like every other
    // money-bearing table.
    public DbSet<GatewayTransaction> GatewayTransactions => Set<GatewayTransaction>();
    public DbSet<CreditReport> CreditReports => Set<CreditReport>();
    public DbSet<Vehicle> Vehicles => Set<Vehicle>();
    public DbSet<PropertySubject> PropertySubjects => Set<PropertySubject>();
    public DbSet<InsuranceLine> InsuranceLines => Set<InsuranceLine>();
    public DbSet<InsuranceLineCode> InsuranceLineCodes => Set<InsuranceLineCode>();
    public DbSet<Occupation> Occupations => Set<Occupation>();
    public DbSet<PolicyNumberFormat> PolicyNumberFormats => Set<PolicyNumberFormat>();
    public DbSet<ContractTemplate> ContractTemplates => Set<ContractTemplate>();
    public DbSet<Policy> Policies => Set<Policy>();
    public DbSet<Installment> Installments => Set<Installment>();
    public DbSet<Endorsement> Endorsements => Set<Endorsement>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentAllocation> PaymentAllocations => Set<PaymentAllocation>();
    public DbSet<Collateral> Collaterals => Set<Collateral>();
    public DbSet<CashBox> CashBoxes => Set<CashBox>();
    public DbSet<Bank> Banks => Set<Bank>();
    public DbSet<BankAccount> BankAccounts => Set<BankAccount>();
    public DbSet<PaymentCheque> PaymentCheques => Set<PaymentCheque>();
    public DbSet<CollectionContact> CollectionContacts => Set<CollectionContact>();
    public DbSet<ExpenseCategory> ExpenseCategories => Set<ExpenseCategory>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<InsurerRemittance> InsurerRemittances => Set<InsurerRemittance>();
    public DbSet<InsurerRemittanceLine> InsurerRemittanceLines => Set<InsurerRemittanceLine>();
    public DbSet<FundTransfer> FundTransfers => Set<FundTransfer>();
    public DbSet<CommissionPayout> CommissionPayouts => Set<CommissionPayout>();
    public DbSet<ImportBatch> ImportBatches => Set<ImportBatch>();
    public DbSet<ImportRow> ImportRows => Set<ImportRow>();
    public DbSet<ImportColumnMapping> ImportColumnMappings => Set<ImportColumnMapping>();

    public DbSet<Marketer> Marketers => Set<Marketer>();
    public DbSet<MarketerRate> MarketerRates => Set<MarketerRate>();
    public DbSet<CommissionEntry> CommissionEntries => Set<CommissionEntry>();
    public DbSet<AgencyCommissionRate> AgencyCommissionRates => Set<AgencyCommissionRate>();
    public DbSet<VatRate> VatRates => Set<VatRate>();
    public DbSet<AllowanceTier> AllowanceTiers => Set<AllowanceTier>();
    public DbSet<AgencyCommissionEntry> AgencyCommissionEntries => Set<AgencyCommissionEntry>();
    public DbSet<RenewalWatch> RenewalWatches => Set<RenewalWatch>();

    // Credit & risk management (docs Phase 2A) — RiskSettings is OrganizationId-keyed like
    // OrgSettings; the other four are agency-scoped and RLS-filtered.
    public DbSet<RiskSettings> RiskSettings => Set<RiskSettings>();
    public DbSet<RiskAssessment> RiskAssessments => Set<RiskAssessment>();
    public DbSet<RiskWarning> RiskWarnings => Set<RiskWarning>();
    public DbSet<ManualReview> ManualReviews => Set<ManualReview>();
    public DbSet<CustomerCreditLimit> CustomerCreditLimits => Set<CustomerCreditLimit>();

    // Verification-credit sales (owner decision 2026-10-13, change 1) — the agency buys a block of
    // credits up front and each real api.ir inquiry consumes one, instead of the customer paying an
    // inquiry fee through a gateway the owner does not yet hold. Both are keyed on OrganizationId
    // (like OrgSettings/RiskSettings), NOT AgencyId, so they stay outside RLS: the owner grants to
    // any agency and an agency reads only its own row by OrganizationId.
    public DbSet<AgencyCreditBalance> AgencyCreditBalances => Set<AgencyCreditBalance>();
    public DbSet<AgencyCreditTransaction> AgencyCreditTransactions => Set<AgencyCreditTransaction>();

    // Cross-agency risk sharing (Phase 2B-1) — status-only, derived, keyed by the cross-agency
    // NationalIdHash. All three are deliberately OUTSIDE the RLS security policy (same exemption
    // as AgencyStatsDaily below): cross-agency reads are the feature, gated by the platform
    // owner's RiskNetworkSettings switch and the Risk.NetworkRead permission instead.
    public DbSet<NetworkRiskProfile> NetworkRiskProfiles => Set<NetworkRiskProfile>();
    public DbSet<NetworkRiskPlateIndex> NetworkRiskPlateIndex => Set<NetworkRiskPlateIndex>();
    public DbSet<RiskNetworkSettings> RiskNetworkSettings => Set<RiskNetworkSettings>();


    public DbSet<ReminderLog> ReminderLogs => Set<ReminderLog>();
    public DbSet<ApiIrCallLog> ApiIrCallLogs => Set<ApiIrCallLog>();
    public DbSet<SmsTemplate> SmsTemplates => Set<SmsTemplate>();

    // Platform-level (docs/TASKS.md Task 22) — no AgencyId, not RLS-scoped, same as
    // Organization/AppUser/Role above. AgencyStatsDaily carries an AgencyId but is likewise
    // outside the security policy: it is the owner's cross-agency reporting rollup, and an RLS
    // predicate on it would silently blank the whole owner dashboard (rule 17).
    public DbSet<AgencyStatsDaily> AgencyStatsDaily => Set<AgencyStatsDaily>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<RecordPresence> RecordPresences => Set<RecordPresence>();
    public DbSet<RecordLock> RecordLocks => Set<RecordLock>();

    // Platform-level (docs/TASKS.md Task 22) — no AgencyId, not RLS-scoped, same as
    // Organization/AppUser/Role above.
    public DbSet<UpdatePackage> UpdatePackages => Set<UpdatePackage>();
    public DbSet<UpdateRun> UpdateRuns => Set<UpdateRun>();
    public DbSet<UpdateStageLog> UpdateStageLogs => Set<UpdateStageLog>();
    public DbSet<ApiIrSettings> ApiIrSettings => Set<ApiIrSettings>();
    public DbSet<PlatformPaymentSettings> PlatformPaymentSettings => Set<PlatformPaymentSettings>();
    public DbSet<PlatformBaleSettings> PlatformBaleSettings => Set<PlatformBaleSettings>();
    public DbSet<PlatformSignupSettings> PlatformSignupSettings => Set<PlatformSignupSettings>();

    // Platform-owner monitoring & security dashboard — same exemption as ApiIrSettings above:
    // cross-agency telemetry and security events must never be filtered by an agency scope
    // (rule 17 — a silently-empty security feed is worse than no feed at all).
    public DbSet<MetricSample> MetricSamples => Set<MetricSample>();
    public DbSet<EndpointStat> EndpointStats => Set<EndpointStat>();
    public DbSet<SecurityEvent> SecurityEvents => Set<SecurityEvent>();
    public DbSet<AlertRule> AlertRules => Set<AlertRule>();
    public DbSet<AlertOccurrence> AlertOccurrences => Set<AlertOccurrence>();

    private static readonly ConcurrentDictionary<Type, string[]> SensitivePropertyCache = new();

    /// <summary>
    /// CLAUDE.md rule 29: audit rows are written inside the same transaction as the change itself,
    /// via this override, so no developer can forget it. Two SaveChanges calls wrapped in one
    /// explicit transaction: the first persists the actual change and — for Added entities — lets
    /// SQL Server generate their NEWSEQUENTIALID() Id, which EF reads back into the tracked
    /// instance; only after that is EntityId/PolicyId available to build the AuditEntry for a newly
    /// created row. If anything in either phase throws, the whole transaction rolls back: neither
    /// the change nor its audit row persists.
    /// When the CALLER already owns a transaction (e.g. PoliciesController.Create wrapping
    /// vehicle + property + policy in one unit), this enlists in it instead of beginning a second
    /// one — SQL Server refuses nested BeginTransaction — and leaves commit/rollback to the caller,
    /// so the audit rows simply join the caller's unit of work.
    /// </summary>
    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var pendingAudits = ChangeTracker.Entries()
            .Where(e => e.Entity is IAuditableEntity && e.State is EntityState.Added or EntityState.Modified)
            .Select(e => (Entry: e, Action: e.State == EntityState.Added ? AuditAction.Created : AuditAction.Updated))
            .ToList();

        if (pendingAudits.Count == 0)
        {
            return await base.SaveChangesAsync(cancellationToken);
        }

        // Must snapshot the property-level diff before the first SaveChanges — EF clears
        // Property.IsModified / OriginalValues for an entry once it has been persisted.
        var changesByEntry = pendingAudits
            .Where(p => p.Action == AuditAction.Updated)
            .ToDictionary(p => p.Entry, p => BuildChangesJson(p.Entry));

        var actor = CurrentUserContext.Current;
        var ipAddress = CurrentRequestContext.IpAddress;

        var ownsTransaction = Database.CurrentTransaction is null;
        var transaction = ownsTransaction
            ? await Database.BeginTransactionAsync(cancellationToken)
            : null;
        try
        {
            var affected = await base.SaveChangesAsync(cancellationToken);

            foreach (var (entry, action) in pendingAudits)
            {
                var auditable = (IAuditableEntity)entry.Entity;

                // Every IAuditableEntity implemented so far derives from AgencyOwnedEntity — this
                // is a real constraint of the design, not an incidental cast; see IAuditableEntity's
                // own doc comment on why entities without a natural AgencyId (e.g. Payment) don't
                // implement it. The guard exists so that a FUTURE entity violating the constraint
                // fails with a nameable, fixable error instead of a bare InvalidCastException.
                var agencyId = entry.Entity is AgencyOwnedEntity owned
                    ? owned.AgencyId
                    : throw new InvalidOperationException(
                        $"{entry.Entity.GetType().Name} implements IAuditableEntity but not AgencyOwnedEntity — " +
                        "every auditable entity must carry an AgencyId (CLAUDE.md rule 2/28), or its audit rows would have no scope.");
                var entityId = ((Entity)entry.Entity).Id;

                AuditEntries.Add(new AuditEntry
                {
                    AgencyId = agencyId,
                    UserId = actor?.UserId ?? Guid.Empty,
                    UserDisplayName = actor?.DisplayName ?? "سیستم",
                    EntityType = entry.Entity.GetType().Name,
                    EntityId = entityId,
                    PolicyId = auditable.PolicyId,
                    Action = action,
                    Description = auditable.DescribeChange(action),
                    ChangesJson = action == AuditAction.Updated ? changesByEntry[entry] : null,
                    OccurredAt = DateTimeOffset.UtcNow,
                    IpAddress = ipAddress,
                });
            }

            affected += await base.SaveChangesAsync(cancellationToken);
            if (ownsTransaction)
            {
                await transaction!.CommitAsync(cancellationToken);
            }
            return affected;
        }
        catch
        {
            if (ownsTransaction)
            {
                await transaction!.RollbackAsync(cancellationToken);
            }
            throw;
        }
        finally
        {
            if (ownsTransaction)
            {
                await transaction!.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Never includes a property marked [AuditSensitive] (rule 30) — those record only that they
    /// changed, never the before/after value. Housekeeping columns (Id/BizId/RowVersion) are
    /// excluded as noise; they change on every write and carry no business meaning.
    /// </summary>
    private static string? BuildChangesJson(EntityEntry entry)
    {
        var sensitive = GetSensitivePropertyNames(entry.Entity.GetType());
        var changed = new SortedDictionary<string, object?>();

        foreach (var property in entry.Properties)
        {
            if (!property.IsModified)
            {
                continue;
            }

            var name = property.Metadata.Name;
            if (name is nameof(Entity.Id) or nameof(Entity.BizId) or nameof(SoftDeletableEntity.RowVersion))
            {
                continue;
            }

            changed[name] = sensitive.Contains(name) ? "changed" : property.CurrentValue;
        }

        return changed.Count == 0 ? null : JsonSerializer.Serialize(changed);
    }

    private static string[] GetSensitivePropertyNames(Type entityType) =>
        SensitivePropertyCache.GetOrAdd(entityType, t => t.GetProperties()
            .Where(p => p.GetCustomAttribute<AuditSensitiveAttribute>() is not null)
            .Select(p => p.Name)
            .ToArray());

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // National IDs moved to plaintext storage (owner decision 2026-08-28, CLAUDE.md rule 12
        // rewritten) — CustomerConfiguration and MarketerConfiguration no longer need an
        // IFieldEncryptor to build a value converter, so every configuration in the assembly is
        // discovered by the plain scan.
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        // No hard deletes anywhere (CLAUDE.md rule 7) — soft-deleted rows never come back from a
        // normal query. This is the ONLY global EF filter; AgencyId isolation is 100% DB-side RLS.
        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (typeof(SoftDeletableEntity).IsAssignableFrom(entityType.ClrType))
            {
                var parameter = System.Linq.Expressions.Expression.Parameter(entityType.ClrType, "e");
                var property = System.Linq.Expressions.Expression.Property(parameter, nameof(SoftDeletableEntity.IsDeleted));
                var notDeleted = System.Linq.Expressions.Expression.Not(property);
                var lambda = System.Linq.Expressions.Expression.Lambda(notDeleted, parameter);
                modelBuilder.Entity(entityType.ClrType).HasQueryFilter(lambda);
            }
        }

        // EF Core defaults to Cascade — every generated migration must be read line by line to
        // confirm this loop actually ran (CLAUDE.md rule 6, verbatim).
        foreach (var foreignKey in modelBuilder.Model.GetEntityTypes().SelectMany(e => e.GetForeignKeys()))
        {
            foreignKey.DeleteBehavior = DeleteBehavior.Restrict;
        }
    }
}
