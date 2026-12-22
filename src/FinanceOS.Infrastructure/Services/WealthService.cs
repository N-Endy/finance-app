using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using FinanceOS.Domain.Services;
using FinanceOS.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceOS.Infrastructure.Services;

public sealed class WealthService(
    FinanceDbContext db,
    TenantAccessor tenant,
    AccountMetricsHelper metrics,
    FxRateClient fxRates)
{
    public async Task<IReadOnlyList<GoalDto>> GoalsAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var goals = await db.Goals.AsNoTracking().Where(g => g.OwnerId == owner.Id && g.IsActive).OrderBy(g => g.Name).ToListAsync(ct);
        var list = new List<GoalDto>(goals.Count);

        foreach (var goal in goals)
        {
            var current = await GoalCurrentAsync(owner, goal, ct);
            var remaining = current.Minor is null ? (long?)null : goal.TargetMinor - current.Minor.Value;
            var sentence = goal.IsAspiration
                ? $"{Money.FromMajor(goal.TargetMinor / 100m, goal.Currency)} is an aspiration."
                : current.Minor is null
                    ? $"Current progress is UNKNOWN. {current.Needed}"
                    : remaining <= 0
                        ? $"{goal.Name} has reached its recorded target on confirmed balances."
                        : $"You're {Money.FromMajor((remaining ?? 0) / 100m, goal.Currency)} away from the {goal.Name} target.";

            var math = SinkingFundMath.RequiredMonthly(
                goal.TargetMinor, current.Minor, goal.Deadline, MoneyMapping.Today(), goal.MonthlyContributionMinor, goal.Currency);

            list.Add(new GoalDto(
                goal.Id, goal.Slug, goal.Name, goal.Kind.ToString(),
                MoneyDto.Of(goal.TargetMinor, goal.Currency, Provenance.Plan),
                current, sentence,
                MoneyDto.Of(goal.MonthlyContributionMinor, goal.Currency, Provenance.Plan),
                goal.Deadline,
                math.RequiredMonthlyMinor is null ? null : MoneyDto.Of(math.RequiredMonthlyMinor.Value, goal.Currency, Provenance.Plan),
                math.ProjectedCompletion, goal.IsAspiration, goal.FundingAccountId));
        }

        return list;
    }

    public async Task<GoalDto> CreateGoalAsync(CreateGoalRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Name)) throw new DomainException("Goal name cannot be empty.");

        if (request.FundingAccountId is Guid accId)
        {
            var exists = await db.Accounts.AnyAsync(a => a.Id == accId && a.OwnerId == owner.Id, ct);
            if (!exists) throw new DomainException("Linked funding account not found.");
        }

        var slug = MoneyMapping.Slugify(request.Name, "goal");
        var count = await db.Goals.CountAsync(g => g.OwnerId == owner.Id && g.Slug.StartsWith(slug), ct);
        if (count > 0) slug = $"{slug}-{count + 1}";

        var kind = Enum.TryParse<GoalKind>(request.Kind, true, out var parsedKind) ? parsedKind : GoalKind.SinkingFund;
        var goal = new Goal
        {
            OwnerId = owner.Id,
            Slug = slug,
            Name = request.Name.Trim(),
            Kind = kind,
            TargetMinor = Money.FromMajor(Math.Max(0, request.Target), owner.BaseCurrency).MinorUnits,
            MonthlyContributionMinor = Money.FromMajor(Math.Max(0, request.Monthly), owner.BaseCurrency).MinorUnits,
            Currency = owner.BaseCurrency,
            Deadline = request.Deadline,
            FundingAccountId = request.FundingAccountId,
            IsAspiration = request.IsAspiration,
            IsActive = true
        };

        db.Goals.Add(goal);
        await tenant.AuditAsync(owner.Id, "create-goal", "Goal", goal.Id, $"Created goal {goal.Name}.", ct);
        await db.SaveChangesAsync(ct);

        var current = await GoalCurrentAsync(owner, goal, ct);
        return new GoalDto(
            goal.Id, goal.Slug, goal.Name, goal.Kind.ToString(),
            MoneyDto.Of(goal.TargetMinor, goal.Currency, Provenance.Plan),
            current, $"Target is {Money.FromMajor(request.Target, goal.Currency)}.",
            MoneyDto.Of(goal.MonthlyContributionMinor, goal.Currency, Provenance.Plan),
            goal.Deadline, null, null, goal.IsAspiration, goal.FundingAccountId);
    }

    public async Task UpdateGoalAsync(Guid id, UpdateGoalRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var goal = await db.Goals.SingleOrDefaultAsync(g => g.Id == id && g.OwnerId == owner.Id, ct)
                   ?? throw new DomainException("Goal not found.");

        if (!string.IsNullOrWhiteSpace(request.Name)) goal.Name = request.Name.Trim();
        if (request.Kind is not null && Enum.TryParse<GoalKind>(request.Kind, true, out var parsedKind)) goal.Kind = parsedKind;
        if (request.Target.HasValue) goal.TargetMinor = Money.FromMajor(Math.Max(0, request.Target.Value), goal.Currency).MinorUnits;
        if (request.Monthly.HasValue) goal.MonthlyContributionMinor = Money.FromMajor(Math.Max(0, request.Monthly.Value), goal.Currency).MinorUnits;
        if (request.Deadline.HasValue) goal.Deadline = request.Deadline.Value;
        if (request.FundingAccountId.HasValue)
        {
            var exists = await db.Accounts.AnyAsync(a => a.Id == request.FundingAccountId.Value && a.OwnerId == owner.Id, ct);
            if (!exists) throw new DomainException("Linked funding account not found.");
            goal.FundingAccountId = request.FundingAccountId.Value;
        }
        if (request.IsAspiration.HasValue) goal.IsAspiration = request.IsAspiration.Value;
        if (request.IsActive.HasValue) goal.IsActive = request.IsActive.Value;

        await tenant.AuditAsync(owner.Id, "update-goal", "Goal", goal.Id, $"Updated goal {goal.Name}.", ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteGoalAsync(Guid id, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var goal = await db.Goals.SingleOrDefaultAsync(g => g.Id == id && g.OwnerId == owner.Id, ct)
                   ?? throw new DomainException("Goal not found.");

        db.Goals.Remove(goal);
        await tenant.AuditAsync(owner.Id, "delete-goal", "Goal", id, $"Deleted goal {goal.Name}.", ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<MoneyDto> GoalCurrentAsync(Owner owner, Goal goal, CancellationToken ct)
    {
        if (goal.Kind == GoalKind.Retirement)
        {
            return MoneyDto.Unknown("Retirement progress is tracked via the Investments retirement calculator.", goal.Currency);
        }

        if (goal.FundingAccountId is Guid accountId)
        {
            var acc = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == accountId && a.OwnerId == owner.Id, ct);
            if (acc is null) return MoneyDto.Unknown($"Enter the current balance for {goal.Name}.", goal.Currency);
            return await metrics.GetEffectiveBalanceAsync(acc, ct);
        }

        var holding = await db.Holdings.AsNoTracking().SingleOrDefaultAsync(h => h.OwnerId == owner.Id && h.Slug == goal.Slug, ct);
        return holding is null
            ? MoneyDto.Unknown($"Link a funding account to track progress for {goal.Name}.", goal.Currency)
            : MoneyDto.Of(holding.AmountMinor, holding.Currency, holding.Provenance, holding.AsOf);
    }

    // Holdings CRUD
    public async Task<IReadOnlyList<HoldingDto>> HoldingsAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var rows = await db.Holdings.AsNoTracking().Where(h => h.OwnerId == owner.Id).OrderBy(h => h.Name).ToListAsync(ct);
        return rows.Select(ToHoldingDto).ToList();
    }

    public async Task<HoldingDto> CreateHoldingAsync(CreateHoldingRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name)) throw new DomainException("Holding name is required.");

        if (request.AccountId is Guid accId)
        {
            var exists = await db.Accounts.AnyAsync(a => a.Id == accId && a.OwnerId == owner.Id, ct);
            if (!exists) throw new DomainException("Linked account not found.");
        }

        var slug = MoneyMapping.Slugify(name, "holding");
        var count = await db.Holdings.CountAsync(h => h.OwnerId == owner.Id && h.Slug.StartsWith(slug), ct);
        if (count > 0) slug = $"{slug}-{count + 1}";

        var ccy = MoneyMapping.ParseCurrency(request.Currency, owner.BaseCurrency);
        var computedAmount = request.UnitsHeld.HasValue && request.CurrentUnitPrice.HasValue
            ? request.UnitsHeld.Value * request.CurrentUnitPrice.Value
            : request.Amount;

        var prov = Enum.TryParse<Provenance>(request.Provenance, true, out var p) ? p : Provenance.Confirmed;
        var holding = new Holding
        {
            OwnerId = owner.Id,
            Slug = slug,
            Name = name,
            Currency = ccy,
            AmountMinor = Money.FromMajor(Math.Max(0, computedAmount), ccy).MinorUnits,
            Provenance = prov,
            AsOf = MoneyMapping.Today(),
            AccountId = request.AccountId,
            Liquidity = string.IsNullOrWhiteSpace(request.Liquidity) ? "Liquid" : request.Liquidity.Trim(),
            Purpose = request.Purpose?.Trim() ?? "Long-term investment",
            StatusNote = request.StatusNote?.Trim() ?? string.Empty,
            IncludeInNetWorth = request.IncludeInNetWorth,
            IsExpectedReceivable = request.IsExpectedReceivable,
            UnitsHeld = request.UnitsHeld,
            CostBasisMajor = request.CostBasisMajor,
            CurrentUnitPrice = request.CurrentUnitPrice,
            Symbol = request.Symbol?.Trim().ToUpperInvariant(),
            AssetClass = request.AssetClass?.Trim() ?? "Stock"
        };

        db.Holdings.Add(holding);
        await tenant.AuditAsync(owner.Id, "create-holding", "Holding", holding.Id, $"Added holding {holding.Name} ({ccy}).", ct);
        await db.SaveChangesAsync(ct);
        return ToHoldingDto(holding);
    }

    public async Task UpdateHoldingAsync(Guid id, decimal amount, string provenance, DateOnly asOf, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var holding = await db.Holdings.SingleOrDefaultAsync(h => h.Id == id && h.OwnerId == owner.Id, ct)
                      ?? throw new DomainException("Holding not found.");

        holding.AmountMinor = Money.FromMajor(amount, holding.Currency).MinorUnits;
        holding.Provenance = Enum.Parse<Provenance>(provenance, true);
        holding.AsOf = asOf;

        if (holding.AccountId is Guid accountId)
        {
            db.BalanceSnapshots.Add(new BalanceSnapshot
            {
                OwnerId = owner.Id,
                AccountId = accountId,
                AmountMinor = holding.AmountMinor,
                Currency = holding.Currency,
                AsOf = asOf,
                Provenance = holding.Provenance,
                Source = "manual",
                Notes = "Updated from holding valuation."
            });
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<HoldingDto> UpdateHoldingValuationAsync(string slugOrId, HoldingValuationUpdateRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        Holding? holding = Guid.TryParse(slugOrId, out var parsedId)
            ? await db.Holdings.FirstOrDefaultAsync(h => h.OwnerId == owner.Id && h.Id == parsedId, ct)
            : await db.Holdings.FirstOrDefaultAsync(h => h.OwnerId == owner.Id && h.Slug == slugOrId, ct);

        if (holding is null) throw new DomainException($"Holding '{slugOrId}' was not found.");

        holding.UnitsHeld = request.UnitsHeld;
        holding.CostBasisMajor = request.CostBasisMajor;
        holding.CurrentUnitPrice = request.CurrentUnitPrice;
        if (!string.IsNullOrWhiteSpace(request.Symbol)) holding.Symbol = request.Symbol.Trim().ToUpperInvariant();
        if (!string.IsNullOrWhiteSpace(request.AssetClass)) holding.AssetClass = request.AssetClass.Trim();
        holding.AsOf = request.AsOf;

        if (request.UnitsHeld.HasValue && request.CurrentUnitPrice.HasValue)
        {
            var calculatedValue = request.UnitsHeld.Value * request.CurrentUnitPrice.Value;
            holding.AmountMinor = Money.FromMajor(calculatedValue, holding.Currency).MinorUnits;
            holding.Provenance = Provenance.Confirmed;
        }

        await tenant.AuditAsync(owner.Id, "update-holding", "Holding", holding.Id, $"Updated unit valuation for {holding.Name}.", ct);
        await db.SaveChangesAsync(ct);
        return ToHoldingDto(holding);
    }

    public async Task DeleteHoldingAsync(Guid id, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var holding = await db.Holdings.SingleOrDefaultAsync(h => h.Id == id && h.OwnerId == owner.Id, ct)
                      ?? throw new DomainException("Holding not found.");
        db.Holdings.Remove(holding);
        await tenant.AuditAsync(owner.Id, "delete-holding", "Holding", id, $"Deleted holding {holding.Name}.", ct);
        await db.SaveChangesAsync(ct);
    }

    // Fixed Assets CRUD
    public async Task<IReadOnlyList<FixedAssetDto>> FixedAssetsAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var rows = await db.FixedAssets.AsNoTracking().Where(f => f.OwnerId == owner.Id && f.IsActive).OrderBy(f => f.Name).ToListAsync(ct);
        return rows.Select(ToFixedAssetDto).ToList();
    }

    public async Task<FixedAssetDto> CreateFixedAssetAsync(FixedAssetWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Name)) throw new DomainException("Asset name is required.");

        var ccy = MoneyMapping.ParseCurrency(request.Currency, owner.BaseCurrency);
        var asset = new FixedAsset
        {
            OwnerId = owner.Id,
            Name = request.Name.Trim(),
            Category = string.IsNullOrWhiteSpace(request.Category) ? "Equipment" : request.Category.Trim(),
            PurchasePriceMinor = Money.FromMajor(request.PurchasePrice, ccy).MinorUnits,
            CurrentValuationMinor = Money.FromMajor(request.CurrentValuation, ccy).MinorUnits,
            Currency = ccy,
            PurchaseDate = request.PurchaseDate,
            UsefulLifeMonths = request.UsefulLifeMonths > 0 ? request.UsefulLifeMonths : 36,
            SalvageValueMinor = Money.FromMajor(request.SalvageValue, ccy).MinorUnits,
            Notes = request.Notes,
            IncludeInNetWorth = request.IncludeInNetWorth,
            IsActive = true
        };

        db.FixedAssets.Add(asset);
        await tenant.AuditAsync(owner.Id, "create", "FixedAsset", asset.Id, $"Added fixed asset {asset.Name}.", ct);
        await db.SaveChangesAsync(ct);
        return ToFixedAssetDto(asset);
    }

    public async Task UpdateFixedAssetAsync(Guid id, FixedAssetWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var asset = await db.FixedAssets.SingleOrDefaultAsync(f => f.Id == id && f.OwnerId == owner.Id, ct)
                    ?? throw new DomainException("Fixed asset not found.");

        var ccy = MoneyMapping.ParseCurrency(request.Currency, asset.Currency);
        asset.Name = request.Name.Trim();
        asset.Category = request.Category.Trim();
        asset.PurchasePriceMinor = Money.FromMajor(request.PurchasePrice, ccy).MinorUnits;
        asset.CurrentValuationMinor = Money.FromMajor(request.CurrentValuation, ccy).MinorUnits;
        asset.Currency = ccy;
        asset.PurchaseDate = request.PurchaseDate;
        asset.UsefulLifeMonths = request.UsefulLifeMonths > 0 ? request.UsefulLifeMonths : 36;
        asset.SalvageValueMinor = Money.FromMajor(request.SalvageValue, ccy).MinorUnits;
        asset.Notes = request.Notes;
        asset.IncludeInNetWorth = request.IncludeInNetWorth;
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteFixedAssetAsync(Guid id, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var asset = await db.FixedAssets.SingleOrDefaultAsync(f => f.Id == id && f.OwnerId == owner.Id, ct)
                    ?? throw new DomainException("Fixed asset not found.");
        db.FixedAssets.Remove(asset);
        await db.SaveChangesAsync(ct);
    }

    // Multi-Currency Exchange Rates
    public async Task<IReadOnlyList<ExchangeRateDto>> ExchangeRatesAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var rows = await db.ExchangeRates.AsNoTracking()
            .Where(r => r.OwnerId == owner.Id)
            .OrderByDescending(r => r.AsOf)
            .ThenByDescending(r => r.RecordedAtUtc)
            .ToListAsync(ct);

        return rows.Select(r => new ExchangeRateDto(r.From.Value, r.To.Value, r.Rate, r.AsOf, r.Source)).ToList();
    }

    public async Task AddExchangeRateAsync(string from, string to, decimal rate, DateOnly asOf, string source, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        if (rate <= 0) throw new DomainException("An FX rate must be a positive number you actually observed.");

        var fromCcy = MoneyMapping.ParseCurrency(from);
        var toCcy = MoneyMapping.ParseCurrency(to);
        if (fromCcy == toCcy) throw new DomainException("Source and target currencies must be different.");

        db.ExchangeRates.Add(new ExchangeRate
        {
            OwnerId = owner.Id,
            From = fromCcy,
            To = toCcy,
            Rate = rate,
            AsOf = asOf,
            Source = string.IsNullOrWhiteSpace(source) ? "manual" : source.Trim()
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ExchangeRateDto>> SyncRatesAsync(SyncRatesRequest? request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var baseCcy = MoneyMapping.ParseCurrency(request?.BaseCurrency, owner.BaseCurrency);
        var today = MoneyMapping.Today();

        var foreignCurrencies = new HashSet<CurrencyCode>();
        if (request?.TargetCurrencies is { Count: > 0 })
        {
            foreach (var raw in request.TargetCurrencies)
            {
                if (CurrencyCode.TryParse(raw, out var parsed) && parsed != baseCcy)
                    foreignCurrencies.Add(parsed);
            }
        }
        else
        {
            var accCcys = await db.Accounts.AsNoTracking().Where(a => a.OwnerId == owner.Id && a.IsActive).Select(a => a.Currency).ToListAsync(ct);
            var holdCcys = await db.Holdings.AsNoTracking().Where(h => h.OwnerId == owner.Id).Select(h => h.Currency).ToListAsync(ct);
            var liabCcys = await db.Liabilities.AsNoTracking().Where(l => l.OwnerId == owner.Id && l.IsActive).Select(l => l.Currency).ToListAsync(ct);
            foreach (var c in accCcys.Concat(holdCcys).Concat(liabCcys))
            {
                if (c != baseCcy) foreignCurrencies.Add(c);
            }
            if (foreignCurrencies.Count == 0)
            {
                foreach (var common in new[] { CurrencyCode.Usd, CurrencyCode.Eur, CurrencyCode.Gbp })
                {
                    if (common != baseCcy) foreignCurrencies.Add(common);
                }
            }
        }

        var fetched = await fxRates.FetchLatestRatesAsync(baseCcy, ct)
            ?? throw new DomainException($"Published FX rates for {baseCcy} are currently unavailable. Enter rates manually instead.");

        var synced = new List<ExchangeRateDto>();
        foreach (var foreign in foreignCurrencies)
        {
            var lookupKey = foreign.Value is "USDT" or "USDC" ? "USD" : foreign.Value;
            if (!fetched.Rates.TryGetValue(lookupKey, out var baseToForeign) || baseToForeign <= 0) continue;

            // Store foreign -> baseCcy directly (so 1 foreign = rate baseCcy)
            var foreignToBase = decimal.Round(1m / baseToForeign, 6, MidpointRounding.AwayFromZero);
            var existing = await db.ExchangeRates.FirstOrDefaultAsync(r =>
                r.OwnerId == owner.Id && r.From == foreign && r.To == baseCcy && r.AsOf == today && r.Source == FxRateClient.SourceName, ct);

            if (existing is null)
            {
                db.ExchangeRates.Add(new ExchangeRate
                {
                    OwnerId = owner.Id,
                    From = foreign,
                    To = baseCcy,
                    Rate = foreignToBase,
                    AsOf = today,
                    Source = FxRateClient.SourceName
                });
            }
            else
            {
                existing.Rate = foreignToBase;
                existing.RecordedAtUtc = DateTime.UtcNow;
            }

            synced.Add(new ExchangeRateDto(foreign.Value, baseCcy.Value, foreignToBase, today, FxRateClient.SourceName));
        }

        await db.SaveChangesAsync(ct);
        return synced;
    }

    // Pension & Retirement
    public async Task<PensionDto> PensionAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var pension = await db.Pensions.AsNoTracking().FirstOrDefaultAsync(p => p.OwnerId == owner.Id, ct);
        if (pension?.CurrentBalanceMinor is null)
        {
            return new PensionDto(
                MoneyDto.Unknown("Retirement / pension balance is unknown until recorded.", owner.BaseCurrency),
                null, null, "Pension balance is unrecorded.");
        }

        return new PensionDto(
            MoneyDto.Of(pension.CurrentBalanceMinor.Value, pension.Currency, pension.Provenance),
            pension.EmployeeContributionMinor is null ? null : MoneyDto.Of(pension.EmployeeContributionMinor.Value, pension.Currency, Provenance.Confirmed),
            pension.EmployerContributionMinor is null ? null : MoneyDto.Of(pension.EmployerContributionMinor.Value, pension.Currency, Provenance.Confirmed),
            pension.Provenance == Provenance.Confirmed ? "Retirement figures are as entered." : "Last-known retirement balance.");
    }

    public async Task UpdatePensionAsync(decimal? balance, decimal? employee, decimal? employer, int? retirementAge, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var pension = await db.Pensions.FirstOrDefaultAsync(p => p.OwnerId == owner.Id, ct);
        if (pension is null)
        {
            pension = new PensionAccount { OwnerId = owner.Id, Currency = owner.BaseCurrency };
            db.Pensions.Add(pension);
        }

        pension.Currency = owner.BaseCurrency;
        pension.CurrentBalanceMinor = balance is null ? null : Money.FromMajor(balance.Value, owner.BaseCurrency).MinorUnits;
        pension.EmployeeContributionMinor = employee is null ? null : Money.FromMajor(employee.Value, owner.BaseCurrency).MinorUnits;
        pension.EmployerContributionMinor = employer is null ? null : Money.FromMajor(employer.Value, owner.BaseCurrency).MinorUnits;
        pension.RetirementAge = retirementAge;
        pension.Provenance = balance is null ? Provenance.Unknown : Provenance.Confirmed;
        await db.SaveChangesAsync(ct);
    }

    public async Task<RetirementDto> RetirementAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var assumptions = await db.RetirementAssumptions.FirstOrDefaultAsync(r => r.OwnerId == owner.Id, ct);
        if (assumptions is null)
        {
            assumptions = new RetirementAssumption { OwnerId = owner.Id };
            db.RetirementAssumptions.Add(assumptions);
            await db.SaveChangesAsync(ct);
        }

        var invested = await db.Holdings.AsNoTracking()
            .Where(h => h.OwnerId == owner.Id && h.IncludeInNetWorth && !h.IsExpectedReceivable && h.Provenance == Provenance.Confirmed && h.Currency == owner.BaseCurrency)
            .SumAsync(h => (long?)h.AmountMinor, ct) ?? 0;

        var scenarios = RetirementCalculator.Project(
            assumptions.CurrentAge ?? owner.Age,
            assumptions.RetirementAge,
            invested == 0 ? null : invested,
            assumptions.InvestmentsConfirmed,
            assumptions.MonthlyContributionMinor,
            assumptions.ConservativeReturn,
            assumptions.BaseReturn,
            assumptions.AggressiveReturn,
            assumptions.Inflation,
            owner.BaseCurrency);

        return new RetirementDto(
            scenarios[0].Sentence,
            scenarios.Select(s => new RetirementScenarioDto(
                s.Name, s.Sentence,
                s.FutureValueMinor is null ? null : MoneyDto.Estimate(s.FutureValueMinor.Value, owner.BaseCurrency, s.Sentence))).ToList());
    }

    public async Task UpdateRetirementAsync(RetirementAssumption patch, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var row = await db.RetirementAssumptions.FirstOrDefaultAsync(r => r.OwnerId == owner.Id, ct);
        if (row is null)
        {
            row = new RetirementAssumption { OwnerId = owner.Id };
            db.RetirementAssumptions.Add(row);
        }

        row.CurrentAge = patch.CurrentAge;
        row.RetirementAge = patch.RetirementAge;
        row.MonthlyContributionMinor = patch.MonthlyContributionMinor;
        row.ConservativeReturn = patch.ConservativeReturn;
        row.BaseReturn = patch.BaseReturn;
        row.AggressiveReturn = patch.AggressiveReturn;
        row.Inflation = patch.Inflation;
        row.DesiredAnnualSpendingMinor = patch.DesiredAnnualSpendingMinor;
        row.WithdrawalRate = patch.WithdrawalRate;
        row.InvestmentsConfirmed = patch.InvestmentsConfirmed;
        owner.Age = patch.CurrentAge;
        await db.SaveChangesAsync(ct);
    }

    private static HoldingDto ToHoldingDto(Holding h)
    {
        decimal? pnl = null;
        if (h.UnitsHeld.HasValue && h.CurrentUnitPrice.HasValue && h.CostBasisMajor.HasValue)
        {
            pnl = (h.UnitsHeld.Value * h.CurrentUnitPrice.Value) - (h.UnitsHeld.Value * h.CostBasisMajor.Value);
        }

        return new HoldingDto(
            h.Id,
            h.Slug,
            h.Name,
            h.Currency.Value,
            h.Provenance == Provenance.Unknown
                ? MoneyDto.Unknown(h.StatusNote, h.Currency)
                : MoneyDto.Of(h.AmountMinor, h.Currency, h.Provenance, h.AsOf),
            h.Liquidity, h.Purpose, h.StatusNote, h.IsExpectedReceivable,
            h.AccountId, h.UnitsHeld, h.CostBasisMajor, h.CurrentUnitPrice, h.Symbol, h.AssetClass, pnl);
    }

    private static FixedAssetDto ToFixedAssetDto(FixedAsset f) =>
        new(f.Id, f.Name, f.Category, f.Currency.Value,
            MoneyDto.Of(f.PurchasePriceMinor, f.Currency, Provenance.Confirmed),
            MoneyDto.Of(f.CurrentValuationMinor, f.Currency, Provenance.Confirmed),
            f.PurchaseDate, f.UsefulLifeMonths,
            MoneyDto.Of(f.SalvageValueMinor, f.Currency, Provenance.Confirmed),
            f.Notes, f.IncludeInNetWorth, f.IsActive);
}
