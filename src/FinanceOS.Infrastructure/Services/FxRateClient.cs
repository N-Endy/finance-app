using System.Globalization;
using System.Text.Json;
using FinanceOS.Domain;

namespace FinanceOS.Infrastructure.Services;

public sealed class FxRateClient
{
    public const string SourceName = "open.er-api.com";

    private readonly HttpClient _http;

    public FxRateClient(HttpClient http)
    {
        _http = http;
    }

    public async Task<(Dictionary<string, decimal> Rates, DateOnly? AsOf)?> FetchLatestRatesAsync(
        CurrencyCode baseCurrency,
        CancellationToken ct)
    {
        try
        {
            var code = baseCurrency.Value == "USDT" || baseCurrency.Value == "USDC" ? "USD" : baseCurrency.Value;
            using var response = await _http.GetAsync($"v6/latest/{code}", ct);
            if (!response.IsSuccessStatusCode) return null;

            var raw = await response.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(raw)) return null;

            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (!root.TryGetProperty("rates", out var ratesElem) || ratesElem.ValueKind != JsonValueKind.Object)
                return null;

            var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in ratesElem.EnumerateObject())
            {
                if (TryReadDecimal(prop.Value, out var rate) && rate > 0)
                {
                    map[prop.Name.ToUpperInvariant()] = rate;
                }
            }

            if (map.Count == 0) return null;

            DateOnly? asOf = null;
            if (root.TryGetProperty("time_last_update_utc", out var updated) &&
                DateTime.TryParse(updated.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var when))
            {
                asOf = DateOnly.FromDateTime(when);
            }

            return (map, asOf);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<(decimal Rate, DateOnly? AsOf)?> FetchPairAsync(
        CurrencyCode from,
        CurrencyCode to,
        CancellationToken ct)
    {
        if (from == to) return (1m, DateOnly.FromDateTime(DateTime.UtcNow));

        var fetched = await FetchLatestRatesAsync(from, ct);
        if (fetched is null) return null;

        var targetKey = to.Value == "USDT" || to.Value == "USDC" ? "USD" : to.Value;
        if (!fetched.Value.Rates.TryGetValue(targetKey, out var rate) || rate <= 0)
            return null;

        return (rate, fetched.Value.AsOf);
    }

    private static bool TryReadDecimal(JsonElement element, out decimal rate)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out rate))
            return true;
        return decimal.TryParse(element.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out rate);
    }
}
