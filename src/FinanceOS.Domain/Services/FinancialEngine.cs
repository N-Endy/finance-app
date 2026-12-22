using FinanceOS.Domain.Entities;

namespace FinanceOS.Domain.Services;

public sealed record ExplainLine(
    string Label,
    long? AmountMinor,
    CurrencyCode Currency,
    Provenance Provenance,
    string? Note = null)
{
    public bool IsUnknown => AmountMinor is null || Provenance == Provenance.Unknown;
}

public sealed record Explanation(
    string Metric,
    string Sentence,
    string Formula,
    IReadOnlyList<ExplainLine> Lines,
    long? ResultMinor,
    CurrencyCode Currency,
    Provenance ResultProvenance)
{
    public bool IsUnknown => ResultMinor is null || ResultProvenance == Provenance.Unknown;
}

public sealed record ReconciliationResult(
    Guid AccountId,
    string AccountName,
    CurrencyCode Currency,
    long? OpeningMinor,
    long InflowsMinor,
    long OutflowsMinor,
    long FeesMinor,
    long AdjustmentsMinor,
    long? ExpectedClosingMinor,
    long? ActualMinor,
    long? DifferenceMinor,
    ReconciliationStatus Status,
    DateOnly? ActualAsOf,
    Provenance? ActualProvenance,
    string Sentence);

public sealed record SpendableResult(
    long SpendableMinor,
    CurrencyCode Currency,
    IReadOnlyList<ExplainLine> Lines,
    string Sentence);

public static class AllocationMath
{
    public static long SumFixedLines(IEnumerable<long> amounts) => amounts.Sum();

    public static void EnsureIncomeBalances(long incomeMinor, long allocatedMinor, CurrencyCode currency)
    {
        if (allocatedMinor > incomeMinor)
        {
            throw new DomainException(
                $"RED ALERT. Allocations {Money.FromMajor(allocatedMinor / 100m, currency)} exceed income {Money.FromMajor(incomeMinor / 100m, currency)}.");
        }
    }

    public static long? Unallocated(long incomeMinor, long allocatedMinor)
    {
        if (allocatedMinor > incomeMinor) return null;
        return incomeMinor - allocatedMinor;
    }
}

public static class IncomeWaterfallCalculator
{
    public sealed record LineResult(
        Guid LineId,
        string Name,
        long? AmountMinor,
        CurrencyCode Currency,
        Provenance Provenance,
        string Note,
        Guid? EnvelopeId,
        Guid? DestinationAccountId,
        Guid? GoalId);

    public sealed record PlanResult(
        string PlanName,
        IReadOnlyList<LineResult> Lines,
        long? RemainderMinor,
        CurrencyCode Currency,
        string Sentence,
        bool CanConfirm);

