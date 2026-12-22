using FinanceOS.Domain.Entities;

namespace FinanceOS.Domain.Services;

public sealed record RuleCheck(string Code, string Message, bool Violated);

public static class RuleEngine
{
    public static IReadOnlyList<RuleCheck> EvaluateTransaction(
        LedgerTransaction tx,
        Category? category,
        FinancialAccount? account,
        Envelope? envelope)
    {
        var checks = new List<RuleCheck>();

        if (category is { IsBetting: true } || string.Equals(envelope?.Slug, "betting", StringComparison.OrdinalIgnoreCase))
        {
            checks.Add(new RuleCheck(
                "betting",
                "Gambling / betting expense was recorded against a zero-allocation rule.",
                true));
        }

        var isEmergencyAccount = account is not null &&
            (account.Slug.Contains("emergency", StringComparison.OrdinalIgnoreCase)
             || account.Name.Contains("emergency", StringComparison.OrdinalIgnoreCase));

        if (isEmergencyAccount && tx.Type is TransactionType.Expense or TransactionType.Withdrawal)
        {
            var purpose = (tx.Description + " " + tx.Notes).ToLowerInvariant();
            var nonEmergency = purpose.Contains("bet") || purpose.Contains("dining") || purpose.Contains("shop")
                            || purpose.Contains("holiday") || purpose.Contains("vacation") || purpose.Contains("lifestyle");
            if (nonEmergency)
            {
                checks.Add(new RuleCheck(
                    "emergency",
                    "Emergency reserve funds should be reserved for genuine emergencies only.",
                    true));
            }
        }

        if (tx.IsTransfer && tx.Type == TransactionType.Expense)
        {
            checks.Add(new RuleCheck(
                "ledger",
                "A transfer was classified as an expense. Transfers between your own accounts are capital movements, not expenses.",
                true));
        }

        return checks;
    }

    public static RuleCheck LifestyleOnSecondary(bool lifestyleDependsOnSecondary) =>
        new("income",
            "Lifestyle expenses should be funded from predictable primary income. Irregular or strategic revenue should remain quarantined.",
            lifestyleDependsOnSecondary);
}
