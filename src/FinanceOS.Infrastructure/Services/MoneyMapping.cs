using System.Text.RegularExpressions;
using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Domain.Services;

namespace FinanceOS.Infrastructure.Services;

internal static class MoneyMapping
{
    public static MoneyDto Known(long minor, CurrencyCode currency, Provenance provenance, DateOnly? asOf = null) =>
        MoneyDto.Of(minor, currency, provenance, asOf);

    public static MoneyDto FromLine(ExplainLine line) =>
        line.AmountMinor is null
            ? MoneyDto.Unknown(line.Note ?? "Missing fact.", line.Currency)
            : line.Provenance == Provenance.Estimate
                ? MoneyDto.Estimate(line.AmountMinor.Value, line.Currency, line.Note ?? "Estimate.")
                : MoneyDto.Of(line.AmountMinor.Value, line.Currency, line.Provenance);

    public static ExplainLineDto Line(ExplainLine line) => new(line.Label, FromLine(line), line.Note);

    public static CurrencyCode ParseCurrency(string? value, CurrencyCode? fallback = null) =>
        CurrencyCode.Parse(value, fallback ?? CurrencyCode.Usd);

    public static TransactionType ParseType(string value)
    {
        if (!Enum.TryParse<TransactionType>(value, true, out var parsed))
        {
            throw new DomainException($"Unknown transaction type '{value}'.");
        }
        return parsed;
    }

    public static string HealthName(AccountHealth health) => health switch
    {
        AccountHealth.Healthy => "Healthy",
        AccountHealth.Watch => "Watch",
        AccountHealth.Attention => "Attention",
        _ => "Unknown"
    };

    public static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow);

    public static (DateOnly Start, DateOnly End) MonthBounds(DateOnly day) =>
        (new DateOnly(day.Year, day.Month, 1), new DateOnly(day.Year, day.Month, 1).AddMonths(1).AddDays(-1));

    public static string Slugify(string input, string fallback = "item")
    {
        var cleaned = Regex.Replace(input.ToLowerInvariant(), @"[^a-z0-9\s-]", "");
        var slug = Regex.Replace(cleaned, @"\s+", "-").Trim('-');
        return string.IsNullOrWhiteSpace(slug) ? fallback : slug;
    }
}
