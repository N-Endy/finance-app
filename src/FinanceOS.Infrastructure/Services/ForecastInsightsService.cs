using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using FinanceOS.Domain.Services;
using FinanceOS.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceOS.Infrastructure.Services;

public sealed class ForecastInsightsService(
    FinanceDbContext db,
    TenantAccessor tenant,
    AccountMetricsHelper metrics,
    BudgetPlanningService budgetService,
    WealthService wealthService,
    BusinessTaxService businessService)
{
    public async Task<DashboardDto> DashboardAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var today = MoneyMapping.Today();
        var (start, end) = MoneyMapping.MonthBounds(today);

        var netWorth = await BuildNetWorthAsync(owner, ct);
        var spendable = await BuildSpendableAsync(owner, ct);
        var month = await MonthTotalsAsync(owner, start, end, ct);
        var (emergency, emergencySentence) = await EmergencyFundStatusAsync(owner, ct);
        var housing = await HousingMoneyAsync(owner, ct);
        var actions = await GenerateActionsAsync(owner, today, ct);
        var unknowns = await UnknownFactsAsync(owner, ct);

        var income = month.Income.Minor ?? 0;
        var saved = (month.Savings.Minor ?? 0) + (month.Investments.Minor ?? 0);
        string savingsRate = income <= 0
            ? "Savings rate is UNKNOWN this month because no income has been recorded yet."
            : $"This month you directed {Money.FromMajor(saved / 100m, owner.BaseCurrency)} of {Money.FromMajor(income / 100m, owner.BaseCurrency)} ({(saved * 100m / income):0.#}%) toward savings and investments.";

        return new DashboardDto(
            owner.BaseCurrency.Value,
            netWorth.Result,
            await LiquidCashAsync(owner, ct),
            await InvestmentsMoneyAsync(owner, ct),
            emergency,
            emergencySentence,
            housing.Amount,
            housing.Sentence,
            month.Income,
            month.Expenses,
            month.Savings,
            month.Investments,
            savingsRate,
            spendable.Amount,
            spendable.Sentence,
            month,
            actions.Select(a => a.Title).Take(8).ToList(),
            unknowns);
    }

    public async Task<ExplainDto> ExplainAsync(string metric, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        return metric.ToLowerInvariant() switch
        {
            "net-worth" or "networth" => await BuildNetWorthAsync(owner, ct),
            "spendable" => (await BuildSpendableAsync(owner, ct)).Explain,
            "housing" or "housing-gap" => (await HousingMoneyAsync(owner, ct)).Explain,
            "savings-rate" => await SavingsRateExplainAsync(owner, ct),
            var name when name.StartsWith("budget-", StringComparison.Ordinal) =>
                await BudgetExplainAsync(name["budget-".Length..], ct),
            _ => throw new DomainException($"No explanation is registered for '{metric}'.")
        };
    }

    public async Task<IReadOnlyList<MoneyMapNodeDto>> MoneyMapAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var nodes = new List<MoneyMapNodeDto>();

        var accounts = await db.Accounts.AsNoTracking().Where(a => a.OwnerId == owner.Id && a.IsActive).OrderBy(a => a.Name).ToListAsync(ct);
        var incomeSources = await db.IncomeSources.AsNoTracking().Where(i => i.OwnerId == owner.Id && i.IsActive).OrderBy(i => i.Name).ToListAsync(ct);
        var allPlans = await db.AllocationPlans.AsNoTracking().Include(p => p.Lines).ThenInclude(l => l.Envelope)
            .Where(p => p.OwnerId == owner.Id).ToListAsync(ct);
        var activePlans = allPlans.Where(p => p.IsActive).ToList();
        var plans = activePlans.Count > 0 ? activePlans : allPlans;
        var envelopes = await db.Envelopes.AsNoTracking().Where(e => e.OwnerId == owner.Id && e.IsActive).OrderBy(e => e.Name).ToListAsync(ct);
        var goals = await db.Goals.AsNoTracking().Where(g => g.OwnerId == owner.Id && g.IsActive).OrderBy(g => g.Name).ToListAsync(ct);

        foreach (var income in incomeSources)
        {
            var childAccountNodes = new List<string>();
            if (income.DestinationAccountId is Guid destId)
            {
                var targetAcc = accounts.FirstOrDefault(a => a.Id == destId);
                if (targetAcc != null) childAccountNodes.Add($"{targetAcc.Slug}-node");
            }
            if (childAccountNodes.Count == 0 && accounts.Count > 0)
            {
                var clearing = accounts.FirstOrDefault(a => a.Role == AccountRole.Clearing) ?? accounts[0];
                childAccountNodes.Add($"{clearing.Slug}-node");
            }

            nodes.Add(new MoneyMapNodeDto(
                $"income-{income.Slug}",
                income.Name,
                "income",
                MoneyDto.Of(income.ExpectedAmountMinor, income.Currency, Provenance.Plan),
                string.IsNullOrWhiteSpace(income.Rule) ? $"{income.Reliability} monthly income." : income.Rule,
                $"Around day {income.ExpectedDayOfMonth} of the month.",
                "Spending before assigning to envelopes leaves essential bills and savings unfunded.",
                childAccountNodes));
        }

        var accountMetrics = await metrics.LoadBatchAsync(accounts, ct);
        foreach (var account in accounts)
        {
            var effective = accountMetrics[account.Id].EffectiveBalance;
            var childNodes = new List<string>();
            childNodes.AddRange(envelopes.Where(e => e.DefaultFundingAccountId == account.Id).Select(e => $"env-{e.Slug}"));
            childNodes.AddRange(goals.Where(g => g.FundingAccountId == account.Id).Select(g => $"goal-{g.Slug}"));

            var kind = account.Role switch
            {
                AccountRole.Clearing => "clearing",
                AccountRole.DailySpending => "spending",
                AccountRole.StrategicBuffer => "buffer",
                AccountRole.SavingsVault or AccountRole.GoalVault => "vault",
                AccountRole.CashOnHand => "cash",
                AccountRole.BusinessCard => "business",
                _ => account.AllowsDailySpending ? "spending" : "account"
            };

            nodes.Add(new MoneyMapNodeDto(
                $"{account.Slug}-node",
                account.Name,
                kind,
                effective,
                string.IsNullOrWhiteSpace(account.Job) ? $"{account.Institution} operating account." : account.Job,
                string.IsNullOrWhiteSpace(account.WhenToUse) ? "Follow designated operational purpose." : account.WhenToUse,
                string.IsNullOrWhiteSpace(account.DoNotPutHere) ? "Treating this as unallocated cash disrupts the monthly plan." : $"Do not put: {account.DoNotPutHere}",
                childNodes));
        }

        foreach (var env in envelopes)
        {
            var line = plans.SelectMany(p => p.Lines).FirstOrDefault(l => l.EnvelopeId == env.Id);
            var amount = line?.AmountMinor is long m
                ? MoneyDto.Of(m, owner.BaseCurrency, Provenance.Plan)
                : MoneyDto.Unknown("Unallocated envelope target.", owner.BaseCurrency);

            var childGoals = goals.Where(g => g.Slug == env.Slug || g.Name.Equals(env.Name, StringComparison.OrdinalIgnoreCase))
                .Select(g => $"goal-{g.Slug}").ToList();

            var kind = env.Class switch
            {
                EnvelopeClass.Spend => "spend",
                EnvelopeClass.Committed => "bills",
                EnvelopeClass.Sinking => "sinking",
                EnvelopeClass.Savings or EnvelopeClass.Emergency => "vault",
                EnvelopeClass.Business => "business",
                _ => "envelope"
            };

            nodes.Add(new MoneyMapNodeDto(
                $"env-{env.Slug}",
                env.Name,
                kind,
                amount,
                string.IsNullOrWhiteSpace(env.Purpose) ? $"{env.Class} envelope allocation." : env.Purpose,
                string.IsNullOrWhiteSpace(env.UseRule) ? "Spend only within monthly envelope balance." : env.UseRule,
                "Overspending this envelope depletes other categories or requires manual rebalancing.",
                childGoals));
        }

        foreach (var goal in goals)
        {
            var current = await wealthService.GoalCurrentAsync(owner, goal, ct);
            nodes.Add(new MoneyMapNodeDto(
                $"goal-{goal.Slug}",
                goal.Name,
                "goal",
                current,
                string.IsNullOrWhiteSpace(goal.Rule) ? $"Target milestone of {Money.FromMajor(goal.TargetMinor / 100m, goal.Currency)}." : goal.Rule,
                goal.Deadline.HasValue ? $"Target date: {goal.Deadline.Value:yyyy-MM-dd}" : "Ongoing savings goal",
                "Withdrawing from this goal delays your targeted financial milestone.",
                []));
        }

        return nodes;
    }

    public async Task<SpendingVelocityDto> GetSpendingVelocityAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var today = MoneyMapping.Today();
        var (start, end) = MoneyMapping.MonthBounds(today);
        var month = await MonthTotalsAsync(owner, start, end, ct);
        var spendable = await BuildSpendableAsync(owner, ct);

        var daysInMonth = DateTime.DaysInMonth(today.Year, today.Month);
        var daysElapsed = Math.Max(1, today.Day);
        var daysRemaining = Math.Max(1, daysInMonth - today.Day + 1);

        var spendableMinor = Math.Max(0, spendable.Amount.Minor ?? 0);
        var monthToDateExpensesMinor = Math.Max(0, month.Expenses.Minor ?? 0);

        var actualDailySpendMinor = monthToDateExpensesMinor / daysElapsed;
        var allowedBurnPerDayMinor = daysRemaining > 0 ? spendableMinor / daysRemaining : 0;

        var pacingRatio = allowedBurnPerDayMinor > 0
            ? Math.Round((decimal)actualDailySpendMinor / allowedBurnPerDayMinor, 2)
            : (monthToDateExpensesMinor > 0 ? 1.5m : 0m);

        string status;
        string sentence;
        if (spendableMinor <= 0)
        {
            status = "Exhausted";
            sentence = "No spendable daily-envelope pool is assigned yet for this month. Assign cash to a Spend envelope on Budget.";
        }
        else if (pacingRatio <= 0.85m)
        {
            status = "UnderBudget";
            sentence = $"Spending is well paced at {Money.FromMajor(actualDailySpendMinor / 100m, owner.BaseCurrency)}/day vs {Money.FromMajor(allowedBurnPerDayMinor / 100m, owner.BaseCurrency)}/day allowed.";
        }
        else if (pacingRatio <= 1.05m)
        {
            status = "OnTrack";
            sentence = $"Pacing on target: burning {Money.FromMajor(actualDailySpendMinor / 100m, owner.BaseCurrency)}/day with {daysRemaining} days remaining.";
        }
        else
        {
            status = "BurningFast";
            sentence = $"Burning faster than target ({Money.FromMajor(actualDailySpendMinor / 100m, owner.BaseCurrency)}/day vs {Money.FromMajor(allowedBurnPerDayMinor / 100m, owner.BaseCurrency)}/day allowed). Slow down to stay on budget.";
        }

        var projectedMonthEndMinor = actualDailySpendMinor * daysInMonth;

        return new SpendingVelocityDto(
            MoneyDto.Of(allowedBurnPerDayMinor, owner.BaseCurrency, Provenance.Confirmed),
            MoneyDto.Of(actualDailySpendMinor, owner.BaseCurrency, Provenance.Confirmed),
            pacingRatio,
            status,
            daysRemaining,
            daysElapsed,
            MoneyDto.Of(projectedMonthEndMinor, owner.BaseCurrency, Provenance.Confirmed),
            MoneyDto.Of(monthToDateExpensesMinor, owner.BaseCurrency, Provenance.Confirmed),
            MoneyDto.Of(spendableMinor, owner.BaseCurrency, Provenance.Confirmed),
            sentence);
    }

    public async Task<BurnVelocityRadarDto> GetBurnVelocityRadarAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var today = MoneyMapping.Today();
        var (start, end) = MoneyMapping.MonthBounds(today);
        var daysElapsed = Math.Max(1, today.Day);
        var totalDays = DateTime.DaysInMonth(today.Year, today.Month);
        var daysRemaining = Math.Max(0, totalDays - daysElapsed);

        var envelopes = await db.Envelopes.AsNoTracking().Where(e => e.OwnerId == owner.Id && e.IsActive).ToListAsync(ct);
        var txs = await db.Transactions.AsNoTracking()
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= start && t.Date <= end && t.Type == TransactionType.Expense && t.Currency == owner.BaseCurrency)
            .ToListAsync(ct);

        // Tenant-scoped assignments query (no cross-tenant table scan!)
        var assignments = await db.Assignments.AsNoTracking()
            .Where(a => a.OwnerId == owner.Id && a.AsOf >= start && a.AsOf <= end && a.Currency == owner.BaseCurrency)
            .ToListAsync(ct);

        var radarItems = new List<EnvelopeBurnRadarItem>();
        var warningCount = 0;

        foreach (var env in envelopes)
        {
            var assignedMinor = assignments.Where(a => a.EnvelopeId == env.Id).Sum(a => a.AmountMinor);
            var spentMinor = txs.Where(t => t.EnvelopeId == env.Id).Sum(t => t.AmountMinor);
            var remainingMinor = assignedMinor - spentMinor;

            var dailyBurnMinor = (decimal)spentMinor / daysElapsed;
            var dailyBurnMajor = decimal.Round(dailyBurnMinor / 100m, 2);

            int? daysToDepletion = null;
            string status;
            string message;

            if (remainingMinor <= 0 && (assignedMinor > 0 || spentMinor > 0))
            {
                status = "Critical";
                message = assignedMinor > 0
                    ? $"Over budget by {Money.FromMajor(Math.Abs(remainingMinor) / 100m, owner.BaseCurrency)}. Rebalance from another envelope."
                    : $"Spent {Money.FromMajor(spentMinor / 100m, owner.BaseCurrency)} with no assigned funds yet.";
                warningCount++;
            }
            else if (dailyBurnMinor > 0 && remainingMinor > 0)
            {
                var estDays = (int)(remainingMinor / dailyBurnMinor);
                daysToDepletion = estDays;
                if (estDays < daysRemaining)
                {
                    status = "Caution";
                    message = $"Spending pace will exhaust this envelope in ~{estDays} days ({daysRemaining - estDays} days before month-end).";
                    warningCount++;
                }
                else
                {
                    status = "OnTrack";
                    message = $"Pacing safely. At current rate, envelope will sustain for ~{estDays} days.";
                }
            }
            else
            {
                status = "OnTrack";
                message = "Pacing safely with minimal activity recorded this cycle.";
            }

            radarItems.Add(new EnvelopeBurnRadarItem(
                env.Id, env.Name, env.Class.ToString(),
                MoneyDto.Of(assignedMinor, owner.BaseCurrency, Provenance.Confirmed),
                MoneyDto.Of(spentMinor, owner.BaseCurrency, Provenance.Confirmed),
                MoneyDto.Of(remainingMinor, owner.BaseCurrency, Provenance.Confirmed),
                dailyBurnMajor, daysRemaining, daysToDepletion, status, message));
        }

        var assessment = warningCount == 0
            ? "All envelopes are burning sustainably within their monthly pace."
            : $"{warningCount} envelope{(warningCount > 1 ? "s are" : " is")} burning faster than month-end trajectory. Consider rebalancing.";

        return new BurnVelocityRadarDto(daysElapsed, totalDays, radarItems, assessment);
    }

    public async Task<CashFlowForecastDto> GetCashFlowForecastAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var today = MoneyMapping.Today();
        var ccy = owner.BaseCurrency;

        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.OwnerId == owner.Id && a.IsActive && a.Currency == ccy && a.Role != AccountRole.InvestmentBroker && a.Role != AccountRole.ExternalWallet)
            .ToListAsync(ct);
        var liquidMetrics = await metrics.LoadBatchAsync(accounts, ct);
        var liquidCashMinor = 0L;
        foreach (var acc in accounts)
        {
            var bal = liquidMetrics[acc.Id].EffectiveBalance;
            if (bal.Minor is > 0) liquidCashMinor += bal.Minor.Value;
        }

        var monthAgo = today.AddDays(-30);
        var trailingExpenses = await db.Transactions.AsNoTracking()
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= monthAgo && t.Date <= today && t.Type == TransactionType.Expense && t.Currency == ccy)
            .SumAsync(t => (long?)t.AmountMinor, ct) ?? 0L;

        var trailingIncome = await db.Transactions.AsNoTracking()
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= monthAgo && t.Date <= today &&
                        (t.Type == TransactionType.Income || t.Type == TransactionType.BusinessRevenue) && t.Currency == ccy)
            .SumAsync(t => (long?)t.AmountMinor, ct) ?? 0L;

        var incomeSources = await db.IncomeSources.AsNoTracking()
            .Where(i => i.OwnerId == owner.Id && i.IsActive && i.Currency == ccy)
            .ToListAsync(ct);
        var subscriptions = await db.Subscriptions.AsNoTracking()
            .Where(s => s.OwnerId == owner.Id && s.IsActive && s.Currency == ccy)
            .ToListAsync(ct);
        var recurringItems = await db.RecurringItems.AsNoTracking()
            .Where(r => r.OwnerId == owner.Id && r.IsActive && r.Currency == ccy && r.AmountMinor > 0)
            .ToListAsync(ct);
        var liabilities = await db.Liabilities.AsNoTracking()
            .Where(l => l.OwnerId == owner.Id && l.IsActive && l.BalanceMinor > 0 && l.Currency == ccy)
            .ToListAsync(ct);

        var scheduledMonthlyIncome = incomeSources.Sum(i => i.ExpectedAmountMinor);
        var effectiveMonthlyIncome = scheduledMonthlyIncome > 0 ? scheduledMonthlyIncome : trailingIncome;

        var monthlyBurnMinor = trailingExpenses > 0
            ? trailingExpenses
            : subscriptions.Sum(s => s.AmountMinor) + recurringItems.Sum(r => r.AmountMinor ?? 0) + liabilities.Sum(l => l.MonthlyPaymentMinor);

        var dailyBaselineBurn = trailingExpenses > 0 ? trailingExpenses / 30m : 0m;

        var commitments = new List<ForecastCommitmentItem>();
        var timeline = new List<DayForecastPoint>(90);

        var runningBalance = (decimal)liquidCashMinor;
        var runningInflows = 0m;
        var runningOutflows = 0m;
        var lowestDip = runningBalance;
        var lowestDipDate = today;

        DayForecastPoint point30 = null!;
        DayForecastPoint point60 = null!;
        DayForecastPoint point90 = null!;

        for (var offset = 1; offset <= 90; offset++)
        {
            var date = today.AddDays(offset);
            var daysInDateMonth = DateTime.DaysInMonth(date.Year, date.Month);
            var dayInflows = 0m;
            var dayOutflows = dailyBaselineBurn;

            if (incomeSources.Count > 0)
            {
                foreach (var src in incomeSources)
                {
                    var payDay = Math.Min(src.ExpectedDayOfMonth, daysInDateMonth);
                    if (date.Day == payDay && src.ExpectedAmountMinor > 0)
                    {
                        dayInflows += src.ExpectedAmountMinor;
                        if (offset <= 30)
                        {
                            commitments.Add(new ForecastCommitmentItem(date, src.Name, "Income", MoneyDto.Of(src.ExpectedAmountMinor, ccy, Provenance.Plan), "Income"));
                        }
                    }
                }
            }
            else if (trailingIncome > 0 && date.Day == Math.Min(1, daysInDateMonth))
            {
                dayInflows += trailingIncome;
                if (offset <= 30)
                {
                    commitments.Add(new ForecastCommitmentItem(date, "Estimated Monthly Income (from trailing 30d)", "Income", MoneyDto.Of(trailingIncome, ccy, Provenance.Estimate), "Income"));
                }
            }

            foreach (var rec in recurringItems)
            {
                var billDay = Math.Min(rec.DayOfMonth, daysInDateMonth);
                if (date.Day == billDay && rec.AmountMinor is > 0)
                {
                    dayOutflows += rec.AmountMinor.Value;
                    if (offset <= 30)
                    {
                        commitments.Add(new ForecastCommitmentItem(date, rec.Name, "Bill", MoneyDto.Of(rec.AmountMinor.Value, ccy, Provenance.Plan), rec.Kind));
                    }
                }
            }

            foreach (var sub in subscriptions)
            {
                var dueDay = Math.Min(sub.NextBillingDate.Day, daysInDateMonth);
                if (dueDay == date.Day && sub.AmountMinor > 0)
                {
                    dayOutflows += sub.AmountMinor;
                    if (offset <= 30)
                    {
                        commitments.Add(new ForecastCommitmentItem(date, sub.Name, "Subscription", MoneyDto.Of(sub.AmountMinor, ccy, Provenance.Plan), "Committed"));
                    }
                }
            }

            foreach (var liab in liabilities)
            {
                var dueDay = Math.Min(liab.DueDate?.Day ?? 15, daysInDateMonth);
                if (dueDay == date.Day && liab.MonthlyPaymentMinor > 0)
                {
                    dayOutflows += liab.MonthlyPaymentMinor;
                    if (offset <= 30)
                    {
                        commitments.Add(new ForecastCommitmentItem(date, $"{liab.Name} payment", "Debt", MoneyDto.Of(liab.MonthlyPaymentMinor, ccy, Provenance.Plan), "Debt"));
                    }
                }
            }

            runningInflows += dayInflows;
            runningOutflows += dayOutflows;
            runningBalance += dayInflows - dayOutflows;

            if (runningBalance < lowestDip)
            {
                lowestDip = runningBalance;
                lowestDipDate = date;
            }

            var pt = new DayForecastPoint(
                offset, date,
                MoneyDto.Of((long)runningBalance, ccy, Provenance.Estimate),
                MoneyDto.Of((long)runningInflows, ccy, Provenance.Estimate),
                MoneyDto.Of((long)runningOutflows, ccy, Provenance.Estimate));

            timeline.Add(pt);
            if (offset == 30) point30 = pt;
            if (offset == 60) point60 = pt;
            if (offset == 90) point90 = pt;
        }

        int? runwayDays = null;
        decimal? runwayMonths = null;
        string runwayStatus;

        var netMonthlyBurn = monthlyBurnMinor - effectiveMonthlyIncome;
        if (monthlyBurnMinor <= 0)
        {
            runwayStatus = "Infinite";
        }
        else if (netMonthlyBurn <= 0)
        {
            runwayStatus = "Infinite";
        }
        else
        {
            var dailyNetBurn = netMonthlyBurn / 30m;
            runwayDays = dailyNetBurn > 0 ? (int)(liquidCashMinor / dailyNetBurn) : 999;
            runwayMonths = Math.Round((decimal)runwayDays.Value / 30.41m, 1);
            runwayStatus = runwayDays >= 180 ? "Healthy" : runwayDays >= 60 ? "Caution" : "Critical";
        }

        var insights = new List<string>();
        if (monthlyBurnMinor <= 0)
        {
            insights.Add("Record expenses, subscriptions, or recurring bills to unlock burn-rate and cash runway projections.");
        }
        else if (runwayStatus == "Infinite")
        {
            insights.Add("Cash flow is net positive: scheduled/trailing inflows comfortably cover monthly burn.");
        }
        else
        {
            insights.Add($"Liquid runway is approximately {runwayMonths:F1} months ({runwayDays} days) at your current net burn pace.");
        }

        if (lowestDip < 0)
        {
            insights.Add($"Warning: Without additional inflows, projected cash dips negative on {lowestDipDate:MMM d, yyyy}.");
        }
        else
        {
            insights.Add($"Lowest projected cash point over the next 90 days is {Money.FromMajor(lowestDip / 100m, ccy).Format()} on {lowestDipDate:MMM d, yyyy}.");
        }

        return new CashFlowForecastDto(
            MoneyDto.Of(liquidCashMinor, ccy, Provenance.Confirmed),
            MoneyDto.Of(monthlyBurnMinor, ccy, Provenance.Estimate),
            runwayDays, runwayMonths, runwayStatus,
            point30, point60, point90,
            MoneyDto.Of((long)lowestDip, ccy, Provenance.Estimate),
            lowestDipDate, timeline, commitments, insights);
    }

    public async Task<IReadOnlyList<ActionDto>> ActionsAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        return await GenerateActionsAsync(owner, MoneyMapping.Today(), ct);
    }

    public async Task ResolveActionAsync(Guid id, ActionState state, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var action = await db.Actions.SingleOrDefaultAsync(a => a.Id == id && a.OwnerId == owner.Id, ct)
                     ?? throw new DomainException("Action not found.");
        action.State = state;
        action.ResolvedAtUtc = DateTime.UtcNow;
        if (state == ActionState.Snoozed) action.SnoozeUntil = MoneyMapping.Today().AddDays(1);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<AlertDto>> AlertsAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var alerts = new List<AlertDto>();
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.OwnerId == owner.Id && a.IsActive).ToListAsync(ct);
        var metricsByAccount = await metrics.LoadBatchAsync(accounts, ct);
        var accountById = accounts.ToDictionary(a => a.Id);

        foreach (var account in accounts)
        {
            var recon = metricsByAccount[account.Id].Reconciliation;
            if (recon.Status == ReconciliationStatus.Unreconciled)
            {
                alerts.Add(new AlertDto("Reconciliation", recon.Sentence));
            }
        }

        var budget = await budgetService.BudgetAsync(ct);
        foreach (var item in budget.Where(b => b.Status is "OverBudget" or "Warning"))
        {
            alerts.Add(new AlertDto(item.Status == "OverBudget" ? "Overspending" : "CashFlow", item.Sentence));
        }

        var today = MoneyMapping.Today();
        var (start, _) = MoneyMapping.MonthBounds(today);
        var emergencyGoal = await db.Goals.AsNoTracking()
            .FirstOrDefaultAsync(g => g.OwnerId == owner.Id && g.IsActive && (g.Kind == GoalKind.Emergency || g.Slug.Contains("emergency")), ct);
        if (emergencyGoal is { MonthlyContributionMinor: > 0 } && today.Day >= 25)
        {
            var emergencyMoved = await db.Transactions.AsNoTracking()
                .AnyAsync(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= start &&
                               (t.Description.Contains("Emergency") || (t.Envelope != null && t.Envelope.Class == EnvelopeClass.Emergency)), ct);
            if (!emergencyMoved)
            {
                alerts.Add(new AlertDto("MissedSavings",
                    $"The planned {MoneyDto.Of(emergencyGoal.MonthlyContributionMinor, emergencyGoal.Currency, Provenance.Plan).Formatted} emergency contribution has not been recorded this month."));
            }
        }

        var due = await db.Subscriptions.AsNoTracking()
            .Where(s => s.OwnerId == owner.Id && s.IsActive && s.NextBillingDate <= today.AddDays(7))
            .ToListAsync(ct);
        foreach (var sub in due)
        {
            if (!accountById.TryGetValue(sub.PaymentAccountId, out var subAcc)) continue;
            var eff = metricsByAccount[subAcc.Id].EffectiveBalance;
            if (eff.Minor is null)
            {
                alerts.Add(new AlertDto("SubscriptionFunding",
                    $"{MoneyDto.Of(sub.AmountMinor, sub.Currency, Provenance.Plan).Formatted} for {sub.Name} is due within 7 days from {subAcc.Name}, whose balance is unconfirmed."));
            }
            else if (sub.Currency == subAcc.Currency && eff.Minor < sub.AmountMinor)
            {
                alerts.Add(new AlertDto("SubscriptionFunding",
                    $"{subAcc.Name} needs {MoneyDto.Of(sub.AmountMinor - eff.Minor.Value, sub.Currency, Provenance.Plan).Formatted} before {sub.Name} renews."));
            }
        }

        return alerts.OrderBy(a => a.Priority switch
        {
            "Reconciliation" => 1,
            "CashFlow" => 2,
            "Overspending" => 3,
            "MissedSavings" => 4,
            "GoalDelay" => 5,
            _ => 6
        }).ToList();
    }

    public async Task<ReportDto> ReportAsync(string name, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var ccy = owner.BaseCurrency;
        var txs = await db.Transactions.AsNoTracking()
            .Include(t => t.Category)
            .Include(t => t.Account)
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= from && t.Date <= to)
            .ToListAsync(ct);

        IReadOnlyList<ExplainLineDto> lines;
        string summary;
        switch (name.ToLowerInvariant())
        {
            case "spending":
                var spend = txs.Where(t => t.Type == TransactionType.Expense && !t.IsBusiness && t.Category is not { IsBetting: true } && !t.IsTransfer && t.Currency == ccy)
                    .GroupBy(t => t.Category?.Name ?? "Other")
                    .Select(g => new ExplainLineDto(g.Key, MoneyDto.Of(g.Sum(x => x.AmountMinor), ccy, Provenance.Confirmed), null))
                    .ToList();
                summary = spend.Count == 0
                    ? "No personal expenses were recorded in this period."
                    : $"Personal spending in this period is {Money.FromMajor(spend.Sum(s => s.Amount.Minor ?? 0) / 100m, ccy)}.";
                lines = spend;
                break;

            case "family":
                var family = txs.Where(t => t.Category is { IsFamily: true })
                    .Select(t => new ExplainLineDto(t.Description, MoneyDto.Of(t.AmountMinor, t.Currency, Provenance.Confirmed), t.Notes))
                    .ToList();
                var baseFamSum = txs.Where(t => t.Category is { IsFamily: true } && t.Currency == ccy).Sum(t => t.AmountMinor);
                summary = $"Family support recorded in this period ({ccy}): {Money.FromMajor(baseFamSum / 100m, ccy)}. One-off transfers are not turned into recurring obligations.";
                lines = family;
                break;

            case "betting":
                var bets = txs.Where(t => t.Category is { IsBetting: true }).ToList();
                lines = bets.Select(t => new ExplainLineDto(t.Description, MoneyDto.Of(t.AmountMinor, t.Currency, Provenance.Confirmed), t.Notes)).ToList();
                var betSum = bets.Where(b => b.Currency == ccy).Sum(b => b.AmountMinor);
                summary = bets.Count == 0
                    ? $"No betting activity was recorded in this period. Monthly allocation is {Money.Zero(ccy)}."
                    : $"Betting deposits recorded ({ccy}): {Money.FromMajor(betSum / 100m, ccy)}. Net P&L remains UNKNOWN without stakes and winnings.";
                break;

            case "cash-flow":
                var income = txs.Where(t => t.Type is TransactionType.Income or TransactionType.BusinessRevenue && t.Currency == ccy).Sum(t => t.AmountMinor);
                var expense = txs.Where(t => t.Type is TransactionType.Expense or TransactionType.BusinessExpense or TransactionType.Fee && t.Currency == ccy).Sum(t => t.AmountMinor);
                lines =
                [
                    new ExplainLineDto("Income", MoneyDto.Of(income, ccy, Provenance.Confirmed), "Transfers excluded."),
                    new ExplainLineDto("Expenses and fees", MoneyDto.Of(expense, ccy, Provenance.Confirmed), "Own-account transfers excluded.")
                ];
                summary = $"Income {Money.FromMajor(income / 100m, ccy)} minus expenses and fees {Money.FromMajor(expense / 100m, ccy)} = {Money.FromMajor((income - expense) / 100m, ccy)}.";
                break;

            case "business":
                var biz = await businessService.PrimaryBusinessAsync(ct);
                summary = biz is null ? "No business registered." : $"{biz.Name} net: {biz.Net.Formatted}";
                lines = biz?.Lines.Select(l => new ExplainLineDto(l.Category, l.Amount, null)).ToList() ?? [];
                break;

            case "reconciliation":
                var recLines = new List<ExplainLineDto>();
                var activeRecAccounts = await db.Accounts.AsNoTracking().Where(a => a.OwnerId == owner.Id && a.IsActive).ToListAsync(ct);
                var recMetrics = await metrics.LoadBatchAsync(activeRecAccounts, ct);
                foreach (var account in activeRecAccounts)
                {
                    var recon = recMetrics[account.Id].Reconciliation;
                    recLines.Add(new ExplainLineDto(account.Name,
                        recon.DifferenceMinor is null
                            ? MoneyDto.Unknown(recon.Sentence, account.Currency)
                            : MoneyDto.Of(recon.DifferenceMinor.Value, account.Currency, Provenance.Confirmed),
                        recon.Sentence));
                }
                summary = recLines.Any(l => l.Amount.Formatted != "UNKNOWN" && l.Amount.Minor != 0)
                    ? "At least one account is UNRECONCILED."
                    : "No invented differences. Incomplete accounts stay UNKNOWN.";
                lines = recLines;
                break;

            case "net-worth":
                var nw = await BuildNetWorthAsync(owner, ct);
                return new ReportDto("net-worth", $"{from:yyyy-MM-dd} to {to:yyyy-MM-dd}", nw.Sentence, nw.Lines);

            default:
                summary = $"Report '{name}' uses recorded transactions only between {from:yyyy-MM-dd} and {to:yyyy-MM-dd}.";
                lines = txs.Select(t => new ExplainLineDto($"{t.Date:yyyy-MM-dd} {t.Description}", MoneyDto.Of(t.AmountMinor, t.Currency, Provenance.Confirmed), t.Type.ToString())).ToList();
                break;
        }

        return new ReportDto(name, $"{from:yyyy-MM-dd} to {to:yyyy-MM-dd}", summary, lines);
    }

    public async Task<SettingsDto> SettingsAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var family = await db.FamilyRecipients.AsNoTracking().Where(r => r.OwnerId == owner.Id && r.IsRecurring).ToListAsync(ct);

        return new SettingsDto(
            owner.DisplayName,
            owner.BaseCurrency.Value,
            owner.MonthlyDiscretionaryAllowanceMinor is null
                ? MoneyDto.Unknown("Monthly discretionary allowance not set.", owner.BaseCurrency)
                : MoneyDto.Of(owner.MonthlyDiscretionaryAllowanceMinor.Value, owner.BaseCurrency, Provenance.Confirmed),
            owner.WatchPercent,
            owner.WarningPercent,
            owner.OverBudgetPercent,
            owner.BusinessReinvestPercent,
            owner.BusinessPersonalPercent,
            owner.TaxReservePercent,
            owner.TaxSchedule,
            owner.NextTaxDeadline,
            family.Select(f => new FamilyLineDto(
                f.Id, f.Name,
                f.RecurringAmountMinor is null ? null : MoneyDto.Of(f.RecurringAmountMinor.Value, f.Currency, Provenance.Plan),
                f.Purpose, f.IsRecurring)).ToList());
    }

    public async Task UpdateSettingsAsync(UpdateSettingsRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);

        if (!string.IsNullOrWhiteSpace(request.BaseCurrency))
        {
            owner.BaseCurrency = MoneyMapping.ParseCurrency(request.BaseCurrency, owner.BaseCurrency);
        }

        if (request.MonthlyAllowance is not null)
        {
            if (request.MonthlyAllowance < 0) throw new DomainException("Monthly spending allowance cannot be negative.");
            owner.MonthlyDiscretionaryAllowanceMinor = Money.FromMajor(request.MonthlyAllowance.Value, owner.BaseCurrency).MinorUnits;
        }

        if (request.WatchPercent is int w && w is >= 10 and <= 100) owner.WatchPercent = w;
        if (request.WarningPercent is int warn && warn is >= 10 and <= 100) owner.WarningPercent = warn;
        if (request.OverBudgetPercent is int over && over is >= 50 and <= 200) owner.OverBudgetPercent = over;
        if (request.BusinessReinvestPercent is int r && request.BusinessPersonalPercent is int p)
        {
            if (r + p != 100) throw new DomainException("Business reinvestment and personal percentages must add to 100.");
            owner.BusinessReinvestPercent = r;
            owner.BusinessPersonalPercent = p;
        }
        if (request.TaxReservePercent is decimal tr)
        {
            if (tr is < 0 or > 80) throw new DomainException("Tax reserve percentage must be between 0 and 80.");
            owner.TaxReservePercent = tr;
        }
        if (!string.IsNullOrWhiteSpace(request.TaxSchedule)) owner.TaxSchedule = request.TaxSchedule.Trim();
        if (request.NextTaxDeadline.HasValue) owner.NextTaxDeadline = request.NextTaxDeadline.Value;

        await db.SaveChangesAsync(ct);
    }

    // Shared internal helpers used by AssistantService too
    public async Task<ExplainDto> BuildNetWorthAsync(Owner owner, CancellationToken ct)
    {
        var holdings = await db.Holdings.AsNoTracking().Where(h => h.OwnerId == owner.Id).ToListAsync(ct);
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.OwnerId == owner.Id && a.IsActive && a.IncludeInNetWorth &&
                        a.Role != AccountRole.ExternalWallet)
            .ToListAsync(ct);

        var accountMetrics = await metrics.LoadBatchAsync(accounts, ct);
        var items = new List<(string, long, CurrencyCode, Provenance, bool, bool, bool)>();
        var countedAccountIds = new HashSet<Guid>();

        foreach (var account in accounts)
        {
            var effective = accountMetrics[account.Id].EffectiveBalance;
            if (effective.Minor is null)
            {
                items.Add((account.Name, 0, account.Currency, Provenance.Unknown, true, false, false));
                continue;
            }

            countedAccountIds.Add(account.Id);
            var prov = Enum.TryParse<Provenance>(effective.Provenance, true, out var p) ? p : Provenance.Confirmed;
            items.Add((account.Name, effective.Minor.Value, account.Currency, prov, true, false, false));
        }

        foreach (var holding in holdings)
        {
            if (holding.Provenance == Provenance.Unknown) continue;
            // Avoid double-counting if this holding mirrors an already-included account balance
            if (holding.AccountId.HasValue && countedAccountIds.Contains(holding.AccountId.Value)) continue;
            items.Add((holding.Name, holding.AmountMinor, holding.Currency, holding.Provenance, holding.IncludeInNetWorth, holding.IsExpectedReceivable, false));
        }

        var liabilities = await db.Liabilities.AsNoTracking()
            .Where(l => l.OwnerId == owner.Id && l.IsActive && l.BalanceMinor > 0)
            .ToListAsync(ct);
        foreach (var liability in liabilities)
        {
            items.Add(($"{liability.Name} (Debt)", liability.BalanceMinor, liability.Currency, liability.Provenance, true, false, true));
        }

        var fixedAssets = await db.FixedAssets.AsNoTracking()
            .Where(f => f.OwnerId == owner.Id && f.IsActive && f.IncludeInNetWorth && f.CurrentValuationMinor > 0)
            .ToListAsync(ct);
        foreach (var asset in fixedAssets)
        {
            items.Add(($"{asset.Name} (Asset)", asset.CurrentValuationMinor, asset.Currency, Provenance.Confirmed, true, false, false));
        }

        var rates = await db.ExchangeRates.AsNoTracking().Where(r => r.OwnerId == owner.Id).ToListAsync(ct);
        var explanation = NetWorthCalculator.Calculate(items, rates, owner.BaseCurrency);

        return new ExplainDto(
            explanation.Metric,
            explanation.Sentence,
            explanation.Formula,
            explanation.Lines.Select(MoneyMapping.Line).ToList(),
            explanation.ResultMinor is null
                ? MoneyDto.Unknown("Confirm account and holding balances. Unconverted or unconfirmed items are listed in the breakdown.", owner.BaseCurrency)
                : MoneyDto.Of(explanation.ResultMinor.Value, owner.BaseCurrency, explanation.ResultProvenance));
    }

    public async Task<(MoneyDto Amount, string Sentence, ExplainDto Explain)> BuildSpendableAsync(Owner owner, CancellationToken ct)
    {
        var assignments = await db.Assignments.AsNoTracking()
            .Include(a => a.Envelope)
            .Join(db.Accounts.AsNoTracking(), a => a.AccountId, acc => acc.Id, (a, acc) => new { a, acc })
            .Where(x => x.a.OwnerId == owner.Id && x.acc.OwnerId == owner.Id)
            .ToListAsync(ct);

        var rows = assignments
            .Where(x => x.a.Envelope != null)
            .Select(x => (x.acc.Name, x.acc.Role, x.acc.AllowsDailySpending, x.a.Envelope!.Name, x.a.Envelope.Class, x.a.AmountMinor, x.a.Currency))
            .ToList();

        var result = SpendableCalculator.FromAssignments(rows, owner.BaseCurrency);
        var amount = MoneyDto.Of(result.SpendableMinor, owner.BaseCurrency, Provenance.Confirmed);
        var explain = new ExplainDto(
            "spendable", result.Sentence,
            "Actually spendable = unused spend-class envelopes that sit in a daily-spending account. Clearing, savings vaults, and unassigned cash are excluded.",
            result.Lines.Select(MoneyMapping.Line).ToList(), amount);
        return (amount, result.Sentence, explain);
    }

    public async Task<ThisMonthDto> MonthTotalsAsync(Owner owner, DateOnly start, DateOnly end, CancellationToken ct)
    {
        var ccy = owner.BaseCurrency;
        var txs = await db.Transactions.AsNoTracking()
            .Include(t => t.Category)
            .Include(t => t.Envelope)
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= start && t.Date <= end && t.Currency == ccy)
            .ToListAsync(ct);

        MoneyDto Sum(Func<LedgerTransaction, bool> pred) =>
            MoneyDto.Of(txs.Where(pred).Sum(t => t.AmountMinor), ccy, Provenance.Confirmed);

        return new ThisMonthDto(
            Sum(t => t.Type is TransactionType.Income or TransactionType.BusinessRevenue),
            Sum(t => t.Type == TransactionType.Expense && !t.IsBusiness && t.Category is not { IsBetting: true }),
            Sum(t => t.Type == TransactionType.Savings),
            Sum(t => t.Type == TransactionType.Investment),
            Sum(t => t.Category is { IsFamily: true }),
            Sum(t => t.IsBusiness || t.Type == TransactionType.BusinessExpense || (t.Envelope is { Class: EnvelopeClass.Business })),
            Sum(t => t.Category is { IsBetting: true }),
            Sum(t => t.IsTransfer));
    }

    public async Task<(MoneyDto Amount, string Sentence, ExplainDto Explain)> HousingMoneyAsync(Owner owner, CancellationToken ct)
    {
        var housingAcc = await db.Accounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.OwnerId == owner.Id && a.IsActive && (a.Slug.Contains("housing") || a.Slug.Contains("home") || a.Slug.Contains("rent")), ct);
        var housingGoal = await db.Goals.AsNoTracking()
            .FirstOrDefaultAsync(g => g.OwnerId == owner.Id && g.IsActive && (g.Kind == GoalKind.Housing || g.Kind == GoalKind.NextRent || g.Slug.Contains("housing")), ct);

        long? balanceMinor = null;
        if (housingGoal?.FundingAccountId is Guid goalAccId)
        {
            var linked = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == goalAccId && a.OwnerId == owner.Id, ct);
            if (linked != null) balanceMinor = (await metrics.GetEffectiveBalanceAsync(linked, ct)).Minor;
        }
        else if (housingAcc != null)
        {
            balanceMinor = (await metrics.GetEffectiveBalanceAsync(housingAcc, ct)).Minor;
        }

        if (housingGoal != null)
        {
            var target = MoneyDto.Of(housingGoal.TargetMinor, housingGoal.Currency, Provenance.Plan);
            var current = balanceMinor != null ? MoneyDto.Of(balanceMinor.Value, housingGoal.Currency, Provenance.Confirmed) : MoneyDto.Unknown("Balance unrecorded", housingGoal.Currency);
            var sentence = balanceMinor != null
                ? $"{housingGoal.Name}: {current.Formatted} saved toward {target.Formatted} target."
                : $"{housingGoal.Name} target is {target.Formatted}. Update your linked account balance to track progress.";
            var explain = new ExplainDto("housing-gap", sentence, $"Progress toward {housingGoal.Name}.",
                [new ExplainLineDto("Target", target, "Goal target")], current);
            return (current, sentence, explain);
        }

        if (housingAcc != null)
        {
            var current = balanceMinor != null ? MoneyDto.Of(balanceMinor.Value, housingAcc.Currency, Provenance.Confirmed) : MoneyDto.Unknown("Balance unrecorded", housingAcc.Currency);
            var sentence = balanceMinor != null
                ? $"Housing reserve balance in {housingAcc.Name} is {current.Formatted}."
                : $"Housing reserve in {housingAcc.Name} has no recorded balance yet.";
            var explain = new ExplainDto("housing-gap", sentence, "Housing reserve account progress.", [], current);
            return (current, sentence, explain);
        }

        var unk = MoneyDto.Unknown("No housing goal configured.", owner.BaseCurrency);
        var noSentence = "Create a Housing or Rent goal under Goals to track progress.";
        return (unk, noSentence, new ExplainDto("housing-gap", noSentence, "No housing goal configured.", [], unk));
    }

    private async Task<MoneyDto> LiquidCashAsync(Owner owner, CancellationToken ct)
    {
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.OwnerId == owner.Id && a.IsActive &&
                        a.Role != AccountRole.InvestmentBroker && a.Role != AccountRole.ExternalWallet)
            .ToListAsync(ct);

        var liquidMetrics = await metrics.LoadBatchAsync(accounts, ct);
        long confirmed = 0;
        var hasConfirmed = false;
        foreach (var account in accounts)
        {
            if (account.Currency != owner.BaseCurrency) continue;
            var eff = liquidMetrics[account.Id].EffectiveBalance;
            if (eff.Minor is not null && eff.ProvenanceLabel == "confirmed")
            {
                confirmed += eff.Minor.Value;
                hasConfirmed = true;
            }
        }

        return !hasConfirmed
            ? MoneyDto.Unknown("Confirm your liquid account balances on Accounts.", owner.BaseCurrency)
            : MoneyDto.Of(confirmed, owner.BaseCurrency, Provenance.Confirmed);
    }

    private async Task<MoneyDto> InvestmentsMoneyAsync(Owner owner, CancellationToken ct)
    {
        var rows = await db.Holdings.AsNoTracking()
            .Where(h => h.OwnerId == owner.Id && h.IncludeInNetWorth && !h.IsExpectedReceivable && h.Currency == owner.BaseCurrency)
            .ToListAsync(ct);
        var confirmed = rows.Where(h => h.Provenance == Provenance.Confirmed).Sum(h => h.AmountMinor);
        return confirmed == 0
            ? MoneyDto.Unknown("No confirmed investment holdings yet. Add holdings on Investments.", owner.BaseCurrency)
            : MoneyDto.Of(confirmed, owner.BaseCurrency, Provenance.Confirmed);
    }

    private async Task<(MoneyDto Amount, string Sentence)> EmergencyFundStatusAsync(Owner owner, CancellationToken ct)
    {
        var emAcc = await db.Accounts.AsNoTracking()
            .FirstOrDefaultAsync(a => a.OwnerId == owner.Id && a.IsActive && (a.Slug.Contains("emergency") || a.Role == AccountRole.SavingsVault), ct);
        var emGoal = await db.Goals.AsNoTracking()
            .FirstOrDefaultAsync(g => g.OwnerId == owner.Id && g.IsActive && (g.Kind == GoalKind.Emergency || g.Slug.Contains("emergency")), ct);

        long? minor = null;
        var ccy = emAcc?.Currency ?? emGoal?.Currency ?? owner.BaseCurrency;
        if (emAcc != null)
        {
            var eff = await metrics.GetEffectiveBalanceAsync(emAcc, ct);
            if (eff.Minor != null) minor = eff.Minor;
        }

        if (minor != null)
        {
            var m = MoneyDto.Of(minor.Value, ccy, Provenance.Confirmed);
            var s = emGoal != null
                ? $"Emergency fund is {m.Formatted} toward a {MoneyDto.Of(emGoal.TargetMinor, emGoal.Currency, Provenance.Plan).Formatted} target."
                : $"Emergency fund in {emAcc!.Name} is {m.Formatted}.";
            return (m, s);
        }

        if (emGoal != null)
        {
            var target = MoneyDto.Of(emGoal.TargetMinor, emGoal.Currency, Provenance.Plan);
            return (MoneyDto.Unknown("Emergency balance unrecorded", emGoal.Currency), $"Emergency target is {target.Formatted}. Record your balance on Accounts.");
        }

        return (MoneyDto.Unknown("No emergency fund configured", owner.BaseCurrency), "Create an emergency vault account or goal to track your safety reserve.");
    }

    private async Task<ExplainDto> SavingsRateExplainAsync(Owner owner, CancellationToken ct)
    {
        var (start, end) = MoneyMapping.MonthBounds(MoneyMapping.Today());
        var month = await MonthTotalsAsync(owner, start, end, ct);
        var income = month.Income.Minor ?? 0;
        var saved = (month.Savings.Minor ?? 0) + (month.Investments.Minor ?? 0);
        if (income == 0)
        {
            return new ExplainDto("savings-rate",
                "Savings rate is UNKNOWN this month because no income has been recorded.",
                "Savings + investments ÷ income, using recorded transactions only.",
                [], MoneyDto.Unknown("Record income first.", owner.BaseCurrency));
        }

        return new ExplainDto("savings-rate",
            $"You directed {Money.FromMajor(saved / 100m, owner.BaseCurrency)} of {Money.FromMajor(income / 100m, owner.BaseCurrency)} toward savings and investments this month.",
            "Savings + investments ÷ recorded income. Transfers are not income.",
            [
                new ExplainLineDto("Income", month.Income, null),
                new ExplainLineDto("Savings", month.Savings, null),
                new ExplainLineDto("Investments", month.Investments, null)
            ],
            MoneyDto.Of(saved, owner.BaseCurrency, Provenance.Confirmed));
    }

    private async Task<ExplainDto> BudgetExplainAsync(string categorySlug, CancellationToken ct)
    {
        var items = await budgetService.BudgetAsync(ct);
        var item = items.FirstOrDefault(i => i.Category.Replace(" ", "-").Replace("/", "-").Equals(categorySlug, StringComparison.OrdinalIgnoreCase))
                   ?? items.FirstOrDefault(i => i.Category.Equals(categorySlug, StringComparison.OrdinalIgnoreCase))
                   ?? throw new DomainException($"No budget line named '{categorySlug}'.");

        return new ExplainDto("budget-" + categorySlug, item.Sentence, "Budget − actual = remaining. Status bands follow your configured thresholds.",
            [
                new ExplainLineDto("Budget", item.Budget, null),
                new ExplainLineDto("Actual", item.Actual, null),
                new ExplainLineDto("Remaining", item.Remaining, null)
            ],
            item.Remaining);
    }

    private async Task<List<ActionDto>> GenerateActionsAsync(Owner owner, DateOnly today, CancellationToken ct)
    {
        var existing = await db.Actions.Where(a => a.OwnerId == owner.Id && a.ForDate == today).ToListAsync(ct);
        if (existing.Count == 0)
        {
            var generated = new List<FinancialAction>();
            var (start, _) = MoneyMapping.MonthBounds(today);
            var accounts = await db.Accounts.AsNoTracking().Where(a => a.OwnerId == owner.Id && a.IsActive).ToListAsync(ct);
            int sort = 1;

            var actionMetrics = await metrics.LoadBatchAsync(accounts, ct);
            foreach (var acc in accounts)
            {
                var recon = actionMetrics[acc.Id].Reconciliation;
                if (recon.Status != ReconciliationStatus.Reconciled)
                {
                    generated.Add(new FinancialAction { OwnerId = owner.Id, ForDate = today, SortOrder = sort++, Title = $"Reconcile {acc.Name}", Detail = recon.Sentence });
                    break;
                }
            }

            var dailyAcc = accounts.FirstOrDefault(a => a.AllowsDailySpending || a.Role == AccountRole.DailySpending);
            if (dailyAcc != null)
            {
                var allowance = dailyAcc.MonthlyAllowanceMinor ?? (dailyAcc.Currency == owner.BaseCurrency ? owner.MonthlyDiscretionaryAllowanceMinor : null);
                var spend = await db.Transactions.AsNoTracking()
                    .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= start && t.AccountId == dailyAcc.Id && t.Type == TransactionType.Expense)
                    .SumAsync(t => t.AmountMinor, ct);
                if (allowance is long cap && cap > 0 && spend > cap)
                {
                    generated.Add(new FinancialAction
                    {
                        OwnerId = owner.Id, ForDate = today, SortOrder = sort++,
                        Title = $"Review {dailyAcc.Name} spending",
                        Detail = $"{dailyAcc.Name} spending ({Money.FromMajor(spend / 100m, dailyAcc.Currency)}) has exceeded your {Money.FromMajor(cap / 100m, dailyAcc.Currency)} allowance."
                    });
                }
            }

            if (generated.Count == 0)
            {
                generated.Add(new FinancialAction
                {
                    OwnerId = owner.Id, ForDate = today, SortOrder = 1,
                    Title = "Review Daily Spend & Envelopes",
                    Detail = "Record recent transactions and keep every unit of cash assigned to an envelope."
                });
            }

            db.Actions.AddRange(generated);
            await db.SaveChangesAsync(ct);
            existing = generated;
        }

        return existing
            .Where(a => a.State == ActionState.Pending && (a.SnoozeUntil is null || a.SnoozeUntil <= today))
            .OrderBy(a => a.SortOrder)
            .Select(a => new ActionDto(a.Id, a.ForDate, a.Title, a.Detail, a.State.ToString()))
            .ToList();
    }

    private async Task<List<UnknownFactDto>> UnknownFactsAsync(Owner owner, CancellationToken ct)
    {
        var needed = new List<UnknownFactDto>();
        var activeAccounts = await db.Accounts.AsNoTracking().Where(a => a.OwnerId == owner.Id && a.IsActive).ToListAsync(ct);
        var unknownMetrics = await metrics.LoadBatchAsync(activeAccounts, ct);

        foreach (var account in activeAccounts)
        {
            var eff = unknownMetrics[account.Id].EffectiveBalance;
            if (eff.Minor is null || eff.ProvenanceLabel != "confirmed")
            {
                needed.Add(new UnknownFactDto($"Enter a confirmed {account.Name} balance.", "/accounts"));
            }
        }

        var foreignCurrencies = activeAccounts.Select(a => a.Currency).Where(c => c != owner.BaseCurrency).Distinct().ToList();
        if (foreignCurrencies.Count > 0)
        {
            var rates = await db.ExchangeRates.AsNoTracking().Where(r => r.OwnerId == owner.Id).ToListAsync(ct);
            foreach (var foreign in foreignCurrencies)
            {
                if (FxConverter.FindRate(rates, foreign, owner.BaseCurrency) is null)
                {
                    needed.Add(new UnknownFactDto($"Add or sync an FX rate for {foreign}/{owner.BaseCurrency} to include {foreign} accounts in Net Worth.", "/investments"));
                }
            }
        }

        return needed;
    }
}
