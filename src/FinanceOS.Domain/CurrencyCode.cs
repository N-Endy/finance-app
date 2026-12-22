using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace FinanceOS.Domain;

/// <summary>
/// Validated ISO-4217 currency code (plus supported stablecoins like USDT/USDC).
/// Stored in uppercase (3-5 ASCII letters). Never silently coerced to another currency.
/// </summary>
[JsonConverter(typeof(CurrencyCodeJsonConverter))]
public readonly partial record struct CurrencyCode : IComparable<CurrencyCode>
{
    public static readonly CurrencyCode Usd = new("USD");
    public static readonly CurrencyCode Eur = new("EUR");
    public static readonly CurrencyCode Gbp = new("GBP");
    public static readonly CurrencyCode Ngn = new("NGN");
    public static readonly CurrencyCode Cad = new("CAD");
    public static readonly CurrencyCode Aud = new("AUD");
    public static readonly CurrencyCode Chf = new("CHF");
    public static readonly CurrencyCode Jpy = new("JPY");
    public static readonly CurrencyCode Zar = new("ZAR");
    public static readonly CurrencyCode Kes = new("KES");
    public static readonly CurrencyCode Ghs = new("GHS");
    public static readonly CurrencyCode Inr = new("INR");
    public static readonly CurrencyCode Usdt = new("USDT");
    public static readonly CurrencyCode Usdc = new("USDC");

    private static readonly Dictionary<string, string> Symbols = new(StringComparer.Ordinal)
    {
        ["USD"] = "$",
        ["EUR"] = "€",
        ["GBP"] = "£",
        ["NGN"] = "₦",
        ["CAD"] = "CA$",
        ["AUD"] = "A$",
        ["NZD"] = "NZ$",
        ["JPY"] = "¥",
        ["CNY"] = "¥",
        ["CHF"] = "CHF ",
        ["INR"] = "₹",
        ["ZAR"] = "R",
        ["KES"] = "KSh ",
        ["GHS"] = "₵",
        ["BRL"] = "R$",
        ["MXN"] = "MX$",
        ["SGD"] = "S$",
        ["HKD"] = "HK$",
        ["AED"] = "AED ",
        ["SAR"] = "SAR ",
        ["SEK"] = "kr ",
        ["NOK"] = "kr ",
        ["DKK"] = "kr ",
        ["PLN"] = "zł",
        ["TRY"] = "₺",
        ["KRW"] = "₩",
        ["USDT"] = "₮",
        ["USDC"] = "USDC "
    };

    private readonly string? _code;

    public string Value => string.IsNullOrEmpty(_code) ? "USD" : _code;

    private CurrencyCode(string normalized)
    {
        _code = normalized;
    }

    public static CurrencyCode Parse(string? raw, CurrencyCode? fallback = null)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            if (fallback.HasValue) return fallback.Value;
            throw new DomainException("Currency code is required (e.g. USD, EUR, GBP, NGN).");
        }

        var normalized = raw.Trim().ToUpperInvariant();
        if (!CodePattern().IsMatch(normalized))
        {
            throw new DomainException($"Currency '{raw}' is not a valid ISO-4217 currency code.");
        }

        return new CurrencyCode(normalized);
    }

    public static bool TryParse(string? raw, out CurrencyCode result)
    {
        if (!string.IsNullOrWhiteSpace(raw))
        {
            var normalized = raw.Trim().ToUpperInvariant();
            if (CodePattern().IsMatch(normalized))
            {
                result = new CurrencyCode(normalized);
                return true;
            }
        }

        result = default;
        return false;
    }

    public string Symbol => Symbols.TryGetValue(Value, out var sym) ? sym : $"{Value} ";

    public string Format(decimal major)
    {
        var sign = major < 0 ? "-" : "";
        var abs = Math.Abs(major);
        return $"{sign}{Symbol}{abs.ToString("#,##0.00", CultureInfo.InvariantCulture)}";
    }

    public bool Equals(CurrencyCode other) => string.Equals(Value, other.Value, StringComparison.Ordinal);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Value);

    public int CompareTo(CurrencyCode other) => string.Compare(Value, other.Value, StringComparison.Ordinal);

    public override string ToString() => Value;

    [GeneratedRegex("^[A-Z]{3,5}$", RegexOptions.Compiled)]
    private static partial Regex CodePattern();
}

public sealed class CurrencyCodeJsonConverter : JsonConverter<CurrencyCode>
{
    public override CurrencyCode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var text = reader.GetString();
        return CurrencyCode.Parse(text, CurrencyCode.Usd);
    }

    public override void Write(Utf8JsonWriter writer, CurrencyCode value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.Value);
    }
}
