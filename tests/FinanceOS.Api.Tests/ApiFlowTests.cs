using System.Net;
using System.Net.Http.Json;
using FinanceOS.Application.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace FinanceOS.Api.Tests;

[CollectionDefinition("ApiFlow", DisableParallelization = true)]
public class ApiFlowCollection;

[Collection("ApiFlow")]
public class ApiFlowTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly WebApplicationFactory<Program> _factory;

    public ApiFlowTests(WebApplicationFactory<Program> factory)
    {
        _factory = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Testing"));
    }

    private async Task<(HttpClient Client, string Email)> RegisterUserAsync(
        string name = "Global User",
        string baseCurrency = "USD",
        string archetype = "zero_based")
    {
        var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });
        var email = $"user-{Guid.NewGuid():N}@financeos.test";
        var res = await client.PostAsJsonAsync("/api/v1/auth/register",
            new RegisterRequest(name, email, "StrongPassword!2026", baseCurrency, archetype));
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (client, email);
    }

    [Fact]
    public async Task New_user_initial_balance_and_savings_vault_and_budget_targets_work_on_day_one()
    {
        var (client, _) = await RegisterUserAsync("Elena", "EUR", "zero_based");

        // 1. Add a new checking account with €2,500 initial balance -> immediately confirmed, NOT UNKNOWN
        var createAcc = await client.PostAsJsonAsync("/api/v1/accounts", new CreateAccountRequest(
            "N26 Checking", "N26", "DailySpending", "EUR", 2_500m, "Daily EUR spending"));
        Assert.Equal(HttpStatusCode.OK, createAcc.StatusCode);
        var checking = await createAcc.Content.ReadFromJsonAsync<AccountDto>();
        Assert.NotNull(checking);
        Assert.Equal("EUR", checking!.Currency);
        Assert.NotNull(checking.LatestBalance);
        Assert.Equal(250_000, checking.LatestBalance!.Minor);
        Assert.Equal("€2,500.00", checking.LatestBalance.Formatted);

        // 2. Add a SavingsVault with €1,500 -> MUST be included in Confirmed Net Worth
        var createVault = await client.PostAsJsonAsync("/api/v1/accounts", new CreateAccountRequest(
            "Trade Republic Vault", "Trade Republic", "SavingsVault", "EUR", 1_500m, "Emergency reserve"));
        Assert.Equal(HttpStatusCode.OK, createVault.StatusCode);

        var dashboard = await client.GetFromJsonAsync<DashboardDto>("/api/v1/dashboard");
        Assert.NotNull(dashboard);
        Assert.Equal("EUR", dashboard!.BaseCurrency);
        Assert.Equal(400_000, dashboard.NetWorth.Minor);
        Assert.Equal("€4,000.00", dashboard.NetWorth.Formatted);
        Assert.DoesNotContain("₦", dashboard.NetWorth.Formatted + dashboard.SpendableSentence + dashboard.EmergencySentence);

        // 3. Save a planned monthly budget target on a template envelope -> persists cleanly (AllocationPlan auto-created)
        var updateBudget = await client.PutAsJsonAsync("/api/v1/budget/Groceries%20%26%20Nutrition", new { amount = 600m });
        Assert.Equal(HttpStatusCode.OK, updateBudget.StatusCode);

        var budget = await client.GetFromJsonAsync<BudgetItemDto[]>("/api/v1/budget");
        Assert.NotNull(budget);
        var groceries = Assert.Single(budget!, b => b.Category == "Groceries & Nutrition");
        Assert.Equal(60_000, groceries.Budget.Minor);
        Assert.Equal("€600.00", groceries.Budget.Formatted);
    }

    [Fact]
    public async Task Multi_tenant_idor_protection_blocks_cross_tenant_transactions_and_subscriptions()
    {
        var (alice, _) = await RegisterUserAsync("Alice", "USD", "zero_based");
        var (bob, _) = await RegisterUserAsync("Bob", "GBP", "zero_based");

        var aliceAccounts = await alice.GetFromJsonAsync<AccountDto[]>("/api/v1/accounts");
        var aliceChecking = aliceAccounts![0];

        // Bob tries to read Alice's reconciliation -> 400
        var reconAttempt = await bob.GetAsync($"/api/v1/accounts/{aliceChecking.Id}/reconciliation");
        Assert.Equal(HttpStatusCode.BadRequest, reconAttempt.StatusCode);

        // Bob tries to create a transaction against Alice's account -> 400 (IDOR closed!)
        var txAttempt = await bob.PostAsJsonAsync("/api/v1/transactions", new TransactionWriteRequest(
            DateOnly.FromDateTime(DateTime.UtcNow), "Expense", aliceChecking.Id, null, 50m, 0m, "USD",
            null, null, null, null, null, "Malicious debit", null, null, null, false, false));
        Assert.Equal(HttpStatusCode.BadRequest, txAttempt.StatusCode);

        // Alice creates a subscription
        var subRes = await alice.PostAsJsonAsync("/api/v1/subscriptions", new SubscriptionWriteRequest(
            "Cloud Storage", 9.99m, "USD", "Monthly", aliceChecking.Id,
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)), "Software", false));
        Assert.Equal(HttpStatusCode.OK, subRes.StatusCode);
        var aliceSub = await subRes.Content.ReadFromJsonAsync<SubscriptionDto>();

        // Bob tries to modify or delete Alice's subscription -> 400 (IDOR closed!)
        var bobAccounts = await bob.GetFromJsonAsync<AccountDto[]>("/api/v1/accounts");
        var subUpdateAttempt = await bob.PutAsJsonAsync($"/api/v1/subscriptions/{aliceSub!.Id}", new SubscriptionWriteRequest(
            "Hacked", 999m, "GBP", "Monthly", bobAccounts![0].Id,
            DateOnly.FromDateTime(DateTime.UtcNow.AddDays(1)), "Hacked", false));
        Assert.Equal(HttpStatusCode.BadRequest, subUpdateAttempt.StatusCode);

        var subDeleteAttempt = await bob.DeleteAsync($"/api/v1/subscriptions/{aliceSub.Id}");
        Assert.Equal(HttpStatusCode.BadRequest, subDeleteAttempt.StatusCode);

        // Alice's ledger has zero transactions and subscription is untouched
        var aliceTxs = await alice.GetFromJsonAsync<TransactionDto[]>("/api/v1/transactions");
        Assert.Empty(aliceTxs!);
        var aliceSubs = await alice.GetFromJsonAsync<SubscriptionDto[]>("/api/v1/subscriptions");
        Assert.Single(aliceSubs!, s => s.Name == "Cloud Storage");
    }

    [Fact]
    public async Task Multi_currency_net_worth_and_fx_conversion_api_flow()
    {
        var (client, _) = await RegisterUserAsync("Global Nomad", "USD", "blank");

        // USD account: $1,000
        await client.PostAsJsonAsync("/api/v1/accounts", new CreateAccountRequest("Chase USD", "Chase", "DailySpending", "USD", 1_000m));
        // CAD account: CA$500
        await client.PostAsJsonAsync("/api/v1/accounts", new CreateAccountRequest("TD Canada", "TD", "SavingsVault", "CAD", 500m));

        // Without FX rate, CAD must NOT be added 1:1
        var beforeFx = await client.GetFromJsonAsync<DashboardDto>("/api/v1/dashboard");
        Assert.Equal(100_000, beforeFx!.NetWorth.Minor); // $1,000 only

        // Add CAD -> USD = 0.72
        var fxRes = await client.PostAsJsonAsync("/api/v1/exchange-rates", new
        {
            from = "CAD",
            to = "USD",
            rate = 0.72m,
            asOf = DateOnly.FromDateTime(DateTime.UtcNow),
            source = "manual"
        });
        Assert.Equal(HttpStatusCode.OK, fxRes.StatusCode);

        // Now Net Worth = $1,000 + (CA$500 * 0.72 = $360) = $1,360
        var afterFx = await client.GetFromJsonAsync<DashboardDto>("/api/v1/dashboard");
        Assert.Equal(136_000, afterFx!.NetWorth.Minor);
        Assert.Equal("$1,360.00", afterFx.NetWorth.Formatted);
    }

    [Fact]
    public async Task Tax_reserve_counts_only_business_revenue_never_business_expenses()
    {
        var (client, _) = await RegisterUserAsync("Indie Founder", "USD", "solopreneur");

        var accounts = await client.GetFromJsonAsync<AccountDto[]>("/api/v1/accounts");
        var bizAcc = accounts!.First(a => a.Slug == "business-operating");

        // Log $2,000 Business Expense
        var expRes = await client.PostAsJsonAsync("/api/v1/businesses/primary-venture/transactions", new BusinessTransactionRequest(
            "Expense", "Hosting", 2_000m, "USD", bizAcc.Id, DateOnly.FromDateTime(DateTime.UtcNow), "Cloud hosting", null));
        Assert.Equal(HttpStatusCode.OK, expRes.StatusCode);

        // Tax reserve YTD gross revenue MUST STILL BE $0!
        var taxAfterExp = await client.GetFromJsonAsync<TaxReserveStatusDto>("/api/v1/business/tax-reserve");
        Assert.Equal(0, taxAfterExp!.GrossBusinessRevenueYtd.Minor);
        Assert.Equal(0, taxAfterExp.TargetTaxReserveRequired.Minor);

        // Log $10,000 Business Revenue and set tax reserve to 20%
        await client.PostAsJsonAsync("/api/v1/businesses/primary-venture/transactions", new BusinessTransactionRequest(
            "Revenue", "Client Revenue", 10_000m, "USD", bizAcc.Id, DateOnly.FromDateTime(DateTime.UtcNow), "Client retainer", null));
        var taxUpdate = await client.PutAsJsonAsync("/api/v1/business/tax-reserve", new UpdateTaxSettingsRequest(20m, "Quarterly", null));
        Assert.Equal(HttpStatusCode.OK, taxUpdate.StatusCode);

        var taxAfterRev = await taxUpdate.Content.ReadFromJsonAsync<TaxReserveStatusDto>();
        Assert.Equal(1_000_000, taxAfterRev!.GrossBusinessRevenueYtd.Minor); // $10,000
        Assert.Equal(200_000, taxAfterRev.TargetTaxReserveRequired.Minor);    // 20% = $2,000
    }

    [Fact]
    public async Task Dynamic_income_sources_holdings_and_realtime_balance_lifecycle()
    {
        var (client, _) = await RegisterUserAsync("Maya", "CAD", "fifty_thirty_twenty");
        var accounts = await client.GetFromJsonAsync<AccountDto[]>("/api/v1/accounts");
        var checking = accounts!.First(a => a.Slug == "primary-checking");

        // Set opening snapshot of CA$4,000
        await client.PostAsJsonAsync($"/api/v1/accounts/{checking.Id}/snapshots", new SnapshotRequest(
            4_000m, "CAD", DateOnly.FromDateTime(DateTime.UtcNow), "Confirmed", "Opening", "opening"));

        // Create dynamic income source
        var incRes = await client.PostAsJsonAsync("/api/v1/income-sources", new IncomeSourceWriteRequest(
            "Tech Salary", 5_000m, "CAD", 15, "Reliable", checking.Id, "Primary reliable salary"));
        Assert.Equal(HttpStatusCode.OK, incRes.StatusCode);
        var inc = await incRes.Content.ReadFromJsonAsync<IncomeSourceDto>();
        Assert.Equal("CA$5,000.00", inc!.ExpectedAmount.Formatted);

        // Create holding with units & cost basis
        var holdRes = await client.PostAsJsonAsync("/api/v1/holdings", new CreateHoldingRequest(
            "Vanguard S&P 500", "CAD", 0m, "Confirmed", null, "Liquid", "Retirement ETF", null, true, false, 10m, 100m, 125m, "VFV", "ETF"));
        Assert.Equal(HttpStatusCode.OK, holdRes.StatusCode);
        var holding = await holdRes.Content.ReadFromJsonAsync<HoldingDto>();
        Assert.Equal(125_000, holding!.Amount.Minor); // 10 * 125 = CA$1,250
        Assert.Equal(250m, holding.UnrealizedPnLMajor);

        // Expense transaction updates live balance automatically, void restores it
        var txRes = await client.PostAsJsonAsync("/api/v1/transactions", new TransactionWriteRequest(
            DateOnly.FromDateTime(DateTime.UtcNow), "Expense", checking.Id, null, 250m, 0m, "CAD",
            null, null, null, null, null, "Groceries", "Loblaws", null, null, false, false));
        Assert.Equal(HttpStatusCode.OK, txRes.StatusCode);
        var tx = await txRes.Content.ReadFromJsonAsync<TransactionDto>();

        accounts = await client.GetFromJsonAsync<AccountDto[]>("/api/v1/accounts");
        Assert.Equal(375_000, accounts!.First(a => a.Id == checking.Id).LatestBalance!.Minor);

        await client.PostAsync($"/api/v1/transactions/{tx!.Id}/void", null);
        accounts = await client.GetFromJsonAsync<AccountDto[]>("/api/v1/accounts");
        Assert.Equal(400_000, accounts!.First(a => a.Id == checking.Id).LatestBalance!.Minor);
    }

    [Fact]
    public async Task Household_partner_deletion_never_deletes_primary_owner_workspace()
    {
        var (alice, _) = await RegisterUserAsync("Alice Owner", "USD", "zero_based");
        var (bob, _) = await RegisterUserAsync("Bob Partner", "USD", "zero_based");

        var invite = await (await alice.PostAsJsonAsync("/api/v1/household/invite", new HouseholdInviteRequest("Partner")))
            .Content.ReadFromJsonAsync<HouseholdInviteResultDto>();
        Assert.NotNull(invite);
        Assert.StartsWith("/join?token=", invite!.InviteLink);

        var joinRes = await bob.PostAsJsonAsync("/api/v1/household/join", new HouseholdJoinRequest(invite.Token));
        Assert.Equal(HttpStatusCode.OK, joinRes.StatusCode);

        // Bob deletes HIS own account -> Alice's account & workspace MUST survive intact!
        var delBob = await bob.DeleteAsync("/api/v1/data/account");
        Assert.Equal(HttpStatusCode.OK, delBob.StatusCode);

        var aliceMe = await alice.GetFromJsonAsync<AuthStatusDto>("/api/v1/auth/me");
        Assert.True(aliceMe!.Authenticated);
        var aliceAccounts = await alice.GetFromJsonAsync<AccountDto[]>("/api/v1/accounts");
        Assert.NotEmpty(aliceAccounts!);
    }

    [Fact]
    public async Task Change_password_and_account_purge_lifecycle()
    {
        var (client, email) = await RegisterUserAsync("Security User", "GBP", "zero_based");

        // Change password
        var changeRes = await client.PostAsJsonAsync("/api/v1/auth/change-password",
            new ChangePasswordRequest("StrongPassword!2026", "NewerStrongerPass!99"));
        Assert.Equal(HttpStatusCode.OK, changeRes.StatusCode);

        await client.PostAsync("/api/v1/auth/logout", null);

        // Old password fails
        var oldLogin = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, "StrongPassword!2026"));
        Assert.Equal(HttpStatusCode.BadRequest, oldLogin.StatusCode);

        // New password succeeds
        var newLogin = await client.PostAsJsonAsync("/api/v1/auth/login", new LoginRequest(email, "NewerStrongerPass!99"));
        Assert.Equal(HttpStatusCode.OK, newLogin.StatusCode);

        // Delete account
        var delRes = await client.DeleteAsync("/api/v1/data/account");
        Assert.Equal(HttpStatusCode.OK, delRes.StatusCode);

        var afterDel = await client.GetAsync("/api/v1/dashboard");
        Assert.Equal(HttpStatusCode.Unauthorized, afterDel.StatusCode);
    }

    [Fact]
    public async Task AiCoPilot_forecast_and_debt_simulation_operate_in_user_currency()
    {
        var (client, _) = await RegisterUserAsync("Global Pro", "GBP", "zero_based");

        var parseRes = await client.PostAsJsonAsync("/api/v1/transactions/ai-parse",
            new NaturalLanguageParseRequest("Spent £32.50 at Pret for lunch yesterday"));
        Assert.Equal(HttpStatusCode.OK, parseRes.StatusCode);
        var parsed = await parseRes.Content.ReadFromJsonAsync<NaturalLanguageParseResultDto>();
        Assert.True(parsed!.Success);
        Assert.Equal(32.50m, parsed.ProposedTransaction!.Amount);
        Assert.Equal("GBP", parsed.ProposedTransaction.Currency);

        var radar = await client.GetFromJsonAsync<BurnVelocityRadarDto>("/api/v1/budget/velocity-radar");
        Assert.NotNull(radar);

        var forecast = await client.GetFromJsonAsync<CashFlowForecastDto>("/api/v1/forecast/cash-flow");
        Assert.Equal(90, forecast!.DailyTimeline.Count);
        Assert.Equal("GBP", forecast.CurrentLiquidCash.CurrencyCode);

        await client.PostAsJsonAsync("/api/v1/liabilities", new LiabilityWriteRequest(
            "Barclaycard", null, "Barclays", 2_000m, 1_500m, "GBP", 19.9m, 120m, null, null));
        var sim = await client.GetFromJsonAsync<DebtPayoffSimulationDto>("/api/v1/debt/payoff-simulation?extraMonthly=100");
        Assert.Equal("GBP", sim!.TotalDebtBalance.CurrencyCode);
        Assert.True(sim.Avalanche.TotalMonthsToDebtFree > 0);
    }
}