    public static PlanResult Evaluate(
        string planName,
        long incomeMinor,
        CurrencyCode currency,
        IReadOnlyList<AllocationLine> lines,
        IReadOnlyDictionary<string, long> actualCharges)
    {
        var results = new List<LineResult>(lines.Count);
        long allocated = 0;
        var hasMissingActual = false;

        foreach (var line in lines.OrderBy(l => l.SortOrder))
        {
            switch (line.Kind)
            {
                case AllocationKind.Fixed:
                {
                    var amt = line.AmountMinor ?? 0;
                    allocated += amt;
                    results.Add(new LineResult(line.Id, line.Name, amt, currency, Provenance.Plan,
                        line.Rule, line.EnvelopeId, line.DestinationAccountId, line.GoalId));
                    break;
                }
                case AllocationKind.Percent:
                {
                    var pct = line.Percent ?? 0m;
                    var amt = (long)decimal.Round(incomeMinor * (pct / 100m), 0, MidpointRounding.AwayFromZero);
                    allocated += amt;
                    results.Add(new LineResult(line.Id, line.Name, amt, currency, Provenance.Plan,
                        string.IsNullOrWhiteSpace(line.Rule) ? $"{pct:0.#}% of income." : line.Rule,
                        line.EnvelopeId, line.DestinationAccountId, line.GoalId));
                    break;
                }
                case AllocationKind.ActualCharge:
                {
                    if (!string.IsNullOrWhiteSpace(line.ActualChargeKey) &&
                        actualCharges.TryGetValue(line.ActualChargeKey, out var actual))
                    {
                        allocated += actual;
                        results.Add(new LineResult(line.Id, line.Name, actual, currency, Provenance.Confirmed,
                            "Recorded actual charge.", line.EnvelopeId, line.DestinationAccountId, line.GoalId));
                    }
                    else
                    {
                        hasMissingActual = true;
                        results.Add(new LineResult(line.Id, line.Name, null, currency, Provenance.Unknown,
                            string.IsNullOrWhiteSpace(line.Rule) ? "Enter actual charge before confirming." : line.Rule,
                            line.EnvelopeId, line.DestinationAccountId, line.GoalId));
                    }
                    break;
                }
                case AllocationKind.Remainder:
                {
                    // Computed after all other lines
                    results.Add(new LineResult(line.Id, line.Name, null, currency, Provenance.Plan,
                        string.IsNullOrWhiteSpace(line.Rule) ? "Receives remaining unallocated income." : line.Rule,
                        line.EnvelopeId, line.DestinationAccountId, line.GoalId));
                    break;
                }
            }
        }

        if (hasMissingActual)
        {
            return new PlanResult(planName, results, null, currency,
                "Remainder is UNKNOWN until all required actual charges are entered. No figures are invented.",
                false);
        }

        var remainder = incomeMinor - allocated;
        if (remainder < 0)
        {
            return new PlanResult(planName, results, remainder, currency,
                $"RED ALERT. Planned allocations exceed income of {Money.FromMajor(incomeMinor / 100m, currency)} by {Money.FromMajor(Math.Abs(remainder) / 100m, currency)}.",
                false);
        }

        var remainderIdx = results.FindIndex(r => lines.First(l => l.Id == r.LineId).Kind == AllocationKind.Remainder);
        if (remainderIdx >= 0)
        {
            results[remainderIdx] = results[remainderIdx] with { AmountMinor = remainder };
            remainder = 0;
        }

        var sentence = remainder == 0
            ? $"Income of {Money.FromMajor(incomeMinor / 100m, currency)} is fully assigned across {results.Count} line(s). Confirming records the ledger movements only; no real bank funds move."
            : $"{Money.FromMajor(remainder / 100m, currency)} remains unassigned and will stay visible in Ready to Assign.";

        return new PlanResult(planName, results, remainder, currency, sentence, true);
    }
}

public static class SpendableCalculator
{
    public static SpendableResult FromAssignments(
        IReadOnlyList<(string AccountName, AccountRole Role, bool AllowsDailySpending, string EnvelopeName, EnvelopeClass Class, long AmountMinor, CurrencyCode Currency)> assignments,
        CurrencyCode currency)
    {
        var spendable = 0L;
        var lines = new List<ExplainLine>();

        foreach (var row in assignments.Where(a => a.Currency == currency))
        {
            var counts = row.AllowsDailySpending && row.Class == EnvelopeClass.Spend;
            if (counts)
            {
                spendable += row.AmountMinor;
            }

            lines.Add(new ExplainLine(
                $"{row.AccountName} → {row.EnvelopeName}",
                row.AmountMinor,
                currency,
                Provenance.Confirmed,
                counts
                    ? "Counts toward actually spendable because it sits in a daily-spending account and has a spend job."
                    : "Has a job. Not free cash."));
        }

        var sentence = spendable == 0
            ? $"Spendable is {Money.Zero(currency)}."
            : $"You can spend {Money.FromMajor(spendable / 100m, currency)} from unused daily-spending envelopes.";

        return new SpendableResult(spendable, currency, lines, sentence);
    }
}

