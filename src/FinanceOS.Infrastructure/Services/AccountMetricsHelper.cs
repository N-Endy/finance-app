using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using FinanceOS.Domain.Services;
using FinanceOS.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceOS.Infrastructure.Services;

public sealed record SnapshotRow(
    Guid AccountId,
    long AmountMinor,
    DateOnly AsOf,
    DateTime RecordedAtUtc,
    Provenance Provenance,
    string Source);

public sealed record TxMovementRow(
    Guid AccountId,
    Guid? CounterpartyAccountId,
    TransactionType Type,
    long AmountMinor,
    long FeeMinor,
    bool IsTransfer,
    DateOnly Date,
    DateTime CreatedAtUtc);

public sealed record AccountLedgerMetrics(
    MoneyDto EffectiveBalance,
    ReconciliationResult Reconciliation,
    SnapshotRow? LatestActualSnapshot,
    SnapshotRow? OpeningSnapshot);

public sealed class AccountMetricsHelper(FinanceDbContext db)
{
    public static MoneyDto ComputeEffectiveBalance(
        FinancialAccount account,
        SnapshotRow? latestActual,
        SnapshotRow? opening,
        IReadOnlyList<TxMovementRow> accountTxs)
    {
        // Use latest verified non-opening snapshot, or fall back to opening snapshot so newly created accounts show live balance immediately.
        var anchor = latestActual ?? opening;
        if (anchor is null)
        {
            return MoneyDto.Unknown($"Enter the current {account.Name} balance.", account.Currency);
        }

        long netMovementMinor = 0;
        int adjustedCount = 0;

        foreach (var tx in accountTxs)
        {
            if (!(tx.Date > anchor.AsOf || (tx.Date == anchor.AsOf && tx.CreatedAtUtc > anchor.RecordedAtUtc)))
            {
                continue;
            }

            adjustedCount++;
            var directedAtThis = tx.AccountId == account.Id;
            if (directedAtThis)
            {
                if (tx.Type is TransactionType.Income or TransactionType.Deposit or TransactionType.Refund or TransactionType.BusinessRevenue or TransactionType.Adjustment)
                {
                    netMovementMinor += tx.AmountMinor;
                }
                else
                {
                    netMovementMinor -= tx.AmountMinor;
                }
                netMovementMinor -= tx.FeeMinor;
            }
            else if (tx.IsTransfer && tx.CounterpartyAccountId == account.Id && tx.Type == TransactionType.Transfer)
            {
                netMovementMinor += tx.AmountMinor;
            }
        }

        var effectiveMinor = anchor.AmountMinor + netMovementMinor;
        string? note = adjustedCount > 0
            ? $"Adjusted by {adjustedCount} transaction(s) since {anchor.AsOf:yyyy-MM-dd} {anchor.Source} snapshot."
            : null;

        var today = MoneyMapping.Today();
        var effectiveAsOf = anchor.AsOf > today ? anchor.AsOf : today;
        return MoneyDto.Of(effectiveMinor, account.Currency, anchor.Provenance, effectiveAsOf, needed: null, note: note);
    }

    public static ReconciliationResult ComputeReconciliation(
        FinancialAccount account,
        SnapshotRow? opening,
        SnapshotRow? actual,
        IReadOnlyList<TxMovementRow> accountTxs)
    {
        long inflows = 0, outflows = 0, fees = 0, adjustments = 0;
        foreach (var tx in accountTxs)
        {
            var directedAtThis = tx.AccountId == account.Id;
            if (tx.Type == TransactionType.Adjustment && directedAtThis)
            {
                adjustments += tx.AmountMinor;
                continue;
            }

            if (directedAtThis)
            {
                if (tx.Type is TransactionType.Income or TransactionType.Deposit or TransactionType.Refund or TransactionType.BusinessRevenue)
                    inflows += tx.AmountMinor;
                else
                    outflows += tx.AmountMinor;
                fees += tx.FeeMinor;
            }
            else if (tx.IsTransfer && tx.CounterpartyAccountId == account.Id && tx.Type == TransactionType.Transfer)
            {
                inflows += tx.AmountMinor;
            }
        }

        return ReconciliationCalculator.Calculate(
            account.Id,
            account.Name,
            account.Currency,
            opening?.AmountMinor,
            inflows,
            outflows,
            fees,
            adjustments,
            actual?.AmountMinor,
            actual?.AsOf,
            actual?.Provenance);
    }

