using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using FinanceOS.Domain.Services;
using FinanceOS.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceOS.Infrastructure.Services;

public sealed class BudgetPlanningService(
    FinanceDbContext db,
    TenantAccessor tenant,
    AccountMetricsHelper metrics,
    AccountLedgerService ledger)
{
    public async Task<IReadOnlyList<EnvelopeDto>> EnvelopesAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        return await db.Envelopes.AsNoTracking()
            .Where(e => e.OwnerId == owner.Id && e.IsActive)
            .OrderBy(e => e.Name)
            .Select(e => new EnvelopeDto(e.Id, e.Slug, e.Name, e.Class.ToString(), e.Purpose, e.UseRule))
            .ToListAsync(ct);
    }

    public async Task<EnvelopeDto> CreateEnvelopeAsync(CreateEnvelopeRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name)) throw new DomainException("Envelope name is required.");

        var slug = MoneyMapping.Slugify(name, "envelope");
        var count = await db.Envelopes.CountAsync(e => e.OwnerId == owner.Id && e.Slug.StartsWith(slug), ct);
        if (count > 0) slug = $"{slug}-{count + 1}";

        var envClass = Enum.TryParse<EnvelopeClass>(request.Class, true, out var parsedClass) ? parsedClass : EnvelopeClass.Spend;
        var env = new Envelope
        {
            OwnerId = owner.Id,
            Name = name,
            Slug = slug,
            Class = envClass,
            Purpose = request.Purpose?.Trim() ?? $"{name} spending envelope.",
            UseRule = request.UseRule?.Trim() ?? "Fund according to plan.",
            IsEssential = request.IsEssential
        };
        db.Envelopes.Add(env);

        db.Categories.Add(new Category
        {
            OwnerId = owner.Id,
            Name = name,
            Slug = slug,
            EnvelopeId = env.Id,
            IsBusiness = envClass == EnvelopeClass.Business
        });

        var plan = await EnsureDefaultAllocationPlanAsync(owner, ct);
        var minor = request.PlannedAmount.HasValue && request.PlannedAmount.Value > 0
            ? Money.FromMajor(request.PlannedAmount.Value, owner.BaseCurrency).MinorUnits
            : 0L;

        plan.Lines.Add(new AllocationLine
        {
            AllocationPlanId = plan.Id,
            EnvelopeId = env.Id,
            Name = name,
            Kind = AllocationKind.Fixed,
            AmountMinor = minor,
            Currency = owner.BaseCurrency,
            SortOrder = plan.Lines.Count + 1,
            Rule = $"Allocated to {name}."
        });

        await tenant.AuditAsync(owner.Id, "create-envelope", "Envelope", env.Id, $"Created envelope {env.Name}.", ct);
        await db.SaveChangesAsync(ct);
        return new EnvelopeDto(env.Id, env.Slug, env.Name, env.Class.ToString(), env.Purpose, env.UseRule);
    }

    public async Task<EnvelopeDto> UpdateEnvelopeAsync(Guid id, UpdateEnvelopeRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var env = await db.Envelopes.FirstOrDefaultAsync(e => e.Id == id && e.OwnerId == owner.Id, ct)
                  ?? throw new DomainException("Envelope not found.");

        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            var trimmedName = request.Name.Trim();
            env.Name = trimmedName;

            var cats = await db.Categories.Where(c => c.OwnerId == owner.Id && c.EnvelopeId == env.Id).ToListAsync(ct);
            foreach (var c in cats) c.Name = trimmedName;

            var ownerPlanIds = await db.AllocationPlans.Where(p => p.OwnerId == owner.Id).Select(p => p.Id).ToListAsync(ct);
            var lines = await db.AllocationLines.Where(l => ownerPlanIds.Contains(l.AllocationPlanId) && l.EnvelopeId == env.Id).ToListAsync(ct);
            foreach (var l in lines) l.Name = trimmedName;
        }

        if (Enum.TryParse<EnvelopeClass>(request.Class, true, out var parsedClass)) env.Class = parsedClass;
        if (request.Purpose is not null) env.Purpose = request.Purpose.Trim();
        if (request.UseRule is not null) env.UseRule = request.UseRule.Trim();
        env.IsEssential = request.IsEssential;
        env.IsActive = request.IsActive;

        if (request.PlannedAmount.HasValue && request.PlannedAmount.Value >= 0)
        {
            var plan = await EnsureDefaultAllocationPlanAsync(owner, ct);
            var minor = Money.FromMajor(request.PlannedAmount.Value, owner.BaseCurrency).MinorUnits;
            var line = plan.Lines.FirstOrDefault(l => l.EnvelopeId == env.Id);
            if (line != null)
            {
                line.AmountMinor = minor;
                line.Currency = owner.BaseCurrency;
            }
            else
            {
                plan.Lines.Add(new AllocationLine
                {
                    AllocationPlanId = plan.Id,
                    EnvelopeId = env.Id,
                    Name = env.Name,
                    Kind = AllocationKind.Fixed,
                    AmountMinor = minor,
                    Currency = owner.BaseCurrency,
                    SortOrder = plan.Lines.Count + 1,
                    Rule = $"Allocated to {env.Name}."
                });
            }
        }

        await tenant.AuditAsync(owner.Id, "update-envelope", "Envelope", env.Id, $"Updated envelope {env.Name}.", ct);
        await db.SaveChangesAsync(ct);
        return new EnvelopeDto(env.Id, env.Slug, env.Name, env.Class.ToString(), env.Purpose, env.UseRule);
    }

    public async Task DeleteEnvelopeAsync(Guid id, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var env = await db.Envelopes.FirstOrDefaultAsync(e => e.Id == id && e.OwnerId == owner.Id, ct)
                  ?? throw new DomainException("Envelope not found.");

        var ownerPlanIds = await db.AllocationPlans.Where(p => p.OwnerId == owner.Id).Select(p => p.Id).ToListAsync(ct);
        var planLines = await db.AllocationLines.Where(l => ownerPlanIds.Contains(l.AllocationPlanId) && l.EnvelopeId == id).ToListAsync(ct);
        db.AllocationLines.RemoveRange(planLines);

        var hasTxs = await db.Transactions.AnyAsync(t => t.OwnerId == owner.Id && t.EnvelopeId == id && !t.IsVoided, ct);
        if (hasTxs)
        {
            env.IsActive = false;
        }
        else
        {
            var cats = await db.Categories.Where(c => c.OwnerId == owner.Id && c.EnvelopeId == id).ToListAsync(ct);
            foreach (var c in cats) c.EnvelopeId = null;
            db.Envelopes.Remove(env);
        }

        await tenant.AuditAsync(owner.Id, "delete-envelope", "Envelope", id, $"Deleted/archived envelope {env.Name}.", ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task AssignAsync(Guid accountId, AssignmentRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId && a.OwnerId == owner.Id, ct)
                      ?? throw new DomainException("Account not found.");
        var envelope = await db.Envelopes.SingleOrDefaultAsync(e => e.Id == request.EnvelopeId && e.OwnerId == owner.Id, ct)
                       ?? throw new DomainException("Envelope not found.");

        var effective = await metrics.GetEffectiveBalanceAsync(account, ct);
        if (effective.Minor is null)
        {
            throw new DomainException($"Cannot assign money in {account.Name} until a balance is entered.");
        }

        var existing = await db.Assignments.Where(a => a.OwnerId == owner.Id && a.AccountId == account.Id).SumAsync(a => a.AmountMinor, ct);
        var next = Money.FromMajor(request.Amount, account.Currency).MinorUnits;
        if (existing + next > effective.Minor.Value)
        {
            throw new DomainException("Assignments cannot exceed the recorded account balance.");
        }

        db.Assignments.Add(new EnvelopeAssignment
        {
            OwnerId = owner.Id,
            AccountId = account.Id,
            EnvelopeId = envelope.Id,
            AmountMinor = next,
            Currency = account.Currency,
            AsOf = request.AsOf,
            Notes = request.Notes
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<UnassignedCashDto> GetUnassignedCashAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var cashAccounts = await db.Accounts.AsNoTracking()
            .Where(a => a.OwnerId == owner.Id && a.IsActive &&
                        a.Role != AccountRole.InvestmentBroker && a.Role != AccountRole.ExternalWallet)
            .ToListAsync(ct);

        var metricsByAccount = await metrics.LoadBatchAsync(cashAccounts, ct);
        var totalLiquidMinor = 0L;
        foreach (var acc in cashAccounts)
        {
            if (acc.Currency != owner.BaseCurrency) continue;
            var effective = metricsByAccount[acc.Id].EffectiveBalance;
            if (effective.Minor is { } m) totalLiquidMinor += m;
        }

        var totalAssignedMinor = await db.Assignments
            .Where(a => a.OwnerId == owner.Id && a.Currency == owner.BaseCurrency)
            .SumAsync(a => a.AmountMinor, ct);

        var unassignedMinor = totalLiquidMinor - totalAssignedMinor;
        var totalLiquid = MoneyDto.Of(totalLiquidMinor, owner.BaseCurrency, Provenance.Confirmed);
        var totalAssigned = MoneyDto.Of(totalAssignedMinor, owner.BaseCurrency, Provenance.Confirmed);
        var unassigned = MoneyDto.Of(unassignedMinor, owner.BaseCurrency, Provenance.Confirmed);

        string sentence = unassignedMinor switch
        {
            > 0 => $"You have {unassigned.Formatted} unassigned liquid cash waiting to be given a job.",
            0 => $"Every unit of {owner.BaseCurrency} has a job. Zero-based budget is balanced.",
            < 0 => $"Alert: You have over-assigned by {Money.FromMajor(Math.Abs(unassignedMinor) / 100m, owner.BaseCurrency)}. Envelope assignments exceed available cash."
        };

        return new UnassignedCashDto(totalLiquid, totalAssigned, unassigned, sentence, unassignedMinor == 0);
    }

    public async Task BatchAssignAsync(BatchEnvelopeAssignRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        if (request.Assignments is null || request.Assignments.Count == 0) return;

        var pendingByAccount = new Dictionary<Guid, long>();

        foreach (var item in request.Assignments)
        {
            if (item.Amount <= 0) continue;
            var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == item.AccountId && a.OwnerId == owner.Id, ct)
                          ?? throw new DomainException("Funding account not found.");
            var envelope = await db.Envelopes.SingleOrDefaultAsync(e => e.Id == item.EnvelopeId && e.OwnerId == owner.Id, ct)
                           ?? throw new DomainException("Envelope not found.");

            var effective = await metrics.GetEffectiveBalanceAsync(account, ct);
            if (effective.Minor is null)
            {
                throw new DomainException($"Cannot assign money in {account.Name} until a balance is recorded.");
            }

            if (!pendingByAccount.TryGetValue(account.Id, out var currentTotal))
            {
                currentTotal = await db.Assignments.Where(a => a.OwnerId == owner.Id && a.AccountId == account.Id).SumAsync(a => a.AmountMinor, ct);
            }

            var next = Money.FromMajor(item.Amount, account.Currency).MinorUnits;
            if (currentTotal + next > effective.Minor.Value)
            {
                throw new DomainException($"Assigning {Money.FromMajor(item.Amount, account.Currency)} to '{envelope.Name}' exceeds remaining unassigned balance in {account.Name}.");
            }

            pendingByAccount[account.Id] = currentTotal + next;

            db.Assignments.Add(new EnvelopeAssignment
            {
                OwnerId = owner.Id,
                AccountId = account.Id,
                EnvelopeId = envelope.Id,
                AmountMinor = next,
                Currency = account.Currency,
                AsOf = item.AsOf,
                Notes = item.Notes
            });
        }

        await tenant.AuditAsync(owner.Id, "batch-assign", "EnvelopeAssignment", null, $"Assigned {request.Assignments.Count} envelope allocations.", ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task RebalanceEnvelopesAsync(EnvelopeRebalanceRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var fromEnv = await db.Envelopes.SingleOrDefaultAsync(e => e.Id == request.FromEnvelopeId && e.OwnerId == owner.Id, ct)
                      ?? throw new DomainException("Source envelope not found.");
        var toEnv = await db.Envelopes.SingleOrDefaultAsync(e => e.Id == request.ToEnvelopeId && e.OwnerId == owner.Id, ct)
                    ?? throw new DomainException("Target envelope not found.");

        if (fromEnv.Id == toEnv.Id) throw new DomainException("Source and destination envelopes must be different.");

        var transferAmountMinor = Money.FromMajor(request.Amount, owner.BaseCurrency).MinorUnits;
        if (transferAmountMinor <= 0) throw new DomainException("Rebalance amount must be positive.");

        var fromAssignments = await db.Assignments.Where(a => a.OwnerId == owner.Id && a.EnvelopeId == fromEnv.Id).ToListAsync(ct);
        var totalFromMinor = fromAssignments.Sum(a => a.AmountMinor);
        if (totalFromMinor < transferAmountMinor)
        {
            throw new DomainException($"Cannot transfer {Money.FromMajor(request.Amount, owner.BaseCurrency)} from {fromEnv.Name}; envelope only holds {Money.FromMajor(totalFromMinor / 100m, owner.BaseCurrency)}.");
        }

        var targetAccount = fromAssignments.First().AccountId;
        var currency = fromAssignments.First().Currency;
        var today = MoneyMapping.Today();

        db.Assignments.Add(new EnvelopeAssignment
        {
            OwnerId = owner.Id,
            AccountId = targetAccount,
            EnvelopeId = fromEnv.Id,
            AmountMinor = -transferAmountMinor,
            Currency = currency,
            AsOf = today,
            Notes = $"Rebalance to {toEnv.Name}: {request.Notes}"
        });
        db.Assignments.Add(new EnvelopeAssignment
        {
            OwnerId = owner.Id,
            AccountId = targetAccount,
            EnvelopeId = toEnv.Id,
            AmountMinor = transferAmountMinor,
            Currency = currency,
            AsOf = today,
            Notes = $"Rebalance from {fromEnv.Name}: {request.Notes}"
        });

        await tenant.AuditAsync(owner.Id, "rebalance", "Envelope", toEnv.Id, $"Rebalanced {Money.FromMajor(request.Amount, currency)} from {fromEnv.Name} to {toEnv.Name}.", ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<BudgetItemDto>> BudgetAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var today = MoneyMapping.Today();
        var (start, end) = MoneyMapping.MonthBounds(today);

        var allPlans = await db.AllocationPlans.AsNoTracking()
            .Include(p => p.Lines).ThenInclude(l => l.Envelope)
            .Where(p => p.OwnerId == owner.Id)
            .ToListAsync(ct);
        var activePlans = allPlans.Where(p => p.IsActive).ToList();
        var plans = activePlans.Count > 0 ? activePlans : allPlans.Take(1).ToList();

        var txs = await db.Transactions.AsNoTracking()
            .Include(t => t.Category)
            .Include(t => t.Envelope)
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= start && t.Date <= end && !t.IsTransfer && !t.IsBusiness && t.Currency == owner.BaseCurrency)
            .ToListAsync(ct);

        var items = new List<BudgetItemDto>();
        var coveredEnvelopeIds = new HashSet<Guid>();

        var allLines = plans.SelectMany(p => p.Lines)
            .Where(l => l.Envelope != null && l.Envelope.IsActive)
            .ToList();

        foreach (var line in allLines)
        {
            if (line.EnvelopeId.HasValue && !coveredEnvelopeIds.Add(line.EnvelopeId.Value)) continue;

            var actual = txs.Where(t =>
                (t.EnvelopeId == line.EnvelopeId || (t.EnvelopeId == null && t.Category != null && t.Category.EnvelopeId == line.EnvelopeId))
                && t.Type is TransactionType.Expense or TransactionType.Fee)
                .Sum(t => t.AmountMinor);

            var budget = line.AmountMinor ?? 0;
            var (status, sentence, percent) = BudgetStatusCalculator.Evaluate(
                budget, actual, owner.BaseCurrency, owner.WatchPercent, owner.WarningPercent, owner.OverBudgetPercent);

            items.Add(new BudgetItemDto(
                line.Envelope!.Name,
                MoneyDto.Of(budget, owner.BaseCurrency, Provenance.Plan),
                MoneyDto.Of(actual, owner.BaseCurrency, Provenance.Confirmed),
                MoneyDto.Of(budget - actual, owner.BaseCurrency, Provenance.Confirmed),
                percent is null ? "UNKNOWN" : $"{percent:0.#}%",
                status.ToString(),
                sentence,
                line.EnvelopeId));
        }

        var otherActiveEnvelopes = await db.Envelopes.AsNoTracking()
            .Where(e => e.OwnerId == owner.Id && e.IsActive && e.Class != EnvelopeClass.DoNotTouch && !coveredEnvelopeIds.Contains(e.Id))
            .OrderBy(e => e.Name)
            .ToListAsync(ct);

        foreach (var env in otherActiveEnvelopes)
        {
            var actual = txs.Where(t =>
                (t.EnvelopeId == env.Id || (t.EnvelopeId == null && t.Category != null && t.Category.EnvelopeId == env.Id))
                && t.Type is TransactionType.Expense or TransactionType.Fee)
                .Sum(t => t.AmountMinor);

            var (status, sentence, _) = BudgetStatusCalculator.Evaluate(
                0, actual, owner.BaseCurrency, owner.WatchPercent, owner.WarningPercent, owner.OverBudgetPercent);

            items.Add(new BudgetItemDto(
                env.Name,
                MoneyDto.Of(0, owner.BaseCurrency, Provenance.Plan),
                MoneyDto.Of(actual, owner.BaseCurrency, Provenance.Confirmed),
                MoneyDto.Of(-actual, owner.BaseCurrency, Provenance.Confirmed),
                "0%",
                status.ToString(),
                sentence,
                env.Id));
        }

        var bettingActual = txs.Where(t => t.Category is { IsBetting: true }).Sum(t => t.AmountMinor);
        if (bettingActual > 0)
        {
            items.Add(new BudgetItemDto(
                "Betting",
                MoneyDto.Of(0, owner.BaseCurrency, Provenance.Plan),
                MoneyDto.Of(bettingActual, owner.BaseCurrency, Provenance.Confirmed),
                MoneyDto.Of(-bettingActual, owner.BaseCurrency, Provenance.Confirmed),
                "over",
                "OverBudget",
                $"Betting activity of {Money.FromMajor(bettingActual / 100m, owner.BaseCurrency)} was recorded."));
        }

        return items;
    }

    public async Task UpdateBudgetLineAsync(string category, decimal amount, CancellationToken ct)
    {
        if (amount < 0) throw new DomainException("Budget amount cannot be negative.");
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var plan = await EnsureDefaultAllocationPlanAsync(owner, ct);
        var minor = Money.FromMajor(amount, owner.BaseCurrency).MinorUnits;

        var line = plan.Lines.FirstOrDefault(l => string.Equals(l.Name, category, StringComparison.OrdinalIgnoreCase))
                   ?? plan.Lines.FirstOrDefault(l => l.Name.Contains(category, StringComparison.OrdinalIgnoreCase));

        if (line != null)
        {
            line.AmountMinor = minor;
            line.Currency = owner.BaseCurrency;
        }
        else
        {
            var env = await db.Envelopes.FirstOrDefaultAsync(e => e.OwnerId == owner.Id && e.Name.ToLower() == category.ToLower(), ct);
            plan.Lines.Add(new AllocationLine
            {
                AllocationPlanId = plan.Id,
                EnvelopeId = env?.Id,
                Name = env?.Name ?? category,
                Kind = AllocationKind.Fixed,
                AmountMinor = minor,
                Currency = owner.BaseCurrency,
                SortOrder = plan.Lines.Count + 1,
                Rule = $"Allocated to {category}."
            });
        }

        await db.SaveChangesAsync(ct);
    }

    // Dynamic Income Sources CRUD
    public async Task<IReadOnlyList<IncomeSourceDto>> IncomeSourcesAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var rows = await db.IncomeSources.AsNoTracking()
            .Where(i => i.OwnerId == owner.Id && i.IsActive)
            .OrderBy(i => i.ExpectedDayOfMonth)
            .ThenBy(i => i.Name)
            .ToListAsync(ct);

        return rows.Select(ToIncomeSourceDto).ToList();
    }

    public async Task<IncomeSourceDto> CreateIncomeSourceAsync(IncomeSourceWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name)) throw new DomainException("Income source name is required.");
        if (request.ExpectedAmount < 0) throw new DomainException("Expected amount cannot be negative.");
        if (request.ExpectedDayOfMonth is < 1 or > 31) throw new DomainException("Expected payday must be between 1 and 31.");

        var ccy = MoneyMapping.ParseCurrency(request.Currency, owner.BaseCurrency);
        if (request.DestinationAccountId is Guid accId)
        {
            var exists = await db.Accounts.AnyAsync(a => a.Id == accId && a.OwnerId == owner.Id, ct);
            if (!exists) throw new DomainException("Destination account not found.");
        }

        var slug = MoneyMapping.Slugify(name, "income");
        var count = await db.IncomeSources.CountAsync(i => i.OwnerId == owner.Id && i.Slug.StartsWith(slug), ct);
        if (count > 0) slug = $"{slug}-{count + 1}";

        var reliability = Enum.TryParse<IncomeReliability>(request.Reliability, true, out var rel)
            ? rel
            : IncomeReliability.Reliable;

        var source = new IncomeSource
        {
            OwnerId = owner.Id,
            Slug = slug,
            Name = name,
            ExpectedAmountMinor = Money.FromMajor(request.ExpectedAmount, ccy).MinorUnits,
            Currency = ccy,
            ExpectedDayOfMonth = request.ExpectedDayOfMonth,
            Reliability = reliability,
            DestinationAccountId = request.DestinationAccountId,
            Rule = request.Rule?.Trim() ?? $"{reliability} income stream."
        };
        db.IncomeSources.Add(source);

        // Attach a starter AllocationPlan for this income source
        var plan = new AllocationPlan
        {
            OwnerId = owner.Id,
            IncomeSourceId = source.Id,
            Name = $"{source.Name} Allocation Plan",
            IsActive = true
        };
        db.AllocationPlans.Add(plan);

        await tenant.AuditAsync(owner.Id, "create-income-source", "IncomeSource", source.Id, $"Created income source {source.Name}.", ct);
        await db.SaveChangesAsync(ct);
        return ToIncomeSourceDto(source);
    }

    public async Task<IncomeSourceDto> UpdateIncomeSourceAsync(Guid id, IncomeSourceWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var source = await db.IncomeSources.SingleOrDefaultAsync(i => i.Id == id && i.OwnerId == owner.Id, ct)
                     ?? throw new DomainException("Income source not found.");

        if (!string.IsNullOrWhiteSpace(request.Name)) source.Name = request.Name.Trim();
        var ccy = MoneyMapping.ParseCurrency(request.Currency, source.Currency);
        source.Currency = ccy;
        source.ExpectedAmountMinor = Money.FromMajor(Math.Max(0, request.ExpectedAmount), ccy).MinorUnits;
        if (request.ExpectedDayOfMonth is >= 1 and <= 31) source.ExpectedDayOfMonth = request.ExpectedDayOfMonth;
        if (Enum.TryParse<IncomeReliability>(request.Reliability, true, out var rel)) source.Reliability = rel;
        if (request.DestinationAccountId is Guid accId)
        {
            var exists = await db.Accounts.AnyAsync(a => a.Id == accId && a.OwnerId == owner.Id, ct);
            if (!exists) throw new DomainException("Destination account not found.");
            source.DestinationAccountId = accId;
        }
        else
        {
            source.DestinationAccountId = null;
        }
        if (request.Rule is not null) source.Rule = request.Rule.Trim();

        await db.SaveChangesAsync(ct);
        return ToIncomeSourceDto(source);
    }

    public async Task DeleteIncomeSourceAsync(Guid id, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var source = await db.IncomeSources.SingleOrDefaultAsync(i => i.Id == id && i.OwnerId == owner.Id, ct)
                     ?? throw new DomainException("Income source not found.");

        var plans = await db.AllocationPlans.Where(p => p.OwnerId == owner.Id && p.IncomeSourceId == id).ToListAsync(ct);
        foreach (var p in plans) p.IncomeSourceId = null;

        db.IncomeSources.Remove(source);
        await db.SaveChangesAsync(ct);
    }

    // Dynamic Allocation Plans
    public async Task<IReadOnlyList<AllocationPlanDto>> AllocationPlansAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var plans = await db.AllocationPlans.AsNoTracking()
            .Include(p => p.Lines)
            .Where(p => p.OwnerId == owner.Id)
            .OrderBy(p => p.Name)
            .ToListAsync(ct);

        return plans.Select(ToPlanDto).ToList();
    }

    public async Task<IReadOnlyList<AllocationLineDto>> AllocationPlanBySourceAsync(string sourceSlug, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var plan = await db.AllocationPlans.AsNoTracking()
            .Include(p => p.Lines)
            .Include(p => p.IncomeSource)
            .FirstOrDefaultAsync(p => p.OwnerId == owner.Id && p.IncomeSource != null && p.IncomeSource.Slug == sourceSlug, ct);

        if (plan is null) return [];

        return plan.Lines.OrderBy(l => l.SortOrder).Select(ToLineDto).ToList();
    }

    public async Task<AllocationPlanDto> UpsertAllocationPlanAsync(Guid? id, AllocationPlanWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Name)) throw new DomainException("Plan name is required.");

        if (request.IncomeSourceId is Guid srcId)
        {
            var exists = await db.IncomeSources.AnyAsync(i => i.Id == srcId && i.OwnerId == owner.Id, ct);
            if (!exists) throw new DomainException("Selected income source not found.");
        }

        AllocationPlan plan;
        if (id.HasValue)
        {
            plan = await db.AllocationPlans.Include(p => p.Lines)
                .SingleOrDefaultAsync(p => p.Id == id.Value && p.OwnerId == owner.Id, ct)
                ?? throw new DomainException("Allocation plan not found.");
            plan.Name = request.Name.Trim();
            plan.IncomeSourceId = request.IncomeSourceId;
            db.AllocationLines.RemoveRange(plan.Lines);
            plan.Lines.Clear();
        }
        else
        {
            plan = new AllocationPlan
            {
                OwnerId = owner.Id,
                Name = request.Name.Trim(),
                IncomeSourceId = request.IncomeSourceId,
                IsActive = true
            };
            db.AllocationPlans.Add(plan);
        }

        int sort = 1;
        foreach (var line in request.Lines)
        {
            var kind = Enum.TryParse<AllocationKind>(line.Kind, true, out var k) ? k : AllocationKind.Fixed;
            plan.Lines.Add(new AllocationLine
            {
                AllocationPlanId = plan.Id,
                SortOrder = sort++,
                Name = line.Name.Trim(),
                Kind = kind,
                AmountMinor = line.Amount.HasValue ? Money.FromMajor(line.Amount.Value, owner.BaseCurrency).MinorUnits : null,
                Percent = line.Percent,
                Currency = owner.BaseCurrency,
                EnvelopeId = line.EnvelopeId,
                DestinationAccountId = line.DestinationAccountId,
                GoalId = line.GoalId,
                ActualChargeKey = line.ActualChargeKey,
                Rule = line.Rule?.Trim() ?? string.Empty
            });
        }

        await db.SaveChangesAsync(ct);
        return ToPlanDto(plan);
    }

    public async Task<IncomePreviewDto> PreviewIncomeAsync(string sourceSlug, DateOnly date, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var source = await db.IncomeSources.AsNoTracking()
            .FirstOrDefaultAsync(s => s.OwnerId == owner.Id && (s.Slug == sourceSlug || s.Id.ToString() == sourceSlug), ct)
            ?? throw new DomainException($"Income source '{sourceSlug}' was not found. Create an income source first.");

        var plan = await db.AllocationPlans.AsNoTracking()
            .Include(p => p.Lines)
            .FirstOrDefaultAsync(p => p.OwnerId == owner.Id && p.IncomeSourceId == source.Id && p.IsActive, ct)
            ?? await db.AllocationPlans.AsNoTracking()
                .Include(p => p.Lines)
                .FirstOrDefaultAsync(p => p.OwnerId == owner.Id && p.IsActive, ct);

        var lines = plan?.Lines.ToList() ?? [];
        var charges = await db.ActualCharges.AsNoTracking()
            .Where(c => c.OwnerId == owner.Id)
            .ToDictionaryAsync(c => c.Key, c => c.AmountMinor, StringComparer.OrdinalIgnoreCase, ct);

        var result = IncomeWaterfallCalculator.Evaluate(
            plan?.Name ?? source.Name,
            source.ExpectedAmountMinor,
            source.Currency,
            lines,
            charges);

        return new IncomePreviewDto(
            result.PlanName,
            result.Lines.Select(l => new ExplainLineDto(
                l.Name,
                l.AmountMinor is null
                    ? MoneyDto.Unknown(l.Note, l.Currency)
                    : MoneyDto.Of(l.AmountMinor.Value, l.Currency, l.Provenance),
                l.Note)).ToList(),
            result.RemainderMinor is null
                ? MoneyDto.Unknown("Enter all required actual charges first.", result.Currency)
                : MoneyDto.Of(result.RemainderMinor.Value, result.Currency, Provenance.Plan),
            $"{result.Sentence} Dated {date:yyyy-MM-dd}.",
            result.CanConfirm);
    }

    public async Task ConfirmIncomeAsync(string sourceSlug, DateOnly date, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var source = await db.IncomeSources.AsNoTracking()
            .FirstOrDefaultAsync(s => s.OwnerId == owner.Id && (s.Slug == sourceSlug || s.Id.ToString() == sourceSlug), ct)
            ?? throw new DomainException($"Income source '{sourceSlug}' was not found.");

        var preview = await PreviewIncomeAsync(sourceSlug, date, ct);
        if (!preview.CanConfirm) throw new DomainException(preview.Sentence);

        var destAccountId = source.DestinationAccountId
            ?? (await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.OwnerId == owner.Id && a.IsActive, ct))?.Id
            ?? throw new DomainException("Create an account before recording income.");

        await ledger.CreateTransactionAsync(new TransactionWriteRequest(
            date, nameof(TransactionType.Income), destAccountId, null,
            source.ExpectedAmountMinor / 100m, 0, source.Currency.Value,
            null, null, null, null, null,
            source.Name, null, "Confirmed from income allocation plan.", source.Slug, false, true), ct);

        var plan = await db.AllocationPlans.AsNoTracking()
            .Include(p => p.Lines)
            .FirstOrDefaultAsync(p => p.OwnerId == owner.Id && p.IncomeSourceId == source.Id && p.IsActive, ct);

        if (plan is not null)
        {
            var charges = await db.ActualCharges.AsNoTracking()
                .Where(c => c.OwnerId == owner.Id)
                .ToDictionaryAsync(c => c.Key, c => c.AmountMinor, StringComparer.OrdinalIgnoreCase, ct);
            var evaluated = IncomeWaterfallCalculator.Evaluate(plan.Name, source.ExpectedAmountMinor, source.Currency, plan.Lines, charges);

            foreach (var line in evaluated.Lines)
            {
                if (line.AmountMinor is not > 0) continue;
                if (line.DestinationAccountId is Guid targetAccId && targetAccId != destAccountId)
                {
                    await ledger.CreateTransactionAsync(new TransactionWriteRequest(
                        date, nameof(TransactionType.Transfer), destAccountId, targetAccId,
                        line.AmountMinor.Value / 100m, 0, source.Currency.Value,
                        null, line.EnvelopeId, line.GoalId, null, null,
                        line.Name, null, "Planned allocation transfer.", "allocation", false, true), ct);
                }
            }
        }
    }

    public async Task RecordActualChargeAsync(string key, decimal amount, DateOnly asOf, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var existing = await db.ActualCharges.SingleOrDefaultAsync(c => c.OwnerId == owner.Id && c.Key == key, ct);
        var minor = Money.FromMajor(amount, owner.BaseCurrency).MinorUnits;
        if (existing is null)
        {
            db.ActualCharges.Add(new ActualCharge
            {
                OwnerId = owner.Id,
                Key = key,
                AmountMinor = minor,
                Currency = owner.BaseCurrency,
                AsOf = asOf
            });
        }
        else
        {
            existing.AmountMinor = minor;
            existing.Currency = owner.BaseCurrency;
            existing.AsOf = asOf;
        }

        await db.SaveChangesAsync(ct);
    }

    // Subscriptions CRUD (strict tenant verification!)
    public async Task<IReadOnlyList<SubscriptionDto>> SubscriptionsAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var rows = await db.Subscriptions.AsNoTracking()
            .Where(s => s.OwnerId == owner.Id && s.IsActive)
            .OrderBy(s => s.NextBillingDate)
            .ToListAsync(ct);

        return rows.Select(ToSubscriptionDto).ToList();
    }

    public async Task<SubscriptionDto> CreateSubscriptionAsync(SubscriptionWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Name)) throw new DomainException("Subscription name is required.");

        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == request.PaymentAccountId && a.OwnerId == owner.Id, ct)
                      ?? throw new DomainException("Payment account not found in your workspace.");

        var ccy = MoneyMapping.ParseCurrency(request.Currency, account.Currency);
        var freq = Enum.TryParse<SubscriptionFrequency>(request.Frequency, true, out var f) ? f : SubscriptionFrequency.Monthly;

        var sub = new Subscription
        {
            OwnerId = owner.Id,
            Name = request.Name.Trim(),
            AmountMinor = Money.FromMajor(Math.Max(0, request.Amount), ccy).MinorUnits,
            Currency = ccy,
            Frequency = freq,
            PaymentAccountId = account.Id,
            NextBillingDate = request.NextBillingDate,
            Category = string.IsNullOrWhiteSpace(request.Category) ? "Subscription" : request.Category.Trim(),
            IsBusiness = request.IsBusiness,
            IsActive = request.IsActive
        };

        db.Subscriptions.Add(sub);
        await tenant.AuditAsync(owner.Id, "create-subscription", "Subscription", sub.Id, $"Added subscription {sub.Name}.", ct);
        await db.SaveChangesAsync(ct);
        return ToSubscriptionDto(sub);
    }

    public async Task<SubscriptionDto> UpdateSubscriptionAsync(Guid id, SubscriptionWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var sub = await db.Subscriptions.SingleOrDefaultAsync(s => s.Id == id && s.OwnerId == owner.Id, ct)
                  ?? throw new DomainException("Subscription not found.");

        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == request.PaymentAccountId && a.OwnerId == owner.Id, ct)
                      ?? throw new DomainException("Payment account not found in your workspace.");

        var ccy = MoneyMapping.ParseCurrency(request.Currency, account.Currency);
        var freq = Enum.TryParse<SubscriptionFrequency>(request.Frequency, true, out var f) ? f : sub.Frequency;

        sub.Name = string.IsNullOrWhiteSpace(request.Name) ? sub.Name : request.Name.Trim();
        sub.AmountMinor = Money.FromMajor(Math.Max(0, request.Amount), ccy).MinorUnits;
        sub.Currency = ccy;
        sub.Frequency = freq;
        sub.PaymentAccountId = account.Id;
        sub.NextBillingDate = request.NextBillingDate;
        sub.Category = string.IsNullOrWhiteSpace(request.Category) ? sub.Category : request.Category.Trim();
        sub.IsBusiness = request.IsBusiness;
        sub.IsActive = request.IsActive;

        await db.SaveChangesAsync(ct);
        return ToSubscriptionDto(sub);
    }

    public async Task DeleteSubscriptionAsync(Guid id, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var sub = await db.Subscriptions.SingleOrDefaultAsync(s => s.Id == id && s.OwnerId == owner.Id, ct)
                  ?? throw new DomainException("Subscription not found.");
        db.Subscriptions.Remove(sub);
        await db.SaveChangesAsync(ct);
    }

    // Recurring Items CRUD
    public async Task<IReadOnlyList<RecurringItemDto>> RecurringAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var rows = await db.RecurringItems.AsNoTracking()
            .Where(r => r.OwnerId == owner.Id && r.IsActive)
            .OrderBy(r => r.DayOfMonth)
            .ToListAsync(ct);

        return rows.Select(ToRecurringDto).ToList();
    }

    public async Task<RecurringItemDto> CreateRecurringAsync(RecurringItemWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Name)) throw new DomainException("Recurring item name is required.");
        if (request.DayOfMonth is < 1 or > 31) throw new DomainException("Day of month must be between 1 and 31.");

        var ccy = MoneyMapping.ParseCurrency(request.Currency, owner.BaseCurrency);
        var item = new RecurringItem
        {
            OwnerId = owner.Id,
            Name = request.Name.Trim(),
            DayOfMonth = request.DayOfMonth,
            AmountMinor = request.Amount.HasValue ? Money.FromMajor(request.Amount.Value, ccy).MinorUnits : null,
            Currency = ccy,
            AccountId = request.AccountId,
            EnvelopeId = request.EnvelopeId,
            Kind = string.IsNullOrWhiteSpace(request.Kind) ? "bill" : request.Kind.Trim(),
            IsActive = request.IsActive
        };
        db.RecurringItems.Add(item);
        await db.SaveChangesAsync(ct);
        return ToRecurringDto(item);
    }

    public async Task DeleteRecurringAsync(Guid id, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var item = await db.RecurringItems.SingleOrDefaultAsync(r => r.Id == id && r.OwnerId == owner.Id, ct)
                   ?? throw new DomainException("Recurring item not found.");
        db.RecurringItems.Remove(item);
        await db.SaveChangesAsync(ct);
    }

    // Family Support & Recipients CRUD
    public async Task<IReadOnlyList<FamilySupportDto>> FamilyAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var rows = await db.FamilySupports.AsNoTracking()
            .Include(f => f.Recipient)
            .Where(f => f.OwnerId == owner.Id)
            .OrderByDescending(f => f.Date)
            .ToListAsync(ct);
        var recurring = await db.FamilyRecipients.AsNoTracking()
            .Where(r => r.OwnerId == owner.Id && r.IsRecurring)
            .ToListAsync(ct);

        var result = recurring.Select(r => new FamilySupportDto(
            r.Id, r.Name, MoneyMapping.Today(),
            r.RecurringAmountMinor is null
                ? MoneyDto.Unknown("Set the recurring amount.", r.Currency)
                : MoneyDto.Of(r.RecurringAmountMinor.Value, r.Currency, Provenance.Plan),
            "Recurring", r.Purpose)).ToList();

        result.AddRange(rows.Select(r => new FamilySupportDto(
            r.Id, r.Recipient?.Name ?? "Family", r.Date,
            MoneyDto.Of(r.AmountMinor, r.Currency, Provenance.Confirmed),
            r.Kind.ToString(), r.Purpose)));

        return result;
    }

    public async Task<FamilyLineDto> CreateFamilyRecipientAsync(FamilyRecipientWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Name)) throw new DomainException("Recipient name is required.");

        var ccy = MoneyMapping.ParseCurrency(request.Currency, owner.BaseCurrency);
        var row = new FamilyRecipient
        {
            OwnerId = owner.Id,
            Name = request.Name.Trim(),
            Purpose = request.Purpose?.Trim() ?? string.Empty,
            RecurringAmountMinor = request.RecurringAmount.HasValue ? Money.FromMajor(request.RecurringAmount.Value, ccy).MinorUnits : null,
            Currency = ccy,
            IsRecurring = request.IsRecurring
        };
        db.FamilyRecipients.Add(row);
        await db.SaveChangesAsync(ct);

        return new FamilyLineDto(row.Id, row.Name,
            row.RecurringAmountMinor is null ? null : MoneyDto.Of(row.RecurringAmountMinor.Value, row.Currency, Provenance.Plan),
            row.Purpose, row.IsRecurring);
    }

    public async Task UpdateFamilyRecipientAsync(Guid id, decimal amount, string purpose, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var row = await db.FamilyRecipients.SingleOrDefaultAsync(r => r.Id == id && r.OwnerId == owner.Id, ct)
                  ?? throw new DomainException("Family recipient not found.");
        row.RecurringAmountMinor = Money.FromMajor(Math.Max(0, amount), row.Currency).MinorUnits;
        row.Purpose = purpose?.Trim() ?? row.Purpose;
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteFamilyRecipientAsync(Guid id, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var row = await db.FamilyRecipients.SingleOrDefaultAsync(r => r.Id == id && r.OwnerId == owner.Id, ct)
                  ?? throw new DomainException("Family recipient not found.");
        db.FamilyRecipients.Remove(row);
        await db.SaveChangesAsync(ct);
    }

    // Calendar, Rules & Violations
    public async Task<IReadOnlyList<CalendarItemDto>> CalendarAsync(int year, int month, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var start = new DateOnly(year, month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        var items = new List<CalendarItemDto>();

        foreach (var src in await db.IncomeSources.AsNoTracking().Where(i => i.OwnerId == owner.Id && i.IsActive).ToListAsync(ct))
        {
            var day = Math.Min(src.ExpectedDayOfMonth, DateTime.DaysInMonth(year, month));
            items.Add(new CalendarItemDto(new DateOnly(year, month, day), src.Name, "income",
                MoneyDto.Of(src.ExpectedAmountMinor, src.Currency, Provenance.Plan)));
        }

        foreach (var row in await db.RecurringItems.AsNoTracking().Where(r => r.OwnerId == owner.Id && r.IsActive).ToListAsync(ct))
        {
            var day = Math.Min(row.DayOfMonth, DateTime.DaysInMonth(year, month));
            items.Add(new CalendarItemDto(new DateOnly(year, month, day), row.Name, row.Kind,
                row.AmountMinor is null ? null : MoneyDto.Of(row.AmountMinor.Value, row.Currency, Provenance.Plan)));
        }

        foreach (var sub in await db.Subscriptions.AsNoTracking().Where(s => s.OwnerId == owner.Id && s.IsActive && s.NextBillingDate >= start && s.NextBillingDate <= end).ToListAsync(ct))
        {
            items.Add(new CalendarItemDto(sub.NextBillingDate, sub.Name, "subscription",
                sub.AmountMinor == 0 ? MoneyDto.Unknown($"Enter the actual {sub.Name} charge.", sub.Currency) : MoneyDto.Of(sub.AmountMinor, sub.Currency, Provenance.Plan)));
        }

        return items.OrderBy(i => i.Date).ToList();
    }

    public async Task<IReadOnlyList<RuleDto>> RulesAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        return await db.Rules.AsNoTracking()
            .Where(r => r.OwnerId == owner.Id)
            .Select(r => new RuleDto(r.Id, r.Code, r.Title, r.Action, r.Control, r.IsActive))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ViolationDto>> ViolationsAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        return await db.Violations.AsNoTracking()
            .Where(v => v.OwnerId == owner.Id)
            .Join(db.Rules.AsNoTracking(), v => v.RuleId, r => r.Id, (v, r) => new ViolationDto(v.Id, r.Title, v.Message, v.Date, v.IsOpen))
            .ToListAsync(ct);
    }

    private async Task<AllocationPlan> EnsureDefaultAllocationPlanAsync(Owner owner, CancellationToken ct)
    {
        var plan = await db.AllocationPlans.Include(p => p.Lines)
            .FirstOrDefaultAsync(p => p.OwnerId == owner.Id && p.IsActive, ct)
            ?? await db.AllocationPlans.Include(p => p.Lines)
                .FirstOrDefaultAsync(p => p.OwnerId == owner.Id, ct);

        if (plan is null)
        {
            plan = new AllocationPlan
            {
                OwnerId = owner.Id,
                Name = "Monthly Budget Plan",
                IsActive = true
            };
            db.AllocationPlans.Add(plan);
        }

        return plan;
    }

    private static IncomeSourceDto ToIncomeSourceDto(IncomeSource i) =>
        new(i.Id, i.Slug, i.Name,
            MoneyDto.Of(i.ExpectedAmountMinor, i.Currency, Provenance.Plan),
            i.ExpectedDayOfMonth, i.Reliability.ToString(), i.DestinationAccountId, i.Rule, i.IsActive);

    private static AllocationLineDto ToLineDto(AllocationLine l) =>
        new(l.Id, l.SortOrder, l.Name, l.Kind.ToString(),
            l.AmountMinor is null ? null : MoneyDto.Of(l.AmountMinor.Value, l.Currency, Provenance.Plan),
            l.Percent, l.EnvelopeId, l.DestinationAccountId, l.GoalId, l.ActualChargeKey, l.Rule);

    private static AllocationPlanDto ToPlanDto(AllocationPlan p) =>
        new(p.Id, p.IncomeSourceId, p.Name, p.IsActive, p.Lines.OrderBy(l => l.SortOrder).Select(ToLineDto).ToList());

    private static SubscriptionDto ToSubscriptionDto(Subscription s) =>
        new(s.Id, s.Name,
            s.AmountMinor == 0 ? MoneyDto.Unknown($"Enter the actual {s.Name} charge.", s.Currency) : MoneyDto.Of(s.AmountMinor, s.Currency, Provenance.Plan),
            s.Frequency.ToString(), s.PaymentAccountId, s.NextBillingDate, s.Category, s.IsBusiness, s.IsActive);

    private static RecurringItemDto ToRecurringDto(RecurringItem r) =>
        new(r.Id, r.Name, r.DayOfMonth,
            r.AmountMinor is null ? null : MoneyDto.Of(r.AmountMinor.Value, r.Currency, Provenance.Plan),
            r.Kind, r.AccountId, r.EnvelopeId, r.IsActive);
}