public static class ReconciliationCalculator
{
    public static ReconciliationResult Calculate(
        Guid accountId,
        string accountName,
        CurrencyCode currency,
        long? openingMinor,
        long inflowsMinor,
        long outflowsMinor,
        long feesMinor,
        long adjustmentsMinor,
        long? actualMinor,
        DateOnly? actualAsOf,
        Provenance? actualProvenance)
    {
        long? expected = openingMinor is null
            ? null
            : openingMinor.Value + inflowsMinor - outflowsMinor - feesMinor + adjustmentsMinor;

        long? difference = expected is null || actualMinor is null
            ? null
            : actualMinor.Value - expected.Value;

        ReconciliationStatus status;
        string sentence;

        if (openingMinor is null || actualMinor is null)
        {
            status = ReconciliationStatus.Incomplete;
            var missing = new List<string>();
            if (openingMinor is null) missing.Add("an opening balance");
            if (actualMinor is null) missing.Add("a current actual balance");
            sentence = $"{accountName} is incomplete. Enter {string.Join(" and ", missing)} before this account can be reconciled. The ledger is not being guessed.";
        }
        else if (difference == 0)
        {
            status = ReconciliationStatus.Reconciled;
            sentence = $"{accountName} matches the ledger.";
        }
        else
        {
            status = ReconciliationStatus.Unreconciled;
            sentence =
                $"{accountName} is UNRECONCILED. Expected {Format(expected!.Value, currency)}, actual {Format(actualMinor!.Value, currency)}, difference {Format(difference!.Value, currency)}. No explanation has been invented. Investigate the gap.";
        }

        return new ReconciliationResult(
            accountId,
            accountName,
            currency,
            openingMinor,
            inflowsMinor,
            outflowsMinor,
            feesMinor,
            adjustmentsMinor,
            expected,
            actualMinor,
            difference,
            status,
            actualAsOf,
            actualProvenance,
            sentence);
    }

    private static string Format(long minor, CurrencyCode currency) => Money.FromMajor(minor / 100m, currency).Format();
}

public static class FxConverter
{
    public sealed record RateMatch(decimal Rate, DateOnly AsOf, string Source, bool Inverted);

    public static RateMatch? FindRate(IReadOnlyList<ExchangeRate> rates, CurrencyCode from, CurrencyCode to)
    {
        if (from == to) return new RateMatch(1m, DateOnly.FromDateTime(DateTime.UtcNow), "identity", false);

        var direct = rates
            .Where(r => r.From == from && r.To == to && r.Rate > 0)
            .OrderByDescending(r => r.AsOf)
            .ThenByDescending(r => r.Source == "manual")
            .ThenByDescending(r => r.RecordedAtUtc)
            .FirstOrDefault();

        if (direct is not null)
        {
            return new RateMatch(direct.Rate, direct.AsOf, direct.Source, false);
        }

        var inverse = rates
            .Where(r => r.From == to && r.To == from && r.Rate > 0)
            .OrderByDescending(r => r.AsOf)
            .ThenByDescending(r => r.Source == "manual")
            .ThenByDescending(r => r.RecordedAtUtc)
            .FirstOrDefault();

        if (inverse is not null)
        {
            return new RateMatch(1m / inverse.Rate, inverse.AsOf, inverse.Source, true);
        }

        // Cross-rate via USD if both currencies have a USD rate
        if (from != CurrencyCode.Usd && to != CurrencyCode.Usd)
        {
            var fromToUsd = FindDirectOrInverse(rates, from, CurrencyCode.Usd);
            var usdToTarget = FindDirectOrInverse(rates, CurrencyCode.Usd, to);
            if (fromToUsd is not null && usdToTarget is not null)
            {
                var asOf = fromToUsd.AsOf < usdToTarget.AsOf ? fromToUsd.AsOf : usdToTarget.AsOf;
                return new RateMatch(fromToUsd.Rate * usdToTarget.Rate, asOf, $"{fromToUsd.Source}/{usdToTarget.Source} via USD", false);
            }
        }

        return null;
    }