    public async Task<Dictionary<Guid, AccountLedgerMetrics>> LoadBatchAsync(
        IReadOnlyList<FinancialAccount> accounts,
        CancellationToken ct)
    {
        var result = new Dictionary<Guid, AccountLedgerMetrics>(accounts.Count);
        if (accounts.Count == 0) return result;

        var accountIds = accounts.Select(a => a.Id).ToList();

        var snapshots = await db.BalanceSnapshots.AsNoTracking()
            .Where(s => accountIds.Contains(s.AccountId))
            .Select(s => new SnapshotRow(s.AccountId, s.AmountMinor, s.AsOf, s.RecordedAtUtc, s.Provenance, s.Source))
            .ToListAsync(ct);

        var txs = await db.Transactions.AsNoTracking()
            .Where(t => !t.IsVoided && (accountIds.Contains(t.AccountId) || (t.CounterpartyAccountId.HasValue && accountIds.Contains(t.CounterpartyAccountId.Value))))
            .Select(t => new TxMovementRow(t.AccountId, t.CounterpartyAccountId, t.Type, t.AmountMinor, t.FeeMinor, t.IsTransfer, t.Date, t.CreatedAtUtc))
            .ToListAsync(ct);

        var openingByAccount = new Dictionary<Guid, SnapshotRow>();
        var latestActualByAccount = new Dictionary<Guid, SnapshotRow>();

        foreach (var s in snapshots)
        {
            if (s.Source == "opening")
            {
                if (!openingByAccount.TryGetValue(s.AccountId, out var existing) ||
                    s.AsOf > existing.AsOf ||
                    (s.AsOf == existing.AsOf && s.RecordedAtUtc > existing.RecordedAtUtc))
                {
                    openingByAccount[s.AccountId] = s;
                }
            }
            else
            {
                if (!latestActualByAccount.TryGetValue(s.AccountId, out var existing) ||
                    s.AsOf > existing.AsOf ||
                    (s.AsOf == existing.AsOf && s.RecordedAtUtc > existing.RecordedAtUtc))
                {
                    latestActualByAccount[s.AccountId] = s;
                }
            }
        }

        var txsByAccount = new Dictionary<Guid, List<TxMovementRow>>(accounts.Count);
        foreach (var id in accountIds) txsByAccount[id] = [];
        foreach (var tx in txs)
        {
            if (txsByAccount.TryGetValue(tx.AccountId, out var primaryList))
            {
                primaryList.Add(tx);
            }
            if (tx.CounterpartyAccountId is { } cpId && cpId != tx.AccountId && txsByAccount.TryGetValue(cpId, out var cpList))
            {
                cpList.Add(tx);
            }
        }

        foreach (var account in accounts)
        {
            openingByAccount.TryGetValue(account.Id, out var opening);
            latestActualByAccount.TryGetValue(account.Id, out var latestActual);
            var accTxs = txsByAccount[account.Id];
            var effective = ComputeEffectiveBalance(account, latestActual, opening, accTxs);
            var recon = ComputeReconciliation(account, opening, latestActual, accTxs);
            result[account.Id] = new AccountLedgerMetrics(effective, recon, latestActual, opening);
        }

        return result;
    }

    public async Task<MoneyDto> GetEffectiveBalanceAsync(FinancialAccount account, CancellationToken ct)
    {
        var batch = await LoadBatchAsync([account], ct);
        return batch[account.Id].EffectiveBalance;
    }

    public static (AccountHealth Health, string Sentence) EvaluateHealth(
        Owner owner,
        FinancialAccount account,
        ReconciliationResult recon,
        MoneyDto effective,
        long spentThisMonth,
        long dueNext7Days)
    {
        if (effective.Minor is null)
        {
            return (AccountHealth.Unknown, $"{account.Name} balance is UNKNOWN. Enter the current figure before a health status is shown.");
        }

        if (recon.Status == ReconciliationStatus.Unreconciled)
        {
            return (AccountHealth.Attention, recon.Sentence);
        }

        var allowance = account.MonthlyAllowanceMinor ?? (account.AllowsDailySpending && account.Currency == owner.BaseCurrency ? owner.MonthlyDiscretionaryAllowanceMinor : null);
        if (allowance is long monthlyCap && monthlyCap > 0 && spentThisMonth > monthlyCap)
        {
            var pct = (spentThisMonth - monthlyCap) * 100m / monthlyCap;
            return (AccountHealth.Watch, $"{account.Name} spending is {pct:0.#}% above the configured monthly allowance.");
        }

        if (dueNext7Days > 0 && effective.Minor < dueNext7Days)
        {
            return (AccountHealth.Watch, $"{account.Name} needs funding for {Money.FromMajor(dueNext7Days / 100m, account.Currency)} due in the next 7 days.");
        }

        if (account.CreditLimitMinor is long limit && limit > 0 && effective.Minor < -limit)
        {
            return (AccountHealth.Watch, $"{account.Name} balance exceeds the credit limit of {Money.FromMajor(limit / 100m, account.Currency)}.");
        }

        if (effective.ProvenanceLabel != "confirmed")
        {
            return (AccountHealth.Unknown, $"{account.Name} uses a {effective.ProvenanceLabel} figure from {effective.AsOf:yyyy-MM-dd}. Confirm the current balance.");
        }

        return (AccountHealth.Healthy, $"{account.Name} has a confirmed balance and no open reconciliation discrepancy.");
    }

