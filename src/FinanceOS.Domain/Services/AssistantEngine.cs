namespace FinanceOS.Domain.Services;

public sealed record AssistantAnswer(
    string Question,
    string Answer,
    IReadOnlyList<ExplainLine> Evidence,
    bool UsedEstimate,
    IReadOnlyList<string> MissingFacts);

public static class AssistantEngine
{
    public static AssistantAnswer AffordPurchase(
        long amountMinor,
        long spendableMinor,
        long remainingSpendBudgetMinor,
        bool spendableKnown,
        CurrencyCode currency)
    {
        if (!spendableKnown)
        {
            return Missing("Can I afford this purchase?",
                "Affordability is UNKNOWN until daily-spending envelopes and current balances are entered.",
                ["Actually spendable cash", "Remaining spend-envelope assignments"]);
        }

        if (amountMinor <= spendableMinor)
        {
            return new AssistantAnswer(
                "Can I afford this purchase?",
                $"This {Money.FromMajor(amountMinor / 100m, currency)} purchase fits inside actually spendable money of {Money.FromMajor(spendableMinor / 100m, currency)}. Remaining planned spending after that would be {Money.FromMajor((remainingSpendBudgetMinor - amountMinor) / 100m, currency)}.",
                [Line("Actually spendable", spendableMinor, currency), Line("Purchase", amountMinor, currency)],
                false,
                []);
        }

        if (amountMinor <= remainingSpendBudgetMinor)
        {
            return new AssistantAnswer(
                "Can I afford this purchase?",
                $"Actually spendable cash is only {Money.FromMajor(spendableMinor / 100m, currency)}. The purchase could fit the remaining planned spending envelopes ({Money.FromMajor(remainingSpendBudgetMinor / 100m, currency)}), but that money already has a job. Confirm which envelope you want to reduce.",
                [Line("Actually spendable", spendableMinor, currency), Line("Remaining planned spending", remainingSpendBudgetMinor, currency)],
                false,
                []);
        }

        return new AssistantAnswer(
            "Can I afford this purchase?",
            $"This {Money.FromMajor(amountMinor / 100m, currency)} purchase is larger than actually spendable money and larger than remaining planned spending. Paying for it would take money from another job.",
            [Line("Actually spendable", spendableMinor, currency), Line("Remaining planned spending", remainingSpendBudgetMinor, currency)],
            false,
            []);
    }

    public static AssistantAnswer WeekendSpend(long remainingSpendMinor, int remainingDaysInMonth, CurrencyCode currency)
    {
        if (remainingDaysInMonth <= 0)
        {
            return new AssistantAnswer(
                "How much can I safely spend this weekend?",
                $"You have {Money.FromMajor(remainingSpendMinor / 100m, currency)} left in spend envelopes. The month is at its end, so treat that as the ceiling.",
                [Line("Remaining spend envelopes", remainingSpendMinor, currency)],
                false,
                []);
        }

        var weekendShare = remainingSpendMinor * 2 / remainingDaysInMonth;
        return new AssistantAnswer(
            "How much can I safely spend this weekend?",
            $"ESTIMATE based on spreading remaining spend envelopes evenly: about {Money.FromMajor(weekendShare / 100m, currency)} over two days. Remaining planned spending this month is {Money.FromMajor(remainingSpendMinor / 100m, currency)}.",
            [Line("Remaining spend envelopes", remainingSpendMinor, currency)],
            true,
            []);
    }

    public static AssistantAnswer FromFacts(string question, string answer, IReadOnlyList<ExplainLine> evidence, params string[] missing)
    {
        return new AssistantAnswer(question, answer, evidence, false, missing);
    }

    private static AssistantAnswer Missing(string question, string answer, IReadOnlyList<string> missing) =>
        new(question, answer, [], false, missing);

    private static ExplainLine Line(string label, long amount, CurrencyCode currency) =>
        new(label, amount, currency, Provenance.Confirmed, null);
}