    private static RateMatch? FindDirectOrInverse(IReadOnlyList<ExchangeRate> rates, CurrencyCode from, CurrencyCode to)
    {
        var direct = rates
            .Where(r => r.From == from && r.To == to && r.Rate > 0)
            .OrderByDescending(r => r.AsOf)
            .ThenByDescending(r => r.Source == "manual")
            .ThenByDescending(r => r.RecordedAtUtc)
            .FirstOrDefault();
        if (direct is not null) return new RateMatch(direct.Rate, direct.AsOf, direct.Source, false);

        var inverse = rates
            .Where(r => r.From == to && r.To == from && r.Rate > 0)
            .OrderByDescending(r => r.AsOf)
            .ThenByDescending(r => r.Source == "manual")
            .ThenByDescending(r => r.RecordedAtUtc)
            .FirstOrDefault();
        if (inverse is not null) return new RateMatch(1m / inverse.Rate, inverse.AsOf, inverse.Source, true);

        return null;
    }
}

public static class NetWorthCalculator
{
    public static Explanation Calculate(
        IReadOnlyList<(string Name, long AmountMinor, CurrencyCode Currency, Provenance Provenance, bool Include, bool IsExpectedReceivable, bool IsLiability)> items,
        IReadOnlyList<ExchangeRate> rates,
        CurrencyCode baseCurrency)
    {
        var lines = new List<ExplainLine>();
        var confirmedBase = 0L;
        var hasConfirmedBase = false;
        var excluded = new List<string>();

        foreach (var item in items)
        {
            if (item.IsExpectedReceivable)
            {
                lines.Add(new ExplainLine(item.Name, item.AmountMinor, item.Currency, Provenance.Expected,
                    "Expected receivable. Excluded from net worth until received."));
                excluded.Add($"{item.Name} is EXPECTED, not an asset yet.");
                continue;
            }

            if (!item.Include)
            {
                lines.Add(new ExplainLine(item.Name, item.AmountMinor, item.Currency, item.Provenance, "Excluded by account rule."));
                continue;
            }

            if (item.Currency != baseCurrency)
            {
                var fx = FxConverter.FindRate(rates, item.Currency, baseCurrency);
                if (fx is null)
                {
                    lines.Add(new ExplainLine(item.Name, item.AmountMinor, item.Currency, item.Provenance,
                        $"{item.Currency} is shown in original currency. No {baseCurrency} conversion because no {item.Currency}/{baseCurrency} FX rate has been entered."));
                    excluded.Add($"{item.Name} is {item.Currency} and has no entered FX rate to {baseCurrency}.");
                    continue;
                }

                if (item.Provenance != Provenance.Confirmed)
                {
                    lines.Add(new ExplainLine(item.Name, item.AmountMinor, item.Currency, item.Provenance,
                        $"Last-known {item.Currency}. Rate {fx.Rate:0.######} on {fx.AsOf:yyyy-MM-dd} is available, but this holding is not confirmed so it stays out of confirmed net worth."));
                    excluded.Add($"{item.Name} is {item.Provenance}, not confirmed.");
                    continue;
                }

                var converted = (long)decimal.Round(item.AmountMinor * fx.Rate, 0, MidpointRounding.AwayFromZero);
                confirmedBase += item.IsLiability ? -converted : converted;
                hasConfirmedBase = true;
                lines.Add(new ExplainLine(item.Name, item.IsLiability ? -converted : converted, baseCurrency, Provenance.Confirmed,
                    $"Original {Money.FromMajor(item.AmountMinor / 100m, item.Currency)} × {fx.Rate:0.######} on {fx.AsOf:yyyy-MM-dd} (source: {fx.Source})."));
                continue;
            }

            if (item.Provenance != Provenance.Confirmed)
            {
                lines.Add(new ExplainLine(item.Name, item.AmountMinor, item.Currency, item.Provenance,
                    "Not confirmed. Listed for context. Not added to confirmed net worth."));
                excluded.Add($"{item.Name} is {item.Provenance}.");
                continue;
            }

            var signed = item.IsLiability ? -item.AmountMinor : item.AmountMinor;
            confirmedBase += signed;
            hasConfirmedBase = true;
            lines.Add(new ExplainLine(item.Name, signed, baseCurrency, Provenance.Confirmed,
                item.IsLiability ? "Confirmed liability subtracted from net worth." : null));
        }

        string sentence;
        Provenance provenance;
        long? result = hasConfirmedBase ? confirmedBase : null;

        if (!hasConfirmedBase)
        {
            provenance = Provenance.Unknown;
            sentence = excluded.Count == 0
                ? "Confirmed net worth is UNKNOWN. No confirmed cash, savings, investments, or liabilities have been entered."
                : "Confirmed net worth is UNKNOWN. Last-known, unconverted, and expected figures are listed separately. " + string.Join(" ", excluded);
        }
        else
        {
            provenance = Provenance.Confirmed;
            sentence = excluded.Count == 0
                ? $"Confirmed net worth is {Money.FromMajor(confirmedBase / 100m, baseCurrency)}."
                : $"Confirmed net worth is {Money.FromMajor(confirmedBase / 100m, baseCurrency)}. Excluded from this total: {string.Join(" ", excluded)}";
        }

        return new Explanation(
            "net-worth",
            sentence,
            "Confirmed cash + confirmed savings vaults + confirmed investments + confirmed fixed assets − confirmed liabilities (converted to base currency only when an FX rate is recorded). Transfers between own accounts are ignored.",
            lines,
            result,
            baseCurrency,
            provenance);
    }
}