    public async Task ClearOwnerDataAsync(Guid ownerId, CancellationToken ct)
    {
        if (db.Database.IsRelational())
        {
            await db.Transactions.IgnoreQueryFilters().Where(t => t.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.BalanceSnapshots.IgnoreQueryFilters().Where(s => s.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.Assignments.IgnoreQueryFilters().Where(a => a.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.AllocationPlans.IgnoreQueryFilters().Where(p => p.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.FamilySupports.IgnoreQueryFilters().Where(f => f.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.FamilyRecipients.IgnoreQueryFilters().Where(f => f.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.Holdings.IgnoreQueryFilters().Where(h => h.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.Goals.IgnoreQueryFilters().Where(g => g.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.Categories.IgnoreQueryFilters().Where(c => c.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.Envelopes.IgnoreQueryFilters().Where(e => e.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.IncomeSources.IgnoreQueryFilters().Where(i => i.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.RecurringItems.IgnoreQueryFilters().Where(r => r.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.Subscriptions.IgnoreQueryFilters().Where(s => s.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.Rules.IgnoreQueryFilters().Where(r => r.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.Violations.IgnoreQueryFilters().Where(v => v.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.Actions.IgnoreQueryFilters().Where(a => a.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.ExternalNotes.IgnoreQueryFilters().Where(n => n.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.ActualCharges.IgnoreQueryFilters().Where(c => c.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.Businesses.IgnoreQueryFilters().Where(b => b.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.Liabilities.IgnoreQueryFilters().Where(l => l.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.CounterpartyLoans.IgnoreQueryFilters().Where(l => l.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.FixedAssets.IgnoreQueryFilters().Where(f => f.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.ExchangeRates.IgnoreQueryFilters().Where(r => r.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.Pensions.IgnoreQueryFilters().Where(p => p.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.RetirementAssumptions.IgnoreQueryFilters().Where(r => r.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            await db.Accounts.IgnoreQueryFilters().Where(a => a.OwnerId == ownerId).ExecuteDeleteAsync(ct);
            return;
        }

        var txs = await db.Transactions.IgnoreQueryFilters()
            .Include(t => t.Postings)
            .Include(t => t.Revisions)
            .Where(t => t.OwnerId == ownerId)
            .ToListAsync(ct);
        db.RemoveRange(txs);

        var accounts = await db.Accounts.IgnoreQueryFilters()
            .Include(a => a.Snapshots)
            .Include(a => a.Assignments)
            .Where(a => a.OwnerId == ownerId)
            .ToListAsync(ct);
        db.RemoveRange(await db.BalanceSnapshots.IgnoreQueryFilters().Where(s => s.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.Assignments.IgnoreQueryFilters().Where(a => a.OwnerId == ownerId).ToListAsync(ct));

        var plans = await db.AllocationPlans.IgnoreQueryFilters()
            .Include(p => p.Lines)
            .Where(p => p.OwnerId == ownerId)
            .ToListAsync(ct);
        db.RemoveRange(plans);

        db.RemoveRange(await db.FamilySupports.IgnoreQueryFilters().Where(f => f.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.FamilyRecipients.IgnoreQueryFilters().Where(f => f.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.Holdings.IgnoreQueryFilters().Where(h => h.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.Goals.IgnoreQueryFilters().Where(g => g.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.Categories.IgnoreQueryFilters().Where(c => c.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.Envelopes.IgnoreQueryFilters().Where(e => e.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.IncomeSources.IgnoreQueryFilters().Where(i => i.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.RecurringItems.IgnoreQueryFilters().Where(r => r.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.Subscriptions.IgnoreQueryFilters().Where(s => s.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.Rules.IgnoreQueryFilters().Where(r => r.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.Violations.IgnoreQueryFilters().Where(v => v.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.Actions.IgnoreQueryFilters().Where(a => a.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.ExternalNotes.IgnoreQueryFilters().Where(n => n.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.ActualCharges.IgnoreQueryFilters().Where(c => c.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.Businesses.IgnoreQueryFilters().Where(b => b.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.Liabilities.IgnoreQueryFilters().Where(l => l.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.CounterpartyLoans.IgnoreQueryFilters().Where(l => l.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.FixedAssets.IgnoreQueryFilters().Where(f => f.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.ExchangeRates.IgnoreQueryFilters().Where(r => r.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.Pensions.IgnoreQueryFilters().Where(p => p.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(await db.RetirementAssumptions.IgnoreQueryFilters().Where(r => r.OwnerId == ownerId).ToListAsync(ct));
        db.RemoveRange(accounts);

        await db.SaveChangesAsync(ct);
    }
}
