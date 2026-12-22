using System.Linq.Expressions;
using FinanceOS.Application.Abstractions;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace FinanceOS.Infrastructure.Data;

public sealed class FinanceDbContext : DbContext
{
    private readonly ITenantContext? _tenantContext;

    public FinanceDbContext(DbContextOptions<FinanceDbContext> options, ITenantContext? tenantContext = null)
        : base(options)
    {
        _tenantContext = tenantContext;
    }

    public Guid? CurrentTenantId => _tenantContext?.TenantOwnerId;

    public DbSet<Owner> Owners => Set<Owner>();
    public DbSet<FinancialAccount> Accounts => Set<FinancialAccount>();
    public DbSet<BalanceSnapshot> BalanceSnapshots => Set<BalanceSnapshot>();
    public DbSet<Envelope> Envelopes => Set<Envelope>();
    public DbSet<EnvelopeAssignment> Assignments => Set<EnvelopeAssignment>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<LedgerTransaction> Transactions => Set<LedgerTransaction>();
    public DbSet<Posting> Postings => Set<Posting>();
    public DbSet<TransactionRevision> TransactionRevisions => Set<TransactionRevision>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<ExternalNote> ExternalNotes => Set<ExternalNote>();
    public DbSet<IncomeSource> IncomeSources => Set<IncomeSource>();
    public DbSet<AllocationPlan> AllocationPlans => Set<AllocationPlan>();
    public DbSet<AllocationLine> AllocationLines => Set<AllocationLine>();
    public DbSet<FamilyRecipient> FamilyRecipients => Set<FamilyRecipient>();
    public DbSet<FamilySupport> FamilySupports => Set<FamilySupport>();
    public DbSet<Goal> Goals => Set<Goal>();
    public DbSet<Holding> Holdings => Set<Holding>();
    public DbSet<ExchangeRate> ExchangeRates => Set<ExchangeRate>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<RecurringItem> RecurringItems => Set<RecurringItem>();
    public DbSet<Business> Businesses => Set<Business>();
    public DbSet<Liability> Liabilities => Set<Liability>();
    public DbSet<CounterpartyLoan> CounterpartyLoans => Set<CounterpartyLoan>();
    public DbSet<FixedAsset> FixedAssets => Set<FixedAsset>();
    public DbSet<FinancialRule> Rules => Set<FinancialRule>();
    public DbSet<RuleViolation> Violations => Set<RuleViolation>();
    public DbSet<FinancialAction> Actions => Set<FinancialAction>();
    public DbSet<PensionAccount> Pensions => Set<PensionAccount>();
    public DbSet<RetirementAssumption> RetirementAssumptions => Set<RetirementAssumption>();
    public DbSet<ActualCharge> ActualCharges => Set<ActualCharge>();
    public DbSet<HouseholdWorkspace> HouseholdWorkspaces => Set<HouseholdWorkspace>();
    public DbSet<HouseholdMember> HouseholdMembers => Set<HouseholdMember>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder
            .Properties<CurrencyCode>()
            .HaveConversion<CurrencyCodeValueConverter>()
            .HaveMaxLength(8);
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Owner>().HasIndex(x => x.Email).IsUnique();
        model.Entity<Owner>().Property(x => x.TaxReservePercent).HasPrecision(6, 2);

        model.Entity<HouseholdWorkspace>().HasIndex(x => x.InviteToken);
        model.Entity<HouseholdWorkspace>()
            .HasMany(w => w.Members)
            .WithOne()
            .HasForeignKey(m => m.WorkspaceId)
            .OnDelete(DeleteBehavior.Cascade);
        model.Entity<HouseholdMember>().HasIndex(x => new { x.WorkspaceId, x.UserId }).IsUnique();

