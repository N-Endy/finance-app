using System.Net;
using System.Text;
using FinanceOS.Domain;
using FinanceOS.Infrastructure.Services;

namespace FinanceOS.Api.Tests;

public class FxRateClientTests
{
    [Fact]
    public async Task Fetch_reads_multi_currency_rates_from_feed()
    {
        var client = new FxRateClient(new HttpClient(new StubHandler
        {
            Reply = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"rates":{"NGN":1480.25,"EUR":0.92,"GBP":0.79},"time_last_update_utc":"Sun, 27 Sep 2026 00:00:00 +0000"}""", Encoding.UTF8, "application/json")
            }
        })
        { BaseAddress = new Uri("https://open.er-api.com/") });

        var fetched = await client.FetchPairAsync(CurrencyCode.Usd, CurrencyCode.Eur, CancellationToken.None);

        Assert.NotNull(fetched);
        Assert.Equal(0.92m, fetched.Value.Rate);
        Assert.Equal(new DateOnly(2026, 9, 27), fetched.Value.AsOf);
    }

    [Fact]
    public async Task Fetch_returns_null_on_error_or_missing_currency()
    {
        var failing = new FxRateClient(new HttpClient(new StubHandler
        {
            Reply = new HttpResponseMessage(HttpStatusCode.InternalServerError)
        })
        { BaseAddress = new Uri("https://open.er-api.com/") });
        Assert.Null(await failing.FetchPairAsync(CurrencyCode.Usd, CurrencyCode.Ngn, CancellationToken.None));

        var missing = new FxRateClient(new HttpClient(new StubHandler
        {
            Reply = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"rates":{"EUR":0.9}}""", Encoding.UTF8, "application/json")
            }
        })
        { BaseAddress = new Uri("https://open.er-api.com/") });
        Assert.Null(await missing.FetchPairAsync(CurrencyCode.Usd, CurrencyCode.Jpy, CancellationToken.None));
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        public HttpResponseMessage Reply { get; set; } = new(HttpStatusCode.OK);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Reply);
    }
}
