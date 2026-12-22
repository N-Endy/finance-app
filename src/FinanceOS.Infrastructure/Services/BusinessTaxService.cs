using System.Text.Json;
using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using FinanceOS.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceOS.Infrastructure.Services;

public sealed class BusinessTaxService(
    FinanceDbContext db,
    TenantAccessor tenant)
{
    public async Task<IReadOnlyList<BusinessDto>> BusinessesAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var businesses = await db.Businesses.AsNoTracking()
            .Where(b => b.OwnerId == owner.Id && b.IsActive)
            .OrderBy(b => b.Name)
            .ToListAsync(ct);

        var list = new List<BusinessDto>(businesses.Count);
        foreach (var b in businesses)
        {
            list.Add(await CalculateBusinessDtoAsync(owner, b, ct));
        }
        return list;
    }

    public async Task<BusinessDto?> BusinessBySlugAsync(string slug, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var business = await db.Businesses.AsNoTracking().FirstOrDefaultAsync(b => b.OwnerId == owner.Id && b.Slug == slug, ct);
        return business is null ? null : await CalculateBusinessDtoAsync(owner, business, ct);
    }

    public async Task<BusinessDto?> PrimaryBusinessAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var business = await db.Businesses.AsNoTracking()
            .Where(b => b.OwnerId == owner.Id && b.IsActive)
            .OrderBy(b => b.Name)
            .FirstOrDefaultAsync(ct);
        return business is null ? null : await CalculateBusinessDtoAsync(owner, business, ct);
    }

    public async Task<BusinessDto> CreateBusinessAsync(BusinessWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Name)) throw new DomainException("Business name is required.");
        if (request.ReinvestPercent + request.PersonalPercent != 100 && (request.ReinvestPercent > 0 || request.PersonalPercent > 0))
            throw new DomainException("Reinvestment and personal percentages must add to 100.");

        var slug = string.IsNullOrWhiteSpace(request.Slug)
            ? MoneyMapping.Slugify(request.Name, "business")
            : MoneyMapping.Slugify(request.Slug, "business");

        if (await db.Businesses.AnyAsync(b => b.OwnerId == owner.Id && b.Slug == slug, ct))
        {
            throw new DomainException($"A business with identifier '{slug}' already exists.");
        }

        var ccy = MoneyMapping.ParseCurrency(request.Currency, owner.BaseCurrency);
        var business = new Business
        {
            OwnerId = owner.Id,
            Slug = slug,
            Name = request.Name.Trim(),
            Description = request.Description?.Trim(),
            Currency = ccy,
            ReinvestPercent = request.ReinvestPercent > 0 || request.PersonalPercent > 0 ? request.ReinvestPercent : 70,
            PersonalPercent = request.ReinvestPercent > 0 || request.PersonalPercent > 0 ? request.PersonalPercent : 30,
            IsActive = true,
            BaselineCostsJson = "[]"
        };

        db.Businesses.Add(business);
        await tenant.AuditAsync(owner.Id, "create", "Business", business.Id, $"Created business {business.Name} ({ccy}).", ct);
        await db.SaveChangesAsync(ct);
        return await CalculateBusinessDtoAsync(owner, business, ct);
    }

    public async Task DeleteBusinessAsync(string slug, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var business = await db.Businesses.FirstOrDefaultAsync(b => b.OwnerId == owner.Id && b.Slug == slug, ct)
                       ?? throw new DomainException($"Business '{slug}' was not found.");
        business.IsActive = false;
        await tenant.AuditAsync(owner.Id, "archive", "Business", business.Id, $"Archived business {business.Name}.", ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<BusinessDto> LogBusinessTransactionAsync(string slug, BusinessTransactionRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var business = await db.Businesses.FirstOrDefaultAsync(b => b.OwnerId == owner.Id && b.Slug == slug, ct)
                       ?? throw new DomainException($"Business '{slug}' was not found.");
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.OwnerId == owner.Id && a.Id == request.AccountId, ct)
                      ?? throw new DomainException("Selected payment account does not exist in your workspace.");

        var currency = MoneyMapping.ParseCurrency(request.Currency, business.Currency);
        var amount = Money.FromMajor(request.Amount, currency);
        if (amount.MinorUnits <= 0) throw new DomainException("Transaction amount must be greater than zero.");

        var isRevenue = request.Type.Equals("Revenue", StringComparison.OrdinalIgnoreCase) ||
                        request.Type.Equals("BusinessRevenue", StringComparison.OrdinalIgnoreCase);
        var txType = isRevenue ? TransactionType.BusinessRevenue : TransactionType.BusinessExpense;

        var catName = string.IsNullOrWhiteSpace(request.Category)
            ? (isRevenue ? "Business Revenue" : "Business Expense")
            : request.Category.Trim();
        var catSlug = $"biz-{slug}-{MoneyMapping.Slugify(catName, "item")}";

        var category = await db.Categories.FirstOrDefaultAsync(c => c.OwnerId == owner.Id && (c.Slug == catSlug || c.Name == catName), ct);
        if (category is null)
        {
            category = new Category
            {
                OwnerId = owner.Id,
                Slug = catSlug,
                Name = catName,
                IsBusiness = true
            };
            db.Categories.Add(category);
        }

        var description = string.IsNullOrWhiteSpace(request.Description)
            ? $"{business.Name} {catName}"
            : request.Description.Trim();

        var tx = new LedgerTransaction
        {
            OwnerId = owner.Id,
            Date = request.Date,
            Type = txType,
            AccountId = account.Id,
            AmountMinor = amount.MinorUnits,
            FeeMinor = 0,
            Currency = currency,
            CategoryId = category.Id,
            BusinessId = business.Id,
            Description = description,
            Notes = request.Notes?.Trim(),
            Tags = $"business,{slug},{catName.ToLowerInvariant()}",
            IsBusiness = true,
            IsTransfer = false,
            CreatedAtUtc = DateTime.UtcNow
        };

        var signed = isRevenue ? amount.MinorUnits : -amount.MinorUnits;
        tx.Postings.Add(new Posting
        {
            AccountId = account.Id,
            AmountMinor = signed,
            Currency = currency,
            Role = "primary"
        });

        db.Transactions.Add(tx);
        await tenant.AuditAsync(owner.Id, "create", "Transaction", tx.Id, $"Logged {txType} of {amount.Format()} for {business.Name}.", ct);
        await db.SaveChangesAsync(ct);

        return await CalculateBusinessDtoAsync(owner, business, ct);
    }

    public async Task<BusinessDto> UpdateBusinessBaselineLineAsync(string slug, BusinessBaselineLineRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var business = await db.Businesses.FirstOrDefaultAsync(b => b.OwnerId == owner.Id && b.Slug == slug, ct)
                       ?? throw new DomainException($"Business '{slug}' was not found.");

        var baselines = DeserializeBaselines(business.BaselineCostsJson);
        var normalized = request with { Currency = MoneyMapping.ParseCurrency(request.Currency, business.Currency).Value };

        var idx = baselines.FindIndex(b => b.Category.Equals(normalized.Category, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) baselines[idx] = normalized;
        else baselines.Add(normalized);

        business.BaselineCostsJson = JsonSerializer.Serialize(baselines);
        await tenant.AuditAsync(owner.Id, "update", "BusinessBaseline", business.Id, $"Updated baseline cost for {business.Name} line {normalized.Category}.", ct);
        await db.SaveChangesAsync(ct);

        return await CalculateBusinessDtoAsync(owner, business, ct);
    }

    public async Task<BusinessDto> UpdateBusinessBaselineAsync(string slug, List<BusinessBaselineLineRequest> request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var business = await db.Businesses.FirstOrDefaultAsync(b => b.OwnerId == owner.Id && b.Slug == slug, ct)
                       ?? throw new DomainException($"Business '{slug}' was not found.");

        var normalized = request.Select(r => r with { Currency = MoneyMapping.ParseCurrency(r.Currency, business.Currency).Value }).ToList();
        business.BaselineCostsJson = JsonSerializer.Serialize(normalized);
        await tenant.AuditAsync(owner.Id, "update", "BusinessBaseline", business.Id, $"Updated all baseline costs for {business.Name}.", ct);
        await db.SaveChangesAsync(ct);

        return await CalculateBusinessDtoAsync(owner, business, ct);
    }

    public async Task UpdateBusinessSplitAsync(string slug, int reinvest, int personal, CancellationToken ct)
    {
        if (reinvest + personal != 100) throw new DomainException("Reinvestment and personal percentages must add to 100.");
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var business = await db.Businesses.SingleOrDefaultAsync(b => b.OwnerId == owner.Id && b.Slug == slug, ct)
                       ?? throw new DomainException($"Business '{slug}' was not found.");
        business.ReinvestPercent = reinvest;
        business.PersonalPercent = personal;
        await db.SaveChangesAsync(ct);
    }

    public async Task<TaxReserveStatusDto> GetTaxReserveStatusAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var ccy = owner.BaseCurrency;
        var today = MoneyMapping.Today();
        var yearStart = new DateOnly(today.Year, 1, 1);

        // Strictly count ONLY BusinessRevenue (never BusinessExpense!)
        var grossRevenueMinor = await db.Transactions.AsNoTracking()
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= yearStart && t.Type == TransactionType.BusinessRevenue && t.Currency == ccy)
            .SumAsync(t => (long?)t.AmountMinor, ct) ?? 0L;

        var targetPercent = owner.TaxReservePercent > 0 ? owner.TaxReservePercent : 25m;
        var targetRequiredMinor = (long)decimal.Round(grossRevenueMinor * (targetPercent / 100m), 0, MidpointRounding.AwayFromZero);

        var taxEnvelopes = await db.Envelopes.AsNoTracking()
            .Where(e => e.OwnerId == owner.Id && e.IsActive && (e.Slug.Contains("tax") || e.Name.ToLower().Contains("tax")))
            .Select(e => e.Id)
            .ToListAsync(ct);

        var taxAssignedMinor = taxEnvelopes.Count == 0 ? 0L : await db.Assignments.AsNoTracking()
            .Where(a => a.OwnerId == owner.Id && taxEnvelopes.Contains(a.EnvelopeId) && a.Currency == ccy)
            .SumAsync(a => (long?)a.AmountMinor, ct) ?? 0L;

        var taxSpentMinor = taxEnvelopes.Count == 0 ? 0L : await db.Transactions.AsNoTracking()
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.EnvelopeId.HasValue && taxEnvelopes.Contains(t.EnvelopeId.Value) && t.Type == TransactionType.Expense && t.Currency == ccy)
            .SumAsync(t => (long?)t.AmountMinor, ct) ?? 0L;

        var taxVaultMinor = Math.Max(0L, taxAssignedMinor - taxSpentMinor);
        var diffMinor = taxVaultMinor - targetRequiredMinor;
        var isAdequate = diffMinor >= 0;

        var nextDeadline = ResolveNextTaxDeadline(owner, today);
        var daysUntil = Math.Max(0, nextDeadline.DayNumber - today.DayNumber);

        var guidance = grossRevenueMinor == 0
            ? $"No YTD business revenue recorded yet. Your configured {targetPercent:0.#}% tax reserve rule will calculate obligations automatically when revenue is logged."
            : isAdequate
                ? $"Tax Reserve Vault is fully funded with a {Money.FromMajor(diffMinor / 100m, ccy).Format()} surplus ahead of {nextDeadline:MMM d, yyyy}."
                : $"Tax Reserve is underfunded by {Money.FromMajor(Math.Abs(diffMinor) / 100m, ccy).Format()}. Assign funds into your Tax Reserve envelope before {nextDeadline:MMM d, yyyy} ({daysUntil} days remaining).";

        return new TaxReserveStatusDto(
            MoneyDto.Of(grossRevenueMinor, ccy, Provenance.Confirmed),
            targetPercent,
            owner.TaxSchedule,
            MoneyDto.Of(targetRequiredMinor, ccy, Provenance.Confirmed),
            MoneyDto.Of(taxVaultMinor, ccy, Provenance.Confirmed),
            MoneyDto.Of(diffMinor, ccy, Provenance.Confirmed),
            isAdequate,
            nextDeadline,
            daysUntil,
            guidance);
    }

    public async Task<TaxReserveStatusDto> UpdateTaxSettingsAsync(UpdateTaxSettingsRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        if (request.TargetReservePercent is < 0 or > 80)
            throw new DomainException("Tax reserve percentage must be between 0% and 80%.");

        owner.TaxReservePercent = request.TargetReservePercent;
        owner.TaxSchedule = string.IsNullOrWhiteSpace(request.TaxSchedule) ? "Quarterly" : request.TaxSchedule.Trim();
        owner.NextTaxDeadline = request.NextTaxDeadline;
        await db.SaveChangesAsync(ct);
        return await GetTaxReserveStatusAsync(ct);
    }

    private async Task<BusinessDto> CalculateBusinessDtoAsync(Owner owner, Business business, CancellationToken ct)
    {
        var ccy = business.Currency;
        var txs = await db.Transactions.AsNoTracking()
            .Include(t => t.Category)
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.BusinessId == business.Id)
            .ToListAsync(ct);

        var revenue = txs.Where(t => t.Type == TransactionType.BusinessRevenue).Sum(t => t.AmountMinor);
        var expenses = txs.Where(t => t.Type is TransactionType.BusinessExpense or TransactionType.Expense).Sum(t => t.AmountMinor);

        var baselines = DeserializeBaselines(business.BaselineCostsJson);
        var lines = new List<BusinessLineDto>();
        long baselineExpensesSum = 0;

        var txGroups = txs.Where(t => t.Type != TransactionType.BusinessRevenue)
            .GroupBy(t => t.Category?.Name ?? "Other")
            .ToDictionary(g => g.Key, g => g.Sum(x => x.AmountMinor), StringComparer.OrdinalIgnoreCase);

        var processedCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in baselines)
        {
            processedCategories.Add(b.Category);
            var lineCcy = MoneyMapping.ParseCurrency(b.Currency, ccy);
            if (txGroups.TryGetValue(b.Category, out var txSum))
            {
                lines.Add(new BusinessLineDto(b.Category, MoneyDto.Of(txSum, ccy, Provenance.Confirmed)));
            }
            else
            {
                var minor = Money.FromMajor(b.AmountMajor, lineCcy).MinorUnits;
                if (lineCcy == ccy) baselineExpensesSum += minor;
                if (minor > 0)
                {
                    var prov = Enum.TryParse<Provenance>(b.Provenance, true, out var p) ? p : Provenance.Estimate;
                    lines.Add(new BusinessLineDto(b.Category, MoneyDto.Of(minor, lineCcy, prov, asOf: null, needed: b.Notes)));
                }
                else
                {
                    lines.Add(new BusinessLineDto(b.Category, MoneyDto.Unknown(b.Notes ?? $"Enter the actual {b.Category} cost.", lineCcy)));
                }
            }
        }

        foreach (var (cat, sum) in txGroups)
        {
            if (!processedCategories.Contains(cat))
            {
                lines.Add(new BusinessLineDto(cat, MoneyDto.Of(sum, ccy, Provenance.Confirmed)));
            }
        }

        var totalExpensesMinor = expenses > 0 ? expenses : baselineExpensesSum;
        var expensesDto = expenses > 0
            ? MoneyDto.Of(expenses, ccy, Provenance.Confirmed)
            : (baselineExpensesSum > 0
                ? MoneyDto.Of(baselineExpensesSum, ccy, Provenance.Estimate, asOf: null, needed: "Calculated from configured baseline costs.")
                : MoneyDto.Unknown($"No confirmed {business.Name} expenses have been entered yet.", ccy));

        var netMinor = revenue - totalExpensesMinor;
        var netDto = expenses == 0 && revenue == 0 && baselineExpensesSum == 0
            ? MoneyDto.Unknown("Net result is UNKNOWN until actual costs and revenue are entered.", ccy)
            : MoneyDto.Of(netMinor, ccy, expenses > 0 || revenue > 0 ? Provenance.Confirmed : Provenance.Estimate);

        return new BusinessDto(
            business.Id,
            business.Slug,
            business.Name,
            business.Description,
            ccy.Value,
            MoneyDto.Of(revenue, ccy, Provenance.Confirmed),
            expensesDto,
            netDto,
            business.ReinvestPercent,
            business.PersonalPercent,
            business.IsActive,
            lines);
    }

    private static DateOnly ResolveNextTaxDeadline(Owner owner, DateOnly today)
    {
        if (owner.NextTaxDeadline.HasValue && owner.NextTaxDeadline.Value >= today)
        {
            return owner.NextTaxDeadline.Value;
        }

        return owner.TaxSchedule.ToLowerInvariant() switch
        {
            "monthly" => new DateOnly(today.Year, today.Month, 1).AddMonths(1).AddDays(14),
            "annual" => today < new DateOnly(today.Year, 4, 15)
                ? new DateOnly(today.Year, 4, 15)
                : new DateOnly(today.Year + 1, 4, 15),
            _ => today < new DateOnly(today.Year, 4, 15) ? new DateOnly(today.Year, 4, 15)
                : today < new DateOnly(today.Year, 6, 15) ? new DateOnly(today.Year, 6, 15)
                : today < new DateOnly(today.Year, 9, 15) ? new DateOnly(today.Year, 9, 15)
                : new DateOnly(today.Year + 1, 1, 15)
        };
    }

    private static List<BusinessBaselineLineRequest> DeserializeBaselines(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<BusinessBaselineLineRequest>>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }
}
