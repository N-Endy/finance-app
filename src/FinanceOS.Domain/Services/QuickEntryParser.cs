using System.Globalization;
using System.Text.RegularExpressions;

namespace FinanceOS.Domain.Services;

public sealed record ParsedTransactionDraft(
    TransactionType? Type,
    long? AmountMinor,
    CurrencyCode Currency,
    string? AccountHint,
    string? CounterpartyHint,
    string? CategoryHint,
    string? EnvelopeHint,
    DateOnly Date,
    string Description,
    IReadOnlyList<string> Tags,
    IReadOnlyList<string> Questions,
    bool IsAmbiguous,
    bool IsBusiness,
    bool IsBetting);

public static class QuickEntryParser
{
    private static readonly Regex AmountRegex = new(
        @"(?<![.\d])(?<amount>\d{1,3}(?:,\d{3})+|\d+)(?:\.(?<frac>\d{1,2}))?(?<suffix>[kKmM])?",
        RegexOptions.Compiled);

    private static readonly Regex IsoCurrencyRegex = new(
        @"\b(USD|EUR|GBP|NGN|CAD|AUD|NZD|CHF|JPY|CNY|INR|ZAR|KES|GHS|BRL|MXN|SGD|HKD|AED|SAR|SEK|NOK|DKK|PLN|TRY|KRW|USDT|USDC)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static ParsedTransactionDraft Parse(
        string input,
        DateOnly today,
        IReadOnlyDictionary<string, string> accountHints,
        CurrencyCode? defaultCurrency = null)
    {
        var baseCcy = defaultCurrency ?? CurrencyCode.Usd;
        if (string.IsNullOrWhiteSpace(input))
        {
            return Ambiguous("Say what happened, including the amount.", today, baseCcy);
        }

        var text = input.Trim();
        var lower = text.ToLowerInvariant();
        var questions = new List<string>();
        var tags = new List<string>();

        var currency = InferCurrency(text, baseCcy);
        var date = InferDate(lower, today);
        var amount = ExtractLargestAmount(text);
        if (amount is null)
        {
            questions.Add("What is the amount?");
        }

        var type = InferType(lower);
        var account = InferAccount(lower, accountHints);
        var counterparty = InferCounterparty(lower, accountHints, account);
        var category = InferCategory(lower);
        var envelope = category;
        var betting = lower.Contains("bet ") || lower.Contains("betting") || lower.Contains("wager") || lower.Contains("casino");
        var business = lower.Contains("#business") || lower.Contains("hosting") || lower.Contains("domain")
                       || lower.Contains("saas") || lower.Contains("client invoice") || lower.Contains("business expense");

        if (type is null) questions.Add("Is this income, an expense, a transfer, or something else?");
        if (account is null) questions.Add("Which account did this happen in?");
        if (type == TransactionType.Transfer && counterparty is null)
        {
            questions.Add("Which account is the other side of this transfer?");
        }

        if (betting)
        {
            category = "betting";
            envelope = "betting";
            tags.Add("betting");
        }

        if (business)
        {
            tags.Add("business");
        }

        if (type == TransactionType.Transfer)
        {
            category ??= "transfer";
        }

        return new ParsedTransactionDraft(
            type,
            amount,
            currency,
            account,
            counterparty,
            category,
            envelope,
            date,
            text,
            tags,
            questions,
            questions.Count > 0,
            business,
            betting);
    }

    private static ParsedTransactionDraft Ambiguous(string question, DateOnly today, CurrencyCode currency) =>
        new(null, null, currency, null, null, null, null, today, "", [], [question], true, false, false);

    private static DateOnly InferDate(string lower, DateOnly today)
    {
        if (lower.Contains("yesterday")) return today.AddDays(-1);
        return today;
    }

    private static CurrencyCode InferCurrency(string text, CurrencyCode fallback)
    {
        var iso = IsoCurrencyRegex.Match(text);
        if (iso.Success && CurrencyCode.TryParse(iso.Groups[1].Value, out var parsed))
        {
            return parsed;
        }

        if (text.Contains("CA$", StringComparison.OrdinalIgnoreCase)) return CurrencyCode.Cad;
        if (text.Contains("A$", StringComparison.OrdinalIgnoreCase)) return CurrencyCode.Aud;
        if (text.Contains('₦')) return CurrencyCode.Ngn;
        if (text.Contains('€')) return CurrencyCode.Eur;
        if (text.Contains('£')) return CurrencyCode.Gbp;
        if (text.Contains('₮')) return CurrencyCode.Usdt;
        if (text.Contains('₹')) return CurrencyCode.Inr;
        if (text.Contains('¥')) return CurrencyCode.Jpy;
        if (text.Contains('$')) return CurrencyCode.Usd;

        return fallback;
    }