public static class BudgetStatusCalculator
{
    public static (BudgetStatus Status, string Sentence, decimal? PercentUsed) Evaluate(
        long budgetMinor,
        long actualMinor,
        CurrencyCode currency,
        int watchPercent,
        int warningPercent,
        int overPercent)
    {
        if (budgetMinor <= 0)
        {
            return (BudgetStatus.Unknown, "There is no monthly budget target set for this envelope.", null);
        }

        var percent = (decimal)actualMinor * 100m / budgetMinor;
        var remaining = budgetMinor - actualMinor;
        BudgetStatus status;
        if (percent > overPercent) status = BudgetStatus.OverBudget;
        else if (percent >= warningPercent) status = BudgetStatus.Warning;
        else if (percent >= watchPercent) status = BudgetStatus.Watch;
        else status = BudgetStatus.Normal;

        var sentence = remaining >= 0
            ? $"Budget {Money.FromMajor(budgetMinor / 100m, currency)}. Actual {Money.FromMajor(actualMinor / 100m, currency)}. Remaining {Money.FromMajor(remaining / 100m, currency)}. Used {percent:0.#}%. Status: {StatusWords(status)}."
            : $"You've spent {Money.FromMajor(Math.Abs(remaining) / 100m, currency)} more than planned. Used {percent:0.#}%. Status: OVER BUDGET.";

        return (status, sentence, percent);
    }

    private static string StatusWords(BudgetStatus status) => status switch
    {
        BudgetStatus.Normal => "ON TRACK",
        BudgetStatus.Watch => "WATCH",
        BudgetStatus.Warning => "WARNING",
        BudgetStatus.OverBudget => "OVER BUDGET",
        _ => "UNKNOWN"
    };
}

