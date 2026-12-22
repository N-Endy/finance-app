using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using FinanceOS.Domain.Services;
using FinanceOS.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceOS.Infrastructure.Services;

public sealed class DebtService(
    FinanceDbContext db,
    TenantAccessor tenant)
{
    public async Task<IReadOnlyList<LiabilityDto>> LiabilitiesAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var rows = await db.Liabilities.AsNoTracking()
            .Where(l => l.OwnerId == owner.Id && l.IsActive)
            .OrderBy(l => l.Name)
            .ToListAsync(ct);
        return rows.Select(ToLiabilityDto).ToList();
    }

    public async Task<LiabilityDto> CreateLiabilityAsync(LiabilityWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        if (string.IsNullOrWhiteSpace(request.Name)) throw new DomainException("Liability name is required.");

        var ccy = MoneyMapping.ParseCurrency(request.Currency, owner.BaseCurrency);
        var slug = string.IsNullOrWhiteSpace(request.Slug)
            ? MoneyMapping.Slugify(request.Name, "liability")
            : MoneyMapping.Slugify(request.Slug, "liability");

        var count = await db.Liabilities.CountAsync(l => l.OwnerId == owner.Id && l.Slug.StartsWith(slug), ct);
        if (count > 0) slug = $"{slug}-{count + 1}";

        var liability = new Liability
        {
            OwnerId = owner.Id,
            Slug = slug,
            Name = request.Name.Trim(),
            Lender = string.IsNullOrWhiteSpace(request.Lender) ? "Direct" : request.Lender.Trim(),
            PrincipalMinor = Money.FromMajor(Math.Max(0, request.Principal), ccy).MinorUnits,
            BalanceMinor = Money.FromMajor(Math.Max(0, request.Balance), ccy).MinorUnits,
            Currency = ccy,
            InterestRatePercent = Math.Max(0, request.InterestRatePercent),
            MonthlyPaymentMinor = Money.FromMajor(Math.Max(0, request.MonthlyPayment), ccy).MinorUnits,
            DueDate = request.DueDate,
            Notes = request.Notes,
            Provenance = Provenance.Confirmed,
            IsActive = true
        };

        db.Liabilities.Add(liability);
        await tenant.AuditAsync(owner.Id, "create", "Liability", liability.Id, $"Recorded liability {liability.Name} ({ccy}).", ct);
        await db.SaveChangesAsync(ct);
        return ToLiabilityDto(liability);
    }

    public async Task UpdateLiabilityAsync(Guid id, decimal balance, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var liability = await db.Liabilities.SingleOrDefaultAsync(l => l.Id == id && l.OwnerId == owner.Id, ct)
                        ?? throw new DomainException("Liability not found.");

        liability.BalanceMinor = Money.FromMajor(Math.Max(0, balance), liability.Currency).MinorUnits;
        if (liability.BalanceMinor <= 0) liability.IsActive = false;
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteLiabilityAsync(Guid id, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var liability = await db.Liabilities.SingleOrDefaultAsync(l => l.Id == id && l.OwnerId == owner.Id, ct)
                        ?? throw new DomainException("Liability not found.");
        db.Liabilities.Remove(liability);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<CounterpartyLoanDto>> CounterpartyLoansAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var rows = await db.CounterpartyLoans.AsNoTracking()
            .Where(l => l.OwnerId == owner.Id && l.IsActive)
            .OrderByDescending(l => l.LentDate)
            .ToListAsync(ct);
        return rows.Select(ToLoanDto).ToList();
    }

    public async Task<CounterpartyLoanDto> CreateCounterpartyLoanAsync(CounterpartyLoanWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        if (string.IsNullOrWhiteSpace(request.BorrowerName)) throw new DomainException("Borrower name is required.");

        var ccy = MoneyMapping.ParseCurrency(request.Currency, owner.BaseCurrency);
        var loan = new CounterpartyLoan
        {
            OwnerId = owner.Id,
            BorrowerName = request.BorrowerName.Trim(),
            AmountMinor = Money.FromMajor(Math.Max(0, request.Amount), ccy).MinorUnits,
            BalanceRemainingMinor = Money.FromMajor(Math.Max(0, request.BalanceRemaining), ccy).MinorUnits,
            Currency = ccy,
            LentDate = request.LentDate,
            ExpectedRepaymentDate = request.ExpectedRepaymentDate,
            Notes = request.Notes,
            Status = "Active",
            IsActive = true
        };

        db.CounterpartyLoans.Add(loan);
        await tenant.AuditAsync(owner.Id, "create", "CounterpartyLoan", loan.Id, $"Recorded loan to {loan.BorrowerName} ({ccy}).", ct);
        await db.SaveChangesAsync(ct);
        return ToLoanDto(loan);
    }

    public async Task UpdateCounterpartyLoanAsync(Guid id, decimal balanceRemaining, string status, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var loan = await db.CounterpartyLoans.SingleOrDefaultAsync(l => l.Id == id && l.OwnerId == owner.Id, ct)
                   ?? throw new DomainException("Counterparty loan not found.");

        loan.BalanceRemainingMinor = Money.FromMajor(Math.Max(0, balanceRemaining), loan.Currency).MinorUnits;
        loan.Status = string.IsNullOrWhiteSpace(status) ? loan.Status : status.Trim();
        if (loan.BalanceRemainingMinor <= 0 || loan.Status.Equals("Repaid", StringComparison.OrdinalIgnoreCase))
        {
            loan.IsActive = false;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<DebtPayoffSimulationDto> SimulateDebtPayoffAsync(decimal extraMonthly, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var ccy = owner.BaseCurrency;
        var allLiabilities = await db.Liabilities.AsNoTracking()
            .Where(l => l.OwnerId == owner.Id && l.IsActive && l.BalanceMinor > 0)
            .ToListAsync(ct);

        var rates = await db.ExchangeRates.AsNoTracking().Where(r => r.OwnerId == owner.Id).ToListAsync(ct);

        // Convert multi-currency liabilities into baseCurrency only if FX rate is recorded; otherwise include baseCurrency liabilities.
        var normalized = new List<(Liability Source, long BalanceBase, long MinPayBase)>();
        foreach (var l in allLiabilities)
        {
            if (l.Currency == ccy)
            {
                var minPay = l.MonthlyPaymentMinor > 0 ? l.MonthlyPaymentMinor : (long)(l.BalanceMinor * 0.03m);
                normalized.Add((l, l.BalanceMinor, Math.Max(100, minPay)));
            }
            else if (FxConverter.FindRate(rates, l.Currency, ccy) is { } fx)
            {
                var balBase = (long)decimal.Round(l.BalanceMinor * fx.Rate, 0, MidpointRounding.AwayFromZero);
                var minPayOrig = l.MonthlyPaymentMinor > 0 ? l.MonthlyPaymentMinor : (long)(l.BalanceMinor * 0.03m);
                var minPayBase = (long)decimal.Round(minPayOrig * fx.Rate, 0, MidpointRounding.AwayFromZero);
                normalized.Add((l, balBase, Math.Max(100, minPayBase)));
            }
        }

        var totalDebtMinor = normalized.Sum(x => x.BalanceBase);
        var baselineMonthlyMinor = normalized.Sum(x => x.MinPayBase);
        var extraMinor = Money.FromMajor(Math.Max(0, extraMonthly), ccy).MinorUnits;
        var totalMonthlyPoolMinor = baselineMonthlyMinor + extraMinor;

        if (normalized.Count == 0 || totalDebtMinor <= 0)
        {
            var empty = new DebtStrategyResultDto("None", 0, MoneyMapping.Today(), MoneyDto.Of(0, ccy, Provenance.Confirmed), MoneyDto.Of(0, ccy, Provenance.Confirmed), []);
            return new DebtPayoffSimulationDto(
                MoneyDto.Of(0, ccy, Provenance.Confirmed),
                MoneyDto.Of(0, ccy, Provenance.Confirmed),
                MoneyDto.Of(extraMinor, ccy, Provenance.Confirmed),
                MoneyDto.Of(extraMinor, ccy, Provenance.Confirmed),
                empty, empty,
                MoneyDto.Of(0, ccy, Provenance.Confirmed),
                0,
                "You have no active debts in your base currency (or converted via FX). Your balance sheet is debt-free.");
        }

        DebtStrategyResultDto RunStrategy(string name, List<(Liability Source, long BalanceBase, long MinPayBase)> ordered)
        {
            var debts = ordered.Select(x => new SimDebt(
                x.Source.Id, x.Source.Name, x.Source.Lender, x.Source.InterestRatePercent,
                x.BalanceBase, x.BalanceBase, x.MinPayBase, 0m, 0)).ToList();

            var currentPool = (decimal)totalMonthlyPoolMinor;
            var month = 0;
            const int maxMonths = 360;
            var today = MoneyMapping.Today();

            while (debts.Any(d => d.Balance > 0) && month < maxMonths)
            {
                month++;
                for (var i = 0; i < debts.Count; i++)
                {
                    var d = debts[i];
                    if (d.Balance <= 0) continue;
                    var monthlyRate = d.Apr / 100m / 12m;
                    var interest = Math.Round(d.Balance * monthlyRate, 2);
                    debts[i] = d with { Balance = d.Balance + interest, TotalInterest = d.TotalInterest + interest };
                }

                var unallocated = currentPool;
                for (var i = 0; i < debts.Count; i++)
                {
                    var d = debts[i];
                    if (d.Balance <= 0) continue;
                    var pay = Math.Min(d.Balance, d.MinPay);
                    debts[i] = d with { Balance = d.Balance - pay };
                    unallocated -= pay;
                    if (debts[i].Balance <= 0 && debts[i].EliminatedMonth == 0)
                        debts[i] = debts[i] with { EliminatedMonth = month };
                }

                for (var i = 0; i < debts.Count; i++)
                {
                    var d = debts[i];
                    if (d.Balance <= 0) continue;
                    var extra = Math.Min(d.Balance, unallocated);
                    debts[i] = d with { Balance = d.Balance - extra };
                    unallocated -= extra;
                    if (debts[i].Balance <= 0 && debts[i].EliminatedMonth == 0)
                        debts[i] = debts[i] with { EliminatedMonth = month };
                    if (unallocated <= 0) break;
                }
            }

            var steps = debts.Select(d => new DebtPayoffStepDto(
                d.Id, d.Name, d.Lender,
                MoneyDto.Of(d.StartingBalance, ccy, Provenance.Confirmed),
                d.Apr,
                d.EliminatedMonth > 0 ? d.EliminatedMonth : month,
                today.AddMonths(d.EliminatedMonth > 0 ? d.EliminatedMonth : month),
                MoneyDto.Of((long)d.TotalInterest, ccy, Provenance.Confirmed))).ToList();

            var totalInterestPaid = (long)debts.Sum(d => d.TotalInterest);
            return new DebtStrategyResultDto(
                name, month, today.AddMonths(month),
                MoneyDto.Of(totalInterestPaid, ccy, Provenance.Confirmed),
                MoneyDto.Of((long)currentPool, ccy, Provenance.Confirmed),
                steps);
        }

        var snowball = RunStrategy("Snowball", normalized.OrderBy(x => x.BalanceBase).ToList());
        var avalanche = RunStrategy("Avalanche", normalized.OrderByDescending(x => x.Source.InterestRatePercent).ToList());

        var interestSavedMinor = Math.Max(0, (snowball.TotalInterestPaid.Minor ?? 0) - (avalanche.TotalInterestPaid.Minor ?? 0));
        var monthsDiff = snowball.TotalMonthsToDebtFree - avalanche.TotalMonthsToDebtFree;

        var rec = interestSavedMinor > 0
            ? $"The Avalanche method saves {Money.FromMajor(interestSavedMinor / 100m, ccy).Format()} in interest{(monthsDiff > 0 ? $" and finishes {monthsDiff} month(s) sooner" : "")}. Choose Snowball if quick wins keep you motivated."
            : "Both strategies yield similar interest costs. Snowball is recommended for faster behavioral momentum.";

        return new DebtPayoffSimulationDto(
            MoneyDto.Of(totalDebtMinor, ccy, Provenance.Confirmed),
            MoneyDto.Of(baselineMonthlyMinor, ccy, Provenance.Confirmed),
            MoneyDto.Of(extraMinor, ccy, Provenance.Confirmed),
            MoneyDto.Of(totalMonthlyPoolMinor, ccy, Provenance.Confirmed),
            snowball, avalanche,
            MoneyDto.Of(interestSavedMinor, ccy, Provenance.Confirmed),
            monthsDiff, rec);
    }

    private sealed record SimDebt(
        Guid Id, string Name, string Lender, decimal Apr,
        long StartingBalance, decimal Balance, decimal MinPay,
        decimal TotalInterest, int EliminatedMonth);

    private static LiabilityDto ToLiabilityDto(Liability l) =>
        new(l.Id, l.Slug, l.Name, l.Lender, l.Currency.Value,
            MoneyDto.Of(l.PrincipalMinor, l.Currency, l.Provenance),
            MoneyDto.Of(l.BalanceMinor, l.Currency, l.Provenance),
            l.InterestRatePercent,
            MoneyDto.Of(l.MonthlyPaymentMinor, l.Currency, l.Provenance),
            l.DueDate, l.Provenance.ToString().ToLowerInvariant(), l.Notes, l.IsActive);

    private static CounterpartyLoanDto ToLoanDto(CounterpartyLoan l) =>
        new(l.Id, l.BorrowerName, l.Currency.Value,
            MoneyDto.Of(l.AmountMinor, l.Currency, Provenance.Confirmed),
            MoneyDto.Of(l.BalanceRemainingMinor, l.Currency, Provenance.Confirmed),
            l.LentDate, l.ExpectedRepaymentDate, l.Status, l.Notes, l.IsActive);
}
