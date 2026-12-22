using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using FinanceOS.Domain.Services;

namespace FinanceOS.Domain.Tests;

public class FinancialEngineTests
{
    [Fact]
    public void CurrencyCode_validates_and_formats_global_iso_currencies()
    {
        Assert.Equal("USD", CurrencyCode.Parse(" usd ").Value);
        Assert.Equal("CAD", CurrencyCode.Parse("CAD").Value);
        Assert.Equal("AUD", CurrencyCode.Parse("aud").Value);
        Assert.Equal("JPY", CurrencyCode.Parse("jpy").Value);
        Assert.Equal("USDT", CurrencyCode.Parse("usdt").Value);

        Assert.Equal("$1,250.50", CurrencyCode.Usd.Format(1250.5m));
        Assert.Equal("€800.00", CurrencyCode.Eur.Format(800m));
        Assert.Equal("£50.25", CurrencyCode.Gbp.Format(50.25m));
        Assert.Equal("CA$420.00", CurrencyCode.Cad.Format(420m));
        Assert.Equal("₦10,000.00", CurrencyCode.Ngn.Format(10_000m));
        Assert.Equal("₮500.00", CurrencyCode.Usdt.Format(500m));

        Assert.Throws<DomainException>(() => CurrencyCode.Parse("12"));
        Assert.Throws<DomainException>(() => CurrencyCode.Parse("US1"));
        Assert.Throws<DomainException>(() => CurrencyCode.Parse(""));
    }

    [Fact]
    public void Over_allocation_is_a_hard_error()
    {
        var error = Assert.Throws<DomainException>(() =>
            AllocationMath.EnsureIncomeBalances(500_000, 520_000, CurrencyCode.Usd));
        Assert.Contains("RED ALERT", error.Message);
        Assert.Contains("$5,200.00", error.Message);
    }

    [Fact]
    public void Clearing_account_assignments_are_not_spendable_cash()
    {
        var assignments = new List<(string, AccountRole, bool, string, EnvelopeClass, long, CurrencyCode)>
        {
            ("Checking", AccountRole.Clearing, false, "Food", EnvelopeClass.Spend, 30_000, CurrencyCode.Usd),
            ("Checking", AccountRole.Clearing, false, "Bills", EnvelopeClass.Committed, 120_000, CurrencyCode.Usd),
            ("Vault", AccountRole.SavingsVault, false, "Emergency", EnvelopeClass.Emergency, 500_000, CurrencyCode.Usd)
        };

        var result = SpendableCalculator.FromAssignments(assignments, CurrencyCode.Usd);
        Assert.Equal(0, result.SpendableMinor);
        Assert.Contains("$0.00", result.Sentence);
    }

    [Fact]
    public void Daily_spending_spend_envelope_counts_toward_spendable()
    {
        var assignments = new List<(string, AccountRole, bool, string, EnvelopeClass, long, CurrencyCode)>
        {
            ("Chase Checking", AccountRole.DailySpending, true, "Groceries", EnvelopeClass.Spend, 45_000, CurrencyCode.Usd),
            ("Chase Checking", AccountRole.DailySpending, true, "Rent", EnvelopeClass.Committed, 150_000, CurrencyCode.Usd)
        };

        var result = SpendableCalculator.FromAssignments(assignments, CurrencyCode.Usd);
        Assert.Equal(45_000, result.SpendableMinor);
        Assert.Contains("$450.00", result.Sentence);
    }

    [Fact]
    public void Own_account_transfer_does_not_change_net_worth()
    {
        var items = new List<(string, long, CurrencyCode, Provenance, bool, bool, bool)>
        {
            ("Checking", 100_000, CurrencyCode.Eur, Provenance.Confirmed, true, false, false),
            ("Emergency Vault", 50_000, CurrencyCode.Eur, Provenance.Confirmed, true, false, false)
        };

        var before = NetWorthCalculator.Calculate(items, [], CurrencyCode.Eur);
        items[0] = ("Checking", 50_000, CurrencyCode.Eur, Provenance.Confirmed, true, false, false);
        items[1] = ("Emergency Vault", 100_000, CurrencyCode.Eur, Provenance.Confirmed, true, false, false);
        var after = NetWorthCalculator.Calculate(items, [], CurrencyCode.Eur);

        Assert.Equal(before.ResultMinor, after.ResultMinor);
        Assert.Equal(150_000, after.ResultMinor);
        Assert.Equal(CurrencyCode.Eur, after.Currency);
    }

    [Fact]
    public void Multi_currency_net_worth_never_adds_incompatible_currencies_without_fx_rate()
    {
        var items = new List<(string, long, CurrencyCode, Provenance, bool, bool, bool)>
        {
            ("Chase USD", 100_000, CurrencyCode.Usd, Provenance.Confirmed, true, false, false), // $1,000
            ("Revolut EUR", 50_000, CurrencyCode.Eur, Provenance.Confirmed, true, false, false) // €500
        };

        var withoutFx = NetWorthCalculator.Calculate(items, [], CurrencyCode.Usd);
        Assert.Equal(100_000, withoutFx.ResultMinor); // EUR excluded, NEVER added 1:1
        Assert.Contains("EUR", withoutFx.Sentence);
        Assert.Contains("no entered FX rate", withoutFx.Sentence);

        var rates = new List<ExchangeRate>
        {
            new() { From = CurrencyCode.Eur, To = CurrencyCode.Usd, Rate = 1.10m, AsOf = new DateOnly(2026, 12, 1), Source = "manual" }
        };

        var withFx = NetWorthCalculator.Calculate(items, rates, CurrencyCode.Usd);
        Assert.Equal(155_000, withFx.ResultMinor); // $1,000 + (€500 * 1.10 = $550) = $1,550
        Assert.Equal(CurrencyCode.Usd, withFx.Currency);
    }

