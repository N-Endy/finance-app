using System.Text.Json;
using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using FinanceOS.Domain.Services;
using FinanceOS.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceOS.Infrastructure.Services;

public sealed class AssistantService(
    FinanceDbContext db,
    TenantAccessor tenant,
    AccountMetricsHelper metrics,
    BudgetPlanningService budgetService,
    BusinessTaxService businessService,
    ForecastInsightsService insightsService,
    OpenAiLedgerClient llm)
{
    public async Task<AssistantResponseDto> AskAsync(string message, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var ccy = owner.BaseCurrency;
        var today = MoneyMapping.Today();
        var (start, end) = MoneyMapping.MonthBounds(today);

        var month = await insightsService.MonthTotalsAsync(owner, start, end, ct);
        var spendable = await insightsService.BuildSpendableAsync(owner, ct);
        var budget = await budgetService.BudgetAsync(ct);
        var remainingSpend = budget.Where(b => b.Category is not "Betting").Sum(b => Math.Max(0, b.Remaining.Minor ?? 0));
        var housing = await insightsService.HousingMoneyAsync(owner, ct);
        var businesses = await businessService.BusinessesAsync(ct);
        var violations = await budgetService.ViolationsAsync(ct);
        var yearStart = new DateOnly(today.Year, 1, 1);
        var familyYear = await db.Transactions.AsNoTracking()
            .Include(t => t.Category)
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= yearStart && t.Category != null && t.Category.IsFamily && t.Currency == ccy)
            .SumAsync(t => t.AmountMinor, ct);

        var open = violations.Where(v => v.IsOpen).ToList();
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.OwnerId == owner.Id && a.IsActive).ToListAsync(ct);
        var accMetrics = await metrics.LoadBatchAsync(accounts, ct);

        var facts = new List<LedgerFact>
        {
            new("Base currency", ccy.Value, "confirmed"),
            Fact("Actually spendable", spendable.Amount),
            Fact("This month income", month.Income),
            Fact("This month personal expenses", month.Expenses),
            Fact("This month savings", month.Savings),
            Fact("This month family support", month.FamilySupport),
            Fact("This month transfers (not expenses)", month.Transfers),
            Fact("Remaining spend envelopes", MoneyDto.Of(remainingSpend, ccy, Provenance.Confirmed)),
            Fact("Discretionary monthly allowance", owner.MonthlyDiscretionaryAllowanceMinor is long allowance
                ? MoneyDto.Of(allowance, ccy, Provenance.Confirmed)
                : MoneyDto.Unknown("Monthly allowance not set", ccy)),
            Fact("Housing goal", housing.Amount),
            new("Housing summary", housing.Sentence, "plan"),
            Fact("Family support this year", MoneyDto.Of(familyYear, ccy, Provenance.Confirmed)),
            new("Open rule violations", open.Count == 0 ? "none" : $"{open.Count}: {open[0].Message}", "confirmed")
        };

        if (month.Betting.Minor > 0) facts.Add(Fact("This month betting recorded", month.Betting));

        foreach (var biz in businesses)
        {
            facts.Add(Fact($"{biz.Name} revenue", biz.Revenue));
            facts.Add(Fact($"{biz.Name} expenses", biz.Expenses));
            facts.Add(Fact($"{biz.Name} net", biz.Net));
        }

        foreach (var acc in accounts)
        {
            var eff = accMetrics[acc.Id].EffectiveBalance;
            facts.Add(Fact($"{acc.Name} balance", eff));
        }

        if (llm.IsConfigured)
        {
            var userPrompt = $"Question: {message}\n\nFacts:\n{LedgerFacts.ToJson(facts)}";
            var text = await llm.CompleteAsync(LedgerFacts.SystemPrompt, userPrompt, ct);
            if (!string.IsNullOrWhiteSpace(text))
            {
                return new AssistantResponseDto(message, text, Evidence(facts, ccy), false, LedgerFacts.MissingLabels(facts));
            }
        }

        var lower = message.ToLowerInvariant();
        AssistantAnswer answer;

        if (LooksLikeBettingAdvice(lower))
        {
            answer = AssistantEngine.FromFacts(message,
                "UNKNOWN. Finance OS does not give betting advice. I can restate recorded betting spend from the ledger, not what to wager.",
                [], "Betting advice");
        }
        else if (accounts.FirstOrDefault(a => lower.Contains(a.Name.ToLowerInvariant()) || lower.Contains(a.Slug.ToLowerInvariant())) is { } matchedAcc &&
                 (lower.Contains("balance") || lower.Contains("how much")))
        {
            var accBal = accMetrics[matchedAcc.Id].EffectiveBalance;
            answer = accBal.Minor is null
                ? AssistantEngine.FromFacts($"What is my {matchedAcc.Name} balance?",
                    $"UNKNOWN. Confirm the current {matchedAcc.Name} balance on Accounts before I can restate it.",
                    [], $"{matchedAcc.Name} current balance")
                : AssistantEngine.FromFacts($"What is my {matchedAcc.Name} balance?",
                    $"The latest recorded {matchedAcc.Name} figure is {accBal.Formatted} ({accBal.ProvenanceLabel}).",
                    []);
        }
        else if (lower.Contains("afford") || lower.Contains("purchase") || lower.Contains("buy"))
        {
            var parsed = QuickEntryParser.Parse(message, today, new Dictionary<string, string>(), ccy);
            var amount = parsed.AmountMinor ?? 10_000;
            answer = AssistantEngine.AffordPurchase(amount, spendable.Amount.Minor ?? 0, remainingSpend, spendable.Amount.Minor is not null, ccy);
        }
        else if (lower.Contains("weekend") || lower.Contains("safely spend"))
        {
            var remainingDays = Math.Max(1, end.DayNumber - today.DayNumber);
            answer = AssistantEngine.WeekendSpend(remainingSpend, remainingDays, ccy);
        }
        else if (lower.Contains("disappearing") || lower.Contains("what happened"))
        {
            var bettingText = month.Betting.Minor > 0 ? $", betting {month.Betting.Formatted}" : "";
            answer = AssistantEngine.FromFacts("What happened to my money this month?",
                $"This month: income {month.Income.Formatted}, personal expenses {month.Expenses.Formatted}, savings {month.Savings.Formatted}, family {month.FamilySupport.Formatted}, business {month.CareerBusiness.Formatted}{bettingText}. Transfers {month.Transfers.Formatted} are capital movements.",
                []);
        }
        else if (lower.Contains("move") || lower.Contains("housing") || lower.Contains("rent"))
        {
            answer = AssistantEngine.FromFacts("Am I on track with my housing goal?", housing.Sentence,
                housing.Explain.Lines.Select(l => new ExplainLine(l.Label, l.Amount.Minor, ccy, Provenance.Confirmed, l.Note)).ToList());
        }
        else if (lower.Contains("allowance") || lower.Contains("discretionary"))
        {
            var cap = owner.MonthlyDiscretionaryAllowanceMinor;
            answer = cap is null
                ? AssistantEngine.FromFacts("How much is my spending allowance?",
                    "A monthly discretionary allowance is not set in Settings. Configure one to track your spending ceiling.",
                    [])
                : AssistantEngine.FromFacts("How much is my spending allowance?",
                    $"Your configured monthly discretionary allowance is {Money.FromMajor(cap.Value / 100m, ccy)}.",
                    []);
        }
        else if (lower.Contains("family") && (lower.Contains("year") || lower.Contains("given") || lower.Contains("how much")))
        {
            answer = AssistantEngine.FromFacts("How much have I given my family this year?",
                $"Recorded family support this year is {Money.FromMajor(familyYear / 100m, ccy)}.",
                []);
        }
        else if (businesses.Count > 0 && (
                 businesses.Any(b => lower.Contains(b.Name.ToLowerInvariant()) || lower.Contains(b.Slug.ToLowerInvariant())) ||
                 lower.Contains("business") || lower.Contains("venture") || lower.Contains("company")))
        {
            var targetBiz = businesses.FirstOrDefault(b => lower.Contains(b.Name.ToLowerInvariant()) || lower.Contains(b.Slug.ToLowerInvariant())) ?? businesses[0];
            var bizCcy = CurrencyCode.Parse(targetBiz.Currency, ccy);
            answer = AssistantEngine.FromFacts($"How is {targetBiz.Name} performing?",
                $"{targetBiz.Name} revenue {targetBiz.Revenue.Formatted}, expenses {targetBiz.Expenses.Formatted}, net {targetBiz.Net.Formatted}.",
                targetBiz.Lines.Select(l => new ExplainLine(l.Category, l.Amount.Minor, bizCcy, Provenance.Confirmed, null)).ToList());
        }
        else if (lower.Contains("following") || lower.Contains("on track") || lower.Contains("plan"))
        {
            answer = AssistantEngine.FromFacts("Am I following my financial plan?",
                open.Count == 0
                    ? "No open rule violations are recorded. Continue recording every transaction and reconciling accounts."
                    : $"There are {open.Count} open rule flags. First: {open[0].Message}",
                []);
        }
        else
        {
            answer = AssistantEngine.FromFacts(message,
                "I can answer from your ledger, budget envelopes, and confirmed balances. Ask about spendable cash, this month's spending, account balances, businesses, goals, or whether you are on track.",
                []);
        }

        return new AssistantResponseDto(
            answer.Question, answer.Answer,
            answer.Evidence.Select(MoneyMapping.Line).ToList(),
            answer.UsedEstimate, answer.MissingFacts);
    }

    public async Task<AiPaydayAllocationPlanDto> RecommendPaydayAllocationsAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var unassignedDto = await budgetService.GetUnassignedCashAsync(ct);
        var unassignedMinor = unassignedDto.UnassignedCash.Minor ?? 0;
        var unassignedMajor = unassignedMinor > 0 ? unassignedMinor / 100m : 0m;
        var ccy = owner.BaseCurrency;

        var envelopes = await db.Envelopes.AsNoTracking().Where(e => e.OwnerId == owner.Id && e.IsActive).ToListAsync(ct);
        if (envelopes.Count == 0 || unassignedMajor <= 0)
        {
            return new AiPaydayAllocationPlanDto(
                unassignedMajor, ccy.Value, [], 0,
                unassignedMajor <= 0
                    ? "All liquid cash is currently assigned. No unassigned funds to distribute."
                    : "No active envelopes found. Create envelopes before running allocation.");
        }

        if (llm.IsConfigured)
        {
            try
            {
                var envSummary = envelopes.Select(e => new { e.Id, e.Name, Class = e.Class.ToString(), e.Purpose, e.IsEssential });
                var system = """
                    You are Finance OS AI Co-Pilot, an elite zero-based budgeting advisor.
                    Give every unit of currency a specific job until unassigned cash equals exactly zero.
                    Priority: 1. Committed bills & essentials, 2. Everyday living, 3. Emergency & savings, 4. Discretionary.
                    Return strict JSON:
                    {
                      "recommendations": [
                        { "envelopeId": "guid", "envelopeName": "string", "recommendedAmount": number, "rationale": "short explanation" }
                      ],
                      "summaryRationale": "string"
                    }
                    The sum of recommendedAmount MUST EXACTLY equal the target amount.
                    """;
                var user = $"Target unassigned cash: {unassignedMajor} {ccy.Value}.\nAvailable envelopes:\n{JsonSerializer.Serialize(envSummary)}";
                var json = await llm.CompleteJsonAsync(system, user, ct);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    using var doc = JsonDocument.Parse(json);
                    if (doc.RootElement.TryGetProperty("recommendations", out var recsElem) && recsElem.GetArrayLength() > 0)
                    {
                        var recList = new List<AiEnvelopeRecommendation>();
                        var runningSum = 0m;
                        foreach (var item in recsElem.EnumerateArray())
                        {
                            if (!Guid.TryParse(item.GetProperty("envelopeId").GetString(), out var envId)) continue;
                            var env = envelopes.FirstOrDefault(e => e.Id == envId);
                            if (env is null) continue;
                            var amt = item.TryGetProperty("recommendedAmount", out var amtProp) ? amtProp.GetDecimal() : 0m;
                            var rat = item.TryGetProperty("rationale", out var ratProp) ? ratProp.GetString() ?? "" : "";
                            recList.Add(new AiEnvelopeRecommendation(env.Id, env.Name, env.Class.ToString(), amt, rat));
                            runningSum += amt;
                        }

                        if (recList.Count > 0)
                        {
                            var summary = doc.RootElement.TryGetProperty("summaryRationale", out var sumProp)
                                ? sumProp.GetString() ?? "Balanced zero-based allocation."
                                : "Balanced zero-based allocation.";
                            var diff = unassignedMajor - runningSum;
                            if (diff != 0)
                            {
                                recList[0] = recList[0] with { RecommendedAmount = Math.Max(0, recList[0].RecommendedAmount + diff) };
                            }
                            return new AiPaydayAllocationPlanDto(unassignedMajor, ccy.Value, recList, unassignedMajor, summary);
                        }
                    }
                }
            }
            catch { }
        }

        var recommendations = new List<AiEnvelopeRecommendation>();
        var committed = envelopes.Where(e => e.Class is EnvelopeClass.Committed or EnvelopeClass.Housing || e.IsEssential).ToList();
        var spend = envelopes.Where(e => e.Class == EnvelopeClass.Spend && !committed.Contains(e)).ToList();
        var savings = envelopes.Where(e => e.Class is EnvelopeClass.Savings or EnvelopeClass.Emergency or EnvelopeClass.Buffer or EnvelopeClass.Sinking && !committed.Contains(e)).ToList();

        var activeBuckets = new List<(List<Envelope> Envs, decimal Weight, string Label)>();
        if (committed.Count > 0) activeBuckets.Add((committed, 0.50m, "Committed Bills & Essentials"));
        if (spend.Count > 0) activeBuckets.Add((spend, 0.30m, "Everyday Living & Discretionary"));
        if (savings.Count > 0) activeBuckets.Add((savings, 0.20m, "Savings, Buffer & Reserves"));

        if (activeBuckets.Count == 0)
        {
            activeBuckets.Add((envelopes, 1.0m, "Active Envelopes"));
        }

        var totalWeight = activeBuckets.Sum(b => b.Weight);
        decimal allocatedTotal = 0m;

        for (var bIdx = 0; bIdx < activeBuckets.Count; bIdx++)
        {
            var (envs, weight, label) = activeBuckets[bIdx];
            var pool = bIdx == activeBuckets.Count - 1
                ? unassignedMajor - allocatedTotal
                : decimal.Round(unassignedMajor * (weight / totalWeight), 2, MidpointRounding.AwayFromZero);
            allocatedTotal += pool;

            var perEnv = decimal.Round(pool / envs.Count, 2, MidpointRounding.AwayFromZero);
            var running = 0m;
            for (var i = 0; i < envs.Count; i++)
            {
                var env = envs[i];
                var amt = i == envs.Count - 1 ? pool - running : perEnv;
                running += amt;
                recommendations.Add(new AiEnvelopeRecommendation(env.Id, env.Name, env.Class.ToString(), amt, $"Zero-based allocation from {label} pool."));
            }
        }

        return new AiPaydayAllocationPlanDto(
            unassignedMajor, ccy.Value, recommendations, recommendations.Sum(r => r.RecommendedAmount),
            $"Deterministic zero-based allocation giving every unit of {ccy.Value} a job across bills, living expenses, and savings.");
    }

    public async Task<NaturalLanguageParseResultDto> ParseNaturalLanguageEntryAsync(NaturalLanguageParseRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.OwnerId == owner.Id && a.IsActive).ToListAsync(ct);
        var envelopes = await db.Envelopes.AsNoTracking().Where(e => e.OwnerId == owner.Id && e.IsActive).ToListAsync(ct);
        var categories = await db.Categories.AsNoTracking().Where(c => c.OwnerId == owner.Id).ToListAsync(ct);
        var refDate = request.ReferenceDate ?? MoneyMapping.Today();

        if (accounts.Count == 0)
        {
            return new NaturalLanguageParseResultDto(false, null, "None", null, null, "Please create at least one account before recording transactions.", ["No accounts exist."]);
        }

        if (llm.IsConfigured && !string.IsNullOrWhiteSpace(request.Input))
        {
            try
            {
                var accList = accounts.Select(a => new { a.Id, a.Slug, a.Name, Currency = a.Currency.Value });
                var envList = envelopes.Select(e => new { e.Id, e.Slug, e.Name });
                var catList = categories.Select(c => new { c.Id, c.Slug, c.Name, c.IsBusiness, c.IsBetting });

                var system = $$"""
                    You are Finance OS AI Co-Pilot. Extract transaction details from user free-text into strict JSON.
                    Today's Date: {{refDate:yyyy-MM-dd}}.
                    User Base Currency: {{owner.BaseCurrency.Value}}.
                    Valid Accounts: {{JsonSerializer.Serialize(accList)}}
                    Valid Envelopes: {{JsonSerializer.Serialize(envList)}}
                    Valid Categories: {{JsonSerializer.Serialize(catList)}}
                    Output JSON Schema:
                    {
                      "date": "YYYY-MM-DD",
                      "type": "Expense" | "Income" | "Transfer",
                      "amount": number,
                      "currency": "ISO-4217 code e.g. USD, EUR, GBP, NGN, CAD, AUD, USDT",
                      "accountId": "guid-string",
                      "counterpartyAccountId": "guid-string or null",
                      "envelopeId": "guid-string or null",
                      "categoryId": "guid-string or null",
                      "merchant": "string or null",
                      "description": "clean title string",
                      "isBusiness": boolean,
                      "summary": "1 sentence recap"
                    }
                    """;

                var json = await llm.CompleteJsonAsync(system, request.Input, ct);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    using var doc = JsonDocument.Parse(json);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("amount", out var amtProp) && amtProp.GetDecimal() > 0)
                    {
                        var amt = amtProp.GetDecimal();
                        var date = DateOnly.TryParse(root.TryGetProperty("date", out var dtProp) ? dtProp.GetString() : null, out var d) ? d : refDate;
                        var typeStr = root.TryGetProperty("type", out var tProp) ? tProp.GetString() ?? "Expense" : "Expense";
                        var accIdStr = root.TryGetProperty("accountId", out var aProp) ? aProp.GetString() : null;
                        var acc = (Guid.TryParse(accIdStr, out var aid) ? accounts.FirstOrDefault(a => a.Id == aid) : null)
                                  ?? accounts.FirstOrDefault(a => a.AllowsDailySpending) ?? accounts[0];
                        var ccyRaw = root.TryGetProperty("currency", out var cProp) ? cProp.GetString() : null;
                        var ccy = CurrencyCode.Parse(ccyRaw, acc.Currency);

                        Guid? counterId = root.TryGetProperty("counterpartyAccountId", out var cpProp) && Guid.TryParse(cpProp.GetString(), out var cpid)
                            ? accounts.FirstOrDefault(a => a.Id == cpid)?.Id : null;
                        Guid? envId = root.TryGetProperty("envelopeId", out var eProp) && Guid.TryParse(eProp.GetString(), out var eid)
                            ? envelopes.FirstOrDefault(e => e.Id == eid)?.Id : null;
                        Guid? catId = root.TryGetProperty("categoryId", out var catProp) && Guid.TryParse(catProp.GetString(), out var cid)
                            ? categories.FirstOrDefault(c => c.Id == cid)?.Id : null;

                        var merchant = root.TryGetProperty("merchant", out var mProp) ? mProp.GetString() : null;
                        var desc = root.TryGetProperty("description", out var descProp) ? descProp.GetString() ?? "Transaction" : "Transaction";
                        var isBiz = root.TryGetProperty("isBusiness", out var bProp) && bProp.GetBoolean();
                        var summary = root.TryGetProperty("summary", out var sProp) ? sProp.GetString() ?? $"Record {typeStr} of {Money.FromMajor(amt, ccy)} on {acc.Name}." : $"Record {typeStr} of {Money.FromMajor(amt, ccy)} on {acc.Name}.";

                        var proposed = new TransactionWriteRequest(
                            date, typeStr, acc.Id, counterId, amt, 0, ccy.Value,
                            catId, envId, null, null, null, desc, merchant, null, null, isBiz, false);

                        return new NaturalLanguageParseResultDto(
                            true, proposed, acc.Name,
                            envelopes.FirstOrDefault(e => e.Id == envId)?.Name,
                            categories.FirstOrDefault(c => c.Id == catId)?.Name,
                            summary, []);
                    }
                }
            }
            catch { }
        }

        var hints = accounts.ToDictionary(a => a.Slug, a => a.Slug, StringComparer.OrdinalIgnoreCase);
        foreach (var a in accounts) hints.TryAdd(a.Name.ToLowerInvariant(), a.Slug);
        var parsed = QuickEntryParser.Parse(request.Input, refDate, hints, owner.BaseCurrency);

        if (parsed.AmountMinor is null || parsed.AmountMinor <= 0)
        {
            return new NaturalLanguageParseResultDto(
                false, null, accounts[0].Name, null, null,
                $"Could not extract transaction amount from your text. Mention an amount (e.g. '{owner.BaseCurrency.Format(45m)}').",
                ["Amount was not recognized."]);
        }

        var matchedAccount = (parsed.AccountHint is not null ? accounts.FirstOrDefault(a => a.Slug == parsed.AccountHint) : null)
                             ?? accounts.FirstOrDefault(a => a.AllowsDailySpending) ?? accounts[0];
        var matchedCounter = parsed.CounterpartyHint is not null ? accounts.FirstOrDefault(a => a.Slug == parsed.CounterpartyHint) : null;
        var matchedCat = parsed.CategoryHint is not null ? categories.FirstOrDefault(c => c.Slug == parsed.CategoryHint) : null;
        var matchedEnv = parsed.EnvelopeHint is not null
            ? envelopes.FirstOrDefault(e => e.Slug == parsed.EnvelopeHint)
            : matchedCat?.EnvelopeId is Guid ceid ? envelopes.FirstOrDefault(e => e.Id == ceid) : null;

        var amountMajor = parsed.AmountMinor.Value / 100m;
        var txType = parsed.Type?.ToString() ?? "Expense";
        var effectiveCcy = parsed.Currency;

        var draftTx = new TransactionWriteRequest(
            parsed.Date, txType, matchedAccount.Id, matchedCounter?.Id,
            amountMajor, 0, effectiveCcy.Value,
            matchedCat?.Id, matchedEnv?.Id, null, null, null,
            parsed.Description, null, null, string.Join(',', parsed.Tags), parsed.IsBusiness, false);

        return new NaturalLanguageParseResultDto(
            true, draftTx, matchedAccount.Name, matchedEnv?.Name, matchedCat?.Name,
            $"Staged {txType} of {Money.FromMajor(amountMajor, effectiveCcy)} on {matchedAccount.Name}.",
            parsed.Questions);
    }

    private static bool LooksLikeBettingAdvice(string lower) =>
        (lower.Contains("bet") || lower.Contains("wager") || lower.Contains("odds"))
        && (lower.Contains("should") || lower.Contains("advice") || lower.Contains("tip") || lower.Contains("pick"));

    private static LedgerFact Fact(string label, MoneyDto money) =>
        new(label, money.Formatted, money.ProvenanceLabel, money.Minor);

    private static List<ExplainLineDto> Evidence(IReadOnlyList<LedgerFact> facts, CurrencyCode ccy) =>
        facts
            .Where(f => f.Minor is not null)
            .Select(f => new ExplainLineDto(f.Label, MoneyDto.Of(f.Minor!.Value, ccy, Provenance.Confirmed), f.Provenance))
            .ToList();
}