public static class SinkingFundMath
{
    public static (long? RequiredMonthlyMinor, DateOnly? ProjectedCompletion, string Sentence) RequiredMonthly(
        long targetMinor,
        long? currentConfirmedMinor,
        DateOnly? deadline,
        DateOnly today,
        long plannedMonthlyMinor,
        CurrencyCode currency)
    {
        if (currentConfirmedMinor is null)
        {
            return (null, null, "Required monthly contribution is UNKNOWN until the current confirmed balance is entered.");
        }

        var remaining = targetMinor - currentConfirmedMinor.Value;
        if (remaining <= 0)
        {
            return (0, today, "This goal has already reached its target on confirmed balances.");
        }

        if (deadline is null)
        {
            if (plannedMonthlyMinor <= 0)
            {
                return (null, null, "No deadline and no planned monthly contribution, so a required monthly amount cannot be calculated.");
            }

            var months = (int)Math.Ceiling(remaining / (decimal)plannedMonthlyMinor);
            return (plannedMonthlyMinor, today.AddMonths(months),
                $"ESTIMATE: at {Money.FromMajor(plannedMonthlyMinor / 100m, currency)} per month, this goal completes in about {months} month(s).");
        }

        var monthsLeft = Math.Max(1, ((deadline.Value.Year - today.Year) * 12) + deadline.Value.Month - today.Month);
        var required = (long)Math.Ceiling(remaining / (decimal)monthsLeft);
        return (required, deadline,
            $"You need {Money.FromMajor(required / 100m, currency)} each month for the remaining {monthsLeft} month(s) to reach the target by {deadline:MMMM yyyy}.");
    }
}

public static class EmergencyTarget
{
    public static (long TargetMinor, string Sentence, bool IsProvisional) Resolve(
        long? essentialMonthlyMinor,
        long provisionalTargetMinor,
        CurrencyCode currency)
    {
        if (essentialMonthlyMinor is null)
        {
            return (provisionalTargetMinor,
                $"The emergency target is the provisional {Money.FromMajor(provisionalTargetMinor / 100m, currency)} until essential monthly expenses are entered.",
                true);
        }

        var target = essentialMonthlyMinor.Value * 6;
        return (target,
            $"The emergency target is 6 × actual essential monthly expenses = {Money.FromMajor(target / 100m, currency)}.",
            false);
    }
}

public static class RetirementCalculator
{
    public sealed record Scenario(string Name, decimal AnnualReturn, long? FutureValueMinor, string Sentence);

    public static IReadOnlyList<Scenario> Project(
        int? currentAge,
        int? retirementAge,
        long? currentInvestmentsMinor,
        bool investmentsConfirmed,
        long? monthlyContributionMinor,
        decimal? conservative,
        decimal? baseline,
        decimal? aggressive,
        decimal? inflation,
        CurrencyCode currency)
    {
        if (currentAge is null || retirementAge is null || monthlyContributionMinor is null
            || conservative is null || baseline is null || aggressive is null || inflation is null
            || !investmentsConfirmed || currentInvestmentsMinor is null)
        {
            return
            [
                new Scenario("Unavailable", 0, null,
                    "The retirement calculator stays closed until you enter current age, retirement age, confirmed current investments, monthly contribution, return assumptions, and inflation.")
            ];
        }

        return
        [
            Run("Conservative", conservative.Value, currentAge.Value, retirementAge.Value, currentInvestmentsMinor.Value, monthlyContributionMinor.Value, inflation.Value, currency),
            Run("Base", baseline.Value, currentAge.Value, retirementAge.Value, currentInvestmentsMinor.Value, monthlyContributionMinor.Value, inflation.Value, currency),
            Run("Aggressive", aggressive.Value, currentAge.Value, retirementAge.Value, currentInvestmentsMinor.Value, monthlyContributionMinor.Value, inflation.Value, currency)
        ];
    }

    private static Scenario Run(
        string name, decimal annualReturn, int age, int retireAge, long current, long monthly, decimal inflation, CurrencyCode currency)
    {
        var years = Math.Max(0, retireAge - age);
        var months = years * 12;
        var monthlyRate = (double)annualReturn / 12d;
        double fv = current / 100d;
        for (var i = 0; i < months; i++)
        {
            fv = (fv + monthly / 100d) * (1 + monthlyRate);
        }

        var real = inflation == 0 ? fv : fv / Math.Pow(1 + (double)inflation, years);
        var minor = (long)Math.Round(real * 100);
        return new Scenario(name, annualReturn, minor,
            $"ASSUMPTION, not a prediction. {name} uses {annualReturn:P1} nominal return and {inflation:P1} inflation over {years} years. Real purchasing-power estimate {Money.FromMajor(minor / 100m, currency)}.");
    }
}