        model.Entity<FinancialAccount>().HasIndex(x => new { x.OwnerId, x.Slug }).IsUnique();
        model.Entity<BalanceSnapshot>().HasIndex(x => new { x.OwnerId, x.AccountId, x.AsOf });
        model.Entity<Envelope>().HasIndex(x => new { x.OwnerId, x.Slug }).IsUnique();
        model.Entity<EnvelopeAssignment>().HasIndex(x => new { x.OwnerId, x.EnvelopeId, x.AsOf });
        model.Entity<Category>().HasIndex(x => new { x.OwnerId, x.Slug }).IsUnique();
        model.Entity<LedgerTransaction>().HasIndex(x => new { x.OwnerId, x.Date });
        model.Entity<Goal>().HasIndex(x => new { x.OwnerId, x.Slug }).IsUnique();
        model.Entity<Holding>().HasIndex(x => new { x.OwnerId, x.Slug }).IsUnique();
        model.Entity<Holding>().Property(x => x.UnitsHeld).HasPrecision(18, 6);
        model.Entity<Holding>().Property(x => x.CostBasisMajor).HasPrecision(18, 4);
        model.Entity<Holding>().Property(x => x.CurrentUnitPrice).HasPrecision(18, 4);
        model.Entity<IncomeSource>().HasIndex(x => new { x.OwnerId, x.Slug }).IsUnique();
        model.Entity<AllocationLine>().Property(x => x.Percent).HasPrecision(6, 2);
        model.Entity<Business>().HasIndex(x => new { x.OwnerId, x.Slug }).IsUnique();
        model.Entity<Liability>().HasIndex(x => new { x.OwnerId, x.Slug }).IsUnique();
        model.Entity<Liability>().Property(x => x.InterestRatePercent).HasPrecision(6, 3);
        model.Entity<FixedAsset>().HasIndex(x => new { x.OwnerId, x.Name });
        model.Entity<FinancialRule>().HasIndex(x => new { x.OwnerId, x.Code }).IsUnique();
        model.Entity<ExchangeRate>().HasIndex(x => new { x.OwnerId, x.From, x.To, x.AsOf });
        model.Entity<ExchangeRate>().Property(x => x.Rate).HasPrecision(18, 6);
        model.Entity<RetirementAssumption>().Property(x => x.ConservativeReturn).HasPrecision(8, 4);
        model.Entity<RetirementAssumption>().Property(x => x.BaseReturn).HasPrecision(8, 4);
        model.Entity<RetirementAssumption>().Property(x => x.AggressiveReturn).HasPrecision(8, 4);
        model.Entity<RetirementAssumption>().Property(x => x.Inflation).HasPrecision(8, 4);
        model.Entity<RetirementAssumption>().Property(x => x.WithdrawalRate).HasPrecision(8, 4);
        model.Entity<PensionAccount>().Property(x => x.AssumedReturn).HasPrecision(8, 4);

        model.Entity<LedgerTransaction>()
            .HasMany(x => x.Postings)
            .WithOne()
            .HasForeignKey(x => x.TransactionId)
            .OnDelete(DeleteBehavior.Cascade);
        model.Entity<LedgerTransaction>()
            .HasMany(x => x.Revisions)
            .WithOne()
            .HasForeignKey(x => x.TransactionId)
            .OnDelete(DeleteBehavior.Cascade);
        model.Entity<AllocationPlan>()
            .HasMany(x => x.Lines)
            .WithOne()
            .HasForeignKey(x => x.AllocationPlanId)
            .OnDelete(DeleteBehavior.Cascade);
        model.Entity<FinancialAccount>()
            .HasMany(x => x.Snapshots)
            .WithOne()
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);
        model.Entity<FinancialAccount>()
            .HasMany(x => x.Assignments)
            .WithOne()
            .HasForeignKey(x => x.AccountId)
            .OnDelete(DeleteBehavior.Cascade);

        ApplyTenantQueryFilters(model);
    }

    private void ApplyTenantQueryFilters(ModelBuilder model)
    {
        foreach (var entityType in model.Model.GetEntityTypes())
        {
            if (!typeof(ITenantEntity).IsAssignableFrom(entityType.ClrType))
            {
                continue;
            }

            var parameter = Expression.Parameter(entityType.ClrType, "e");
            var ownerIdProp = Expression.Property(parameter, nameof(ITenantEntity.OwnerId));
            var currentTenantExpr = Expression.Property(Expression.Constant(this), nameof(CurrentTenantId));
            var hasValue = Expression.Property(currentTenantExpr, nameof(Nullable<Guid>.HasValue));
            var tenantVal = Expression.Property(currentTenantExpr, nameof(Nullable<Guid>.Value));
            var equals = Expression.Equal(ownerIdProp, tenantVal);
            var body = Expression.AndAlso(hasValue, equals);
            var lambda = Expression.Lambda(body, parameter);

            model.Entity(entityType.ClrType).HasQueryFilter(lambda);
        }
    }
}

public sealed class CurrencyCodeValueConverter()
    : ValueConverter<CurrencyCode, string>(
        code => code.Value,
        raw => CurrencyCode.Parse(raw, CurrencyCode.Usd));