    [Fact]
    public void Multi_currency_net_worth_supports_inverse_fx_rates_and_liabilities()
    {
        var items = new List<(string, long, CurrencyCode, Provenance, bool, bool, bool)>
        {
            ("Barclays GBP", 200_000, CurrencyCode.Gbp, Provenance.Confirmed, true, false, false), // £2,000
            ("US Card Debt", 100_000, CurrencyCode.Usd, Provenance.Confirmed, true, false, true)    // -$1,000
        };

        // Stored as GBP -> USD = 1.25; inverse USD -> GBP = 0.80
        var rates = new List<ExchangeRate>
        {
            new() { From = CurrencyCode.Gbp, To = CurrencyCode.Usd, Rate = 1.25m, AsOf = new DateOnly(2026, 12, 1), Source = "manual" }
        };

        var result = NetWorthCalculator.Calculate(items, rates, CurrencyCode.Gbp);
        // £2,000 - ($1,000 * 0.80 = £800) = £1,200
        Assert.Equal(120_000, result.ResultMinor);
        Assert.Equal(CurrencyCode.Gbp, result.Currency);
    }

    [Fact]
    public void Ledger_mismatch_is_unreconciled_in_account_currency()
    {
        var result = ReconciliationCalculator.Calculate(
            Guid.NewGuid(), "Chase Checking", CurrencyCode.Usd, 100_000, 0, 0, 0, 0, 92_500, new DateOnly(2026, 12, 1),
            Provenance.Confirmed);

        Assert.Equal(ReconciliationStatus.Unreconciled, result.Status);
        Assert.Equal(-7_500, result.DifferenceMinor);
        Assert.Contains("UNRECONCILED", result.Sentence);
        Assert.Contains("$75.00", result.Sentence);
    }

    [Fact]
    public void Missing_opening_balance_is_incomplete_not_invented()
    {
        var result = ReconciliationCalculator.Calculate(
            Guid.NewGuid(), "Main Bank", CurrencyCode.Eur, null, 50_000, 20_000, 500, 0, null, null, null);

        Assert.Equal(ReconciliationStatus.Incomplete, result.Status);
        Assert.Null(result.ExpectedClosingMinor);
        Assert.Null(result.DifferenceMinor);
    }

    [Fact]
    public void Dynamic_income_waterfall_evaluates_fixed_percent_and_remainder_lines()
    {
        var lines = new List<AllocationLine>
        {
            new() { SortOrder = 1, Name = "Rent", Kind = AllocationKind.Fixed, AmountMinor = 150_000 },
            new() { SortOrder = 2, Name = "Savings 20%", Kind = AllocationKind.Percent, Percent = 20m },
            new() { SortOrder = 3, Name = "Buffer", Kind = AllocationKind.Remainder }
        };

        var result = IncomeWaterfallCalculator.Evaluate("Salary", 500_000, CurrencyCode.Usd, lines, new Dictionary<string, long>());
        Assert.True(result.CanConfirm);
        Assert.Equal(0, result.RemainderMinor);
        Assert.Equal(150_000, result.Lines[0].AmountMinor);
        Assert.Equal(100_000, result.Lines[1].AmountMinor);
        Assert.Equal(250_000, result.Lines[2].AmountMinor);
    }

    [Fact]
    public void Quick_entry_parses_multi_currency_symbols_and_iso_codes()
    {
        var eurDraft = QuickEntryParser.Parse("Spent €42.50 on groceries from Revolut", new DateOnly(2026, 12, 10),
            new Dictionary<string, string> { ["revolut"] = "revolut" }, CurrencyCode.Usd);
        Assert.Equal(4_250, eurDraft.AmountMinor);
        Assert.Equal(CurrencyCode.Eur, eurDraft.Currency);
        Assert.Equal(TransactionType.Expense, eurDraft.Type);
        Assert.Equal("revolut", eurDraft.AccountHint);
        Assert.False(eurDraft.IsAmbiguous);

        var cadDraft = QuickEntryParser.Parse("Transferred 500 CAD from Checking to Vault", new DateOnly(2026, 12, 10),
            new Dictionary<string, string> { ["checking"] = "checking", ["vault"] = "vault" }, CurrencyCode.Usd);
        Assert.Equal(50_000, cadDraft.AmountMinor);
        Assert.Equal(CurrencyCode.Cad, cadDraft.Currency);
        Assert.Equal(TransactionType.Transfer, cadDraft.Type);
        Assert.Equal("checking", cadDraft.AccountHint);
        Assert.Equal("vault", cadDraft.CounterpartyHint);
        Assert.False(cadDraft.IsAmbiguous);
    }

    [Fact]
    public void Emergency_target_and_retirement_calculator_respect_base_currency()
    {
        var em = EmergencyTarget.Resolve(300_000, 1_000_000, CurrencyCode.Gbp);
        Assert.False(em.IsProvisional);
        Assert.Equal(1_800_000, em.TargetMinor);
        Assert.Contains("£18,000.00", em.Sentence);

        var closed = RetirementCalculator.Project(null, null, null, false, null, null, null, null, null, CurrencyCode.Usd);
        Assert.Single(closed);
        Assert.Null(closed[0].FutureValueMinor);
        Assert.Contains("stays closed", closed[0].Sentence);
    }
}