    private static long? ExtractLargestAmount(string text)
    {
        long? best = null;
        foreach (Match match in AmountRegex.Matches(text))
        {
            var whole = match.Groups["amount"].Value.Replace(",", "", StringComparison.Ordinal);
            var frac = match.Groups["frac"].Success ? match.Groups["frac"].Value : "00";
            if (frac.Length == 1) frac += "0";
            if (long.TryParse(whole + frac, NumberStyles.None, CultureInfo.InvariantCulture, out var minor))
            {
                var suffix = match.Groups["suffix"].Value.ToLowerInvariant();
                minor = suffix switch
                {
                    "k" => minor * 1_000,
                    "m" => minor * 1_000_000,
                    _ => minor
                };
                if (best is null || minor > best)
                {
                    best = minor;
                }
            }
        }

        return best;
    }

    private static TransactionType? InferType(string lower)
    {
        if (lower.Contains("transferred") || lower.Contains("transfer") || lower.Contains("move ")
            || lower.Contains("moved"))
        {
            return TransactionType.Transfer;
        }

        if (lower.Contains("received") || lower.Contains("salary") || lower.Contains("income") || lower.Contains("paycheck"))
        {
            return TransactionType.Income;
        }

        if (lower.Contains("refund")) return TransactionType.Refund;
        if (lower.Contains("fee") || lower.Contains("charge")) return TransactionType.Fee;
        if (lower.Contains("withdrew") || lower.Contains("withdrawal")) return TransactionType.Withdrawal;
        if (lower.Contains("invest")) return TransactionType.Investment;
        if (lower.Contains("saved") || lower.Contains("savings")) return TransactionType.Savings;
        if (lower.Contains("spent") || lower.Contains("bought") || lower.Contains("paid")
            || lower.Contains("lunch") || lower.Contains("dinner") || lower.Contains("coffee")
            || lower.Contains("food") || lower.Contains("grocer") || lower.Contains("fuel"))
        {
            return TransactionType.Expense;
        }

        return null;
    }

    private static string? InferAccount(string lower, IReadOnlyDictionary<string, string> hints)
    {
        foreach (var (needle, slug) in hints)
        {
            if (lower.Contains("from " + needle)) return slug;
        }

        foreach (var (needle, slug) in hints)
        {
            if (lower.Contains(needle)) return slug;
        }

        return null;
    }

    private static string? InferCounterparty(string lower, IReadOnlyDictionary<string, string> hints, string? source)
    {
        foreach (var (needle, slug) in hints)
        {
            if (lower.Contains("to " + needle) || lower.Contains("into " + needle))
            {
                return slug == source ? null : slug;
            }
        }

        return null;
    }

    private static string? InferCategory(string lower)
    {
        if (lower.Contains("grocer") || lower.Contains("supermarket")) return "groceries";
        if (lower.Contains("lunch") || lower.Contains("dinner") || lower.Contains("coffee") || lower.Contains("restaurant") || lower.Contains("dining"))
            return "dining";
        if (lower.Contains("food")) return "groceries";
        if (lower.Contains("rent") || lower.Contains("mortgage")) return "housing";
        if (lower.Contains("electric") || lower.Contains("water") || lower.Contains("internet") || lower.Contains("utilit") || lower.Contains("phone") || lower.Contains("data"))
            return "utilities";
        if (lower.Contains("transport") || lower.Contains("uber") || lower.Contains("lyft") || lower.Contains("fuel") || lower.Contains("gas") || lower.Contains("transit"))
            return "transportation";
        if (lower.Contains("family") || lower.Contains("parents")) return "family";
        if (lower.Contains("salary") || lower.Contains("paycheck") || lower.Contains("income")) return "income";
        if (lower.Contains("software") || lower.Contains("hosting") || lower.Contains("domain")) return "business-expense";
        return null;
    }
}
