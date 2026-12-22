using System.Globalization;
using System.Text;
using System.Text.Json;
using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using FinanceOS.Domain.Services;
using FinanceOS.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceOS.Infrastructure.Services;

public sealed class AccountLedgerService(
    FinanceDbContext db,
    TenantAccessor tenant,
    AccountMetricsHelper metrics,
    IBankStatementParserService statementParser)
{
    public async Task<IReadOnlyList<AccountDto>> AccountsAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var accounts = await db.Accounts.AsNoTracking()
            .Where(a => a.OwnerId == owner.Id && a.IsActive)
            .OrderBy(a => a.Name)
            .ToListAsync(ct);

        if (accounts.Count == 0) return [];

        var metricsByAccount = await metrics.LoadBatchAsync(accounts, ct);
        var accountIds = accounts.Select(a => a.Id).ToList();
        var today = MoneyMapping.Today();
        var (monthStart, monthEnd) = MoneyMapping.MonthBounds(today);

        var spentByAccount = await db.Transactions.AsNoTracking()
            .Where(t => t.OwnerId == owner.Id && accountIds.Contains(t.AccountId) && !t.IsVoided && t.Date >= monthStart && t.Date <= monthEnd && t.Type == TransactionType.Expense)
            .GroupBy(t => t.AccountId)
            .Select(g => new { AccountId = g.Key, Total = g.Sum(t => t.AmountMinor) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Total, ct);

        var dueByAccount = await db.Subscriptions.AsNoTracking()
            .Where(s => s.OwnerId == owner.Id && accountIds.Contains(s.PaymentAccountId) && s.IsActive && s.NextBillingDate <= today.AddDays(7) && s.AmountMinor > 0)
            .GroupBy(s => s.PaymentAccountId)
            .Select(g => new { AccountId = g.Key, Total = g.Sum(s => s.AmountMinor) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Total, ct);

        var result = new List<AccountDto>(accounts.Count);
        foreach (var account in accounts)
        {
            var m = metricsByAccount[account.Id];
            var spent = spentByAccount.GetValueOrDefault(account.Id);
            var due = dueByAccount.GetValueOrDefault(account.Id);
            var (health, sentence) = AccountMetricsHelper.EvaluateHealth(owner, account, m.Reconciliation, m.EffectiveBalance, spent, due);
            result.Add(new AccountDto(
                account.Id, account.Slug, account.Name, account.Institution, account.Role.ToString(),
                account.Currency.Value, account.Job, account.DoNotPutHere,
                MoneyMapping.HealthName(health), sentence,
                m.EffectiveBalance, m.Reconciliation.Status.ToString()));
        }

        return result;
    }

    public async Task<AccountDto> CreateAccountAsync(CreateAccountRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name)) throw new DomainException("Account name is required.");

        var slug = MoneyMapping.Slugify(name, "account");
        var count = await db.Accounts.CountAsync(a => a.OwnerId == owner.Id && a.Slug.StartsWith(slug), ct);
        if (count > 0) slug = $"{slug}-{count + 1}";

        var role = Enum.TryParse<AccountRole>(request.Role, true, out var parsedRole) ? parsedRole : AccountRole.DailySpending;
        var ccy = MoneyMapping.ParseCurrency(request.Currency, owner.BaseCurrency);

        var account = new FinancialAccount
        {
            OwnerId = owner.Id,
            Name = name,
            Slug = slug,
            Institution = string.IsNullOrWhiteSpace(request.Institution) ? name : request.Institution.Trim(),
            Role = role,
            Currency = ccy,
            AllowsDailySpending = role is AccountRole.DailySpending or AccountRole.Clearing or AccountRole.CashOnHand,
            Job = string.IsNullOrWhiteSpace(request.Job) ? $"{name} account." : request.Job.Trim(),
            DoNotPutHere = request.DoNotPutHere?.Trim() ?? string.Empty
        };

        db.Accounts.Add(account);
        await db.SaveChangesAsync(ct);

        if (request.InitialBalance.HasValue)
        {
            var minor = Money.FromMajor(request.InitialBalance.Value, ccy).MinorUnits;
            db.BalanceSnapshots.Add(new BalanceSnapshot
            {
                OwnerId = owner.Id,
                AccountId = account.Id,
                AmountMinor = minor,
                Currency = ccy,
                AsOf = MoneyMapping.Today(),
                Provenance = Provenance.Confirmed,
                Source = "opening",
                Notes = "Opening balance entered during account setup."
            });
            await db.SaveChangesAsync(ct);
        }

        await tenant.AuditAsync(owner.Id, "create-account", "FinancialAccount", account.Id, $"Created account {account.Name} ({ccy}).", ct);
        await db.SaveChangesAsync(ct);
        return (await AccountsAsync(ct)).First(a => a.Id == account.Id);
    }

    public async Task<AccountDto> UpdateAccountAsync(Guid id, UpdateAccountRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id && a.OwnerId == owner.Id, ct)
                      ?? throw new DomainException("Account not found.");

        if (!string.IsNullOrWhiteSpace(request.Name)) account.Name = request.Name.Trim();
        if (request.Institution is not null) account.Institution = request.Institution.Trim();
        if (Enum.TryParse<AccountRole>(request.Role, true, out var parsedRole))
        {
            account.Role = parsedRole;
            account.AllowsDailySpending = parsedRole is AccountRole.DailySpending or AccountRole.Clearing or AccountRole.CashOnHand;
        }
        if (request.Job is not null) account.Job = request.Job.Trim();
        if (request.DoNotPutHere is not null) account.DoNotPutHere = request.DoNotPutHere.Trim();
        account.IsActive = request.IsActive;

        await tenant.AuditAsync(owner.Id, "update-account", "FinancialAccount", account.Id, $"Updated account {account.Name}.", ct);
        await db.SaveChangesAsync(ct);
        return (await AccountsAsync(ct)).First(a => a.Id == account.Id);
    }

    public async Task DeleteAccountAsync(Guid id, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id && a.OwnerId == owner.Id, ct)
                      ?? throw new DomainException("Account not found.");

        var hasTxs = await db.Transactions.AnyAsync(t => t.OwnerId == owner.Id && (t.AccountId == id || t.CounterpartyAccountId == id) && !t.IsVoided, ct);
        if (hasTxs)
        {
            account.IsActive = false;
        }
        else
        {
            db.BalanceSnapshots.RemoveRange(await db.BalanceSnapshots.Where(s => s.OwnerId == owner.Id && s.AccountId == id).ToListAsync(ct));
            db.Assignments.RemoveRange(await db.Assignments.Where(a => a.OwnerId == owner.Id && a.AccountId == id).ToListAsync(ct));
            db.Accounts.Remove(account);
        }

        await tenant.AuditAsync(owner.Id, "delete-account", "FinancialAccount", id, $"Deleted/archived account {account.Name}.", ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<ReconciliationResult> AccountReconciliationAsync(Guid accountId, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId && a.OwnerId == owner.Id, ct)
                      ?? throw new DomainException($"Account '{accountId}' not found.");
        var batch = await metrics.LoadBatchAsync([account], ct);
        return batch[account.Id].Reconciliation;
    }

    public async Task AddSnapshotAsync(Guid accountId, SnapshotRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId && a.OwnerId == owner.Id, ct)
                      ?? throw new DomainException($"Account '{accountId}' not found.");

        var provenance = Enum.Parse<Provenance>(request.Provenance, true);
        var source = SnapshotSource(request.Source);
        var ccy = MoneyMapping.ParseCurrency(request.Currency, account.Currency);

        db.BalanceSnapshots.Add(new BalanceSnapshot
        {
            OwnerId = owner.Id,
            AccountId = account.Id,
            AmountMinor = Money.FromMajor(request.Amount, ccy).MinorUnits,
            Currency = ccy,
            AsOf = request.AsOf,
            Provenance = provenance,
            Source = source,
            Notes = request.Notes
        });

        await tenant.AuditAsync(owner.Id, "snapshot", "Account", account.Id, $"{source} balance {request.Amount} {ccy} recorded as {provenance}.", ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<CategoryDto>> CategoriesAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        return await db.Categories.AsNoTracking()
            .Where(c => c.OwnerId == owner.Id)
            .OrderBy(c => c.Name)
            .Select(c => new CategoryDto(c.Id, c.Slug, c.Name, c.EnvelopeId, c.IsBusiness, c.IsFamily, c.IsBetting, c.IsTransfer))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<TransactionDto>> TransactionsAsync(string? account, string? category, bool? business, bool? betting, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var query = db.Transactions.AsNoTracking()
            .Include(t => t.Account)
            .Include(t => t.Category)
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided);

        if (account is not null) query = query.Where(t => t.Account!.Slug == account);
        if (category is not null) query = query.Where(t => t.Category!.Slug == category);
        if (business is true) query = query.Where(t => t.IsBusiness);
        if (betting is true) query = query.Where(t => t.Category!.IsBetting);

        var rows = await query.OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAtUtc).Take(500).ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    public async Task<PreviewDto> PreviewQuickAsync(string text, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.OwnerId == owner.Id && a.IsActive).ToListAsync(ct);
        var hints = accounts.ToDictionary(a => a.Slug, a => a.Slug, StringComparer.OrdinalIgnoreCase);
        foreach (var row in accounts) hints.TryAdd(row.Name.ToLowerInvariant(), row.Slug);

        var draft = QuickEntryParser.Parse(text, MoneyMapping.Today(), hints, owner.BaseCurrency);
        if (draft.IsAmbiguous || draft.AmountMinor is null || draft.Type is null || draft.AccountHint is null)
        {
            return new PreviewDto(null, "This entry needs confirmation of the missing facts before it can be recorded.",
                draft.Questions, [], [], false);
        }

        var account = accounts.Single(a => a.Slug == draft.AccountHint);
        var counter = draft.CounterpartyHint is null ? null : accounts.SingleOrDefault(a => a.Slug == draft.CounterpartyHint);
        var category = await db.Categories.SingleOrDefaultAsync(c => c.OwnerId == owner.Id && c.Slug == draft.CategoryHint, ct);
        var envelope = await db.Envelopes.SingleOrDefaultAsync(e => e.OwnerId == owner.Id && e.Slug == draft.EnvelopeHint, ct);
        var ccy = draft.Currency;

        var proposed = new TransactionWriteRequest(
            draft.Date, draft.Type.Value.ToString(), account.Id, counter?.Id,
            draft.AmountMinor.Value / 100m, 0, ccy.Value, category?.Id, envelope?.Id, null, null, null,
            draft.Description, null, null, string.Join(',', draft.Tags), draft.IsBusiness, false);

        var signedDelta = draft.Type is TransactionType.Income or TransactionType.Deposit or TransactionType.Refund or TransactionType.BusinessRevenue
            ? draft.AmountMinor.Value
            : -draft.AmountMinor.Value;

        return new PreviewDto(
            proposed,
            $"Record {draft.Type} of {Money.FromMajor(draft.AmountMinor.Value / 100m, ccy)} on {account.Name}.",
            [],
            [$"{account.Name} will move by {Money.FromMajor(signedDelta / 100m, ccy)}."],
            category is null ? [] : [$"{category.Name} will include this amount."],
            true);
    }

    public async Task<PreviewDto> PreviewDetailedAsync(TransactionWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == request.AccountId && a.OwnerId == owner.Id, ct)
                      ?? throw new DomainException("Selected account was not found.");

        var questions = new List<string>();
        if (request.Amount <= 0) questions.Add("Amount must be greater than zero.");
        if (string.Equals(request.Type, "Transfer", StringComparison.OrdinalIgnoreCase) && request.CounterpartyAccountId is null)
        {
            questions.Add("Which account is the other side of this transfer?");
        }

        var ccy = MoneyMapping.ParseCurrency(request.Currency, account.Currency);
        var normalized = request with { Currency = ccy.Value };

        return new PreviewDto(
            normalized,
            $"Record {request.Type} of {Money.FromMajor(request.Amount, ccy)} on {account.Name}.",
            questions,
            [$"{account.Name} will change."],
            [],
            questions.Count == 0);
    }

    public async Task<TransactionDto> CreateTransactionAsync(TransactionWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var type = MoneyMapping.ParseType(request.Type);
        if (type == TransactionType.Transfer && request.CounterpartyAccountId is null)
        {
            throw new DomainException("A transfer needs both accounts. Transfers are not expenses.");
        }

        var (account, counterparty, category, envelope, goal, business, recipient) = await ValidateReferencesAsync(owner.Id, request, ct);

        var currency = MoneyMapping.ParseCurrency(request.Currency, account.Currency);
        var amount = Money.FromMajor(request.Amount, currency);
        var fee = Money.FromMajor(request.Fee, currency);

        var tx = new LedgerTransaction
        {
            OwnerId = owner.Id,
            Date = request.Date,
            Type = type,
            AccountId = account.Id,
            CounterpartyAccountId = counterparty?.Id,
            AmountMinor = amount.MinorUnits,
            FeeMinor = fee.MinorUnits,
            Currency = currency,
            CategoryId = category?.Id,
            EnvelopeId = envelope?.Id ?? category?.EnvelopeId,
            GoalId = goal?.Id,
            BusinessId = business?.Id,
            FamilyRecipientId = recipient?.Id,
            Description = request.Description,
            Merchant = request.Merchant,
            Notes = request.Notes,
            Tags = request.Tags,
            IsBusiness = request.IsBusiness || (category?.IsBusiness ?? false) || business is not null,
            IsRecurring = request.IsRecurring,
            IsTransfer = type == TransactionType.Transfer
        };

        var signed = type is TransactionType.Income or TransactionType.Deposit or TransactionType.Refund or TransactionType.BusinessRevenue or TransactionType.Adjustment
            ? amount.MinorUnits
            : -amount.MinorUnits;

        tx.Postings.Add(new Posting { AccountId = account.Id, AmountMinor = signed, Currency = currency, Role = "primary" });
        if (fee.MinorUnits > 0)
        {
            tx.Postings.Add(new Posting { AccountId = account.Id, AmountMinor = -fee.MinorUnits, Currency = currency, Role = "fee" });
        }
        if (type == TransactionType.Transfer && counterparty is not null)
        {
            tx.Postings.Add(new Posting { AccountId = counterparty.Id, AmountMinor = amount.MinorUnits, Currency = currency, Role = "counterparty" });
        }

        db.Transactions.Add(tx);

        foreach (var check in RuleEngine.EvaluateTransaction(tx, category, account, envelope))
        {
            if (!check.Violated) continue;
            var rule = await db.Rules.SingleOrDefaultAsync(r => r.OwnerId == owner.Id && r.Code == check.Code, ct);
            if (rule is null) continue;
            db.Violations.Add(new RuleViolation
            {
                OwnerId = owner.Id,
                RuleId = rule.Id,
                Date = request.Date,
                Message = check.Message,
                TransactionId = tx.Id
            });
        }

        if (recipient is not null)
        {
            db.FamilySupports.Add(new FamilySupport
            {
                OwnerId = owner.Id,
                RecipientId = recipient.Id,
                TransactionId = tx.Id,
                Date = request.Date,
                AmountMinor = amount.MinorUnits,
                Currency = currency,
                Kind = recipient.IsRecurring ? FamilySupportKind.Recurring : FamilySupportKind.OneOff,
                Purpose = request.Description
            });
        }

        tx.Revisions.Add(new TransactionRevision
        {
            Action = "create",
            BeforeJson = "{}",
            AfterJson = JsonSerializer.Serialize(request)
        });

        await tenant.AuditAsync(owner.Id, "create", "Transaction", tx.Id, request.Description, ct);
        await db.SaveChangesAsync(ct);

        tx.Account = account;
        tx.Category = category;
        return ToDto(tx);
    }

    public async Task<TransactionDto> UpdateTransactionAsync(Guid id, TransactionWriteRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var type = MoneyMapping.ParseType(request.Type);
        if (type == TransactionType.Transfer && request.CounterpartyAccountId is null)
        {
            throw new DomainException("A transfer needs both accounts. Transfers are not expenses.");
        }

        var tx = await db.Transactions
            .Include(t => t.Postings)
            .Include(t => t.Revisions)
            .Include(t => t.Account)
            .Include(t => t.Category)
            .SingleOrDefaultAsync(t => t.Id == id && t.OwnerId == owner.Id, ct)
            ?? throw new DomainException("Transaction not found.");

        if (tx.IsVoided) throw new DomainException("Cannot edit a voided transaction.");

        var (account, counterparty, category, envelope, goal, business, recipient) = await ValidateReferencesAsync(owner.Id, request, ct);

        var beforeJson = JsonSerializer.Serialize(new
        {
            tx.Date,
            tx.Type,
            tx.AccountId,
            tx.CounterpartyAccountId,
            tx.AmountMinor,
            tx.FeeMinor,
            Currency = tx.Currency.Value,
            tx.CategoryId,
            tx.EnvelopeId,
            tx.Description
        });

        var currency = MoneyMapping.ParseCurrency(request.Currency, tx.Currency);
        var amount = Money.FromMajor(request.Amount, currency);
        var fee = Money.FromMajor(request.Fee, currency);

        tx.Date = request.Date;
        tx.Type = type;
        tx.AccountId = account.Id;
        tx.CounterpartyAccountId = counterparty?.Id;
        tx.AmountMinor = amount.MinorUnits;
        tx.FeeMinor = fee.MinorUnits;
        tx.Currency = currency;
        tx.CategoryId = category?.Id;
        tx.EnvelopeId = envelope?.Id ?? category?.EnvelopeId;
        tx.GoalId = goal?.Id;
        tx.BusinessId = business?.Id;
        tx.FamilyRecipientId = recipient?.Id;
        tx.Description = request.Description;
        tx.Merchant = request.Merchant;
        tx.Notes = request.Notes;
        tx.Tags = request.Tags;
        tx.IsBusiness = request.IsBusiness || (category?.IsBusiness ?? false) || business is not null;
        tx.IsRecurring = request.IsRecurring;
        tx.IsTransfer = type == TransactionType.Transfer;

        var signed = type is TransactionType.Income or TransactionType.Deposit or TransactionType.Refund or TransactionType.BusinessRevenue or TransactionType.Adjustment
            ? amount.MinorUnits
            : -amount.MinorUnits;

        var primaryPosting = tx.Postings.FirstOrDefault(p => p.Role == "primary");
        if (primaryPosting != null)
        {
            primaryPosting.AccountId = account.Id;
            primaryPosting.AmountMinor = signed;
            primaryPosting.Currency = currency;
        }
        else
        {
            db.Postings.Add(new Posting { TransactionId = tx.Id, AccountId = account.Id, AmountMinor = signed, Currency = currency, Role = "primary" });
        }

        var feePosting = tx.Postings.FirstOrDefault(p => p.Role == "fee");
        if (fee.MinorUnits > 0)
        {
            if (feePosting != null)
            {
                feePosting.AccountId = account.Id;
                feePosting.AmountMinor = -fee.MinorUnits;
                feePosting.Currency = currency;
            }
            else
            {
                db.Postings.Add(new Posting { TransactionId = tx.Id, AccountId = account.Id, AmountMinor = -fee.MinorUnits, Currency = currency, Role = "fee" });
            }
        }
        else if (feePosting != null)
        {
            db.Postings.Remove(feePosting);
        }

        var counterpartyPosting = tx.Postings.FirstOrDefault(p => p.Role == "counterparty");
        if (type == TransactionType.Transfer && counterparty is not null)
        {
            if (counterpartyPosting != null)
            {
                counterpartyPosting.AccountId = counterparty.Id;
                counterpartyPosting.AmountMinor = amount.MinorUnits;
                counterpartyPosting.Currency = currency;
            }
            else
            {
                db.Postings.Add(new Posting { TransactionId = tx.Id, AccountId = counterparty.Id, AmountMinor = amount.MinorUnits, Currency = currency, Role = "counterparty" });
            }
        }
        else if (counterpartyPosting != null)
        {
            db.Postings.Remove(counterpartyPosting);
        }

        db.TransactionRevisions.Add(new TransactionRevision
        {
            TransactionId = tx.Id,
            Action = "edit",
            BeforeJson = beforeJson,
            AfterJson = JsonSerializer.Serialize(request)
        });

        await tenant.AuditAsync(owner.Id, "edit", "Transaction", tx.Id, request.Description, ct);
        await db.SaveChangesAsync(ct);

        tx.Account = account;
        tx.Category = category;
        return ToDto(tx);
    }

    public async Task VoidTransactionAsync(Guid id, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var tx = await db.Transactions.SingleOrDefaultAsync(t => t.Id == id && t.OwnerId == owner.Id, ct)
                 ?? throw new DomainException("Transaction not found.");

        if (tx.IsVoided) return;

        var before = JsonSerializer.Serialize(new { tx.IsVoided, tx.AmountMinor, tx.Description });
        tx.IsVoided = true;
        db.TransactionRevisions.Add(new TransactionRevision
        {
            TransactionId = tx.Id,
            Action = "void",
            BeforeJson = before,
            AfterJson = """{"isVoided":true}"""
        });

        await tenant.AuditAsync(owner.Id, "void", "Transaction", tx.Id, tx.Description, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<StatementParseResultDto> ParseStatementAsync(StatementParseRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        return await statementParser.ParseStatementAsync(owner.Id, owner.BaseCurrency, request, ct);
    }

    public async Task<int> CommitStatementAsync(StatementCommitRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var count = 0;
        foreach (var tx in request.Transactions)
        {
            await CreateTransactionAsync(tx, ct);
            count++;
        }
        await tenant.AuditAsync(owner.Id, "commit", "Statement", owner.Id, $"Committed {count} statement transactions.", ct);
        await db.SaveChangesAsync(ct);
        return count;
    }

    public async Task<int> ImportCsvAsync(string csv, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var accounts = await db.Accounts.Where(a => a.OwnerId == owner.Id).ToListAsync(ct);
        var categories = await db.Categories.Where(c => c.OwnerId == owner.Id).ToListAsync(ct);
        var lines = csv.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var imported = 0;
        foreach (var line in lines.Skip(1))
        {
            var cols = SplitCsv(line);
            if (cols.Length < 6) continue;
            var account = accounts.FirstOrDefault(a =>
                a.Name.Equals(cols[1], StringComparison.OrdinalIgnoreCase) ||
                a.Slug.Equals(cols[1], StringComparison.OrdinalIgnoreCase))
                ?? throw new DomainException($"Import stopped. Account '{cols[1]}' is unknown.");

            if (!decimal.TryParse(cols[5], CultureInfo.InvariantCulture, out var amount))
                throw new DomainException($"Import stopped. Amount '{cols[5]}' is not a number.");

            var category = categories.FirstOrDefault(c =>
                c.Name.Equals(cols[3], StringComparison.OrdinalIgnoreCase) ||
                c.Slug.Equals(cols[3], StringComparison.OrdinalIgnoreCase));

            await CreateTransactionAsync(new TransactionWriteRequest(
                DateOnly.Parse(cols[0], CultureInfo.InvariantCulture),
                cols[2], account.Id, null, amount,
                cols.Length > 6 && decimal.TryParse(cols[6], CultureInfo.InvariantCulture, out var fee) ? fee : 0,
                cols.Length > 7 && !string.IsNullOrWhiteSpace(cols[7]) ? cols[7] : account.Currency.Value,
                category?.Id, category?.EnvelopeId, null, null, null,
                cols[4], null, "Imported", "import", false, false), ct);
            imported++;
        }

        return imported;
    }

    public static TransactionDto ToDto(LedgerTransaction tx) =>
        new(
            tx.Id,
            tx.Date,
            tx.Type.ToString(),
            tx.AccountId,
            tx.Account?.Name ?? "",
            tx.CounterpartyAccountId,
            MoneyDto.Of(tx.AmountMinor, tx.Currency, Provenance.Confirmed, tx.Date),
            MoneyDto.Of(tx.FeeMinor, tx.Currency, Provenance.Confirmed, tx.Date),
            tx.Currency.Value,
            tx.CategoryId,
            tx.Category?.Name ?? "",
            tx.EnvelopeId,
            tx.Description,
            tx.Merchant,
            tx.Notes,
            tx.Tags,
            tx.IsBusiness,
            tx.IsRecurring,
            tx.IsTransfer,
            tx.IsVoided,
            tx.Category?.IsBetting ?? false);

    private async Task<(
        FinancialAccount Account,
        FinancialAccount? Counterparty,
        Category? Category,
        Envelope? Envelope,
        Goal? Goal,
        Business? Business,
        FamilyRecipient? Recipient)> ValidateReferencesAsync(Guid ownerId, TransactionWriteRequest request, CancellationToken ct)
    {
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == request.AccountId && a.OwnerId == ownerId, ct)
                      ?? throw new DomainException("Account not found in your workspace.");

        FinancialAccount? counterparty = null;
        if (request.CounterpartyAccountId is Guid cpId)
        {
            if (cpId == account.Id) throw new DomainException("Source and destination accounts of a transfer cannot be the same.");
            counterparty = await db.Accounts.SingleOrDefaultAsync(a => a.Id == cpId && a.OwnerId == ownerId, ct)
                           ?? throw new DomainException("Destination account not found in your workspace.");
        }

        Category? category = null;
        if (request.CategoryId is Guid catId)
        {
            category = await db.Categories.SingleOrDefaultAsync(c => c.Id == catId && c.OwnerId == ownerId, ct)
                       ?? throw new DomainException("Category not found in your workspace.");
        }

        Envelope? envelope = null;
        if (request.EnvelopeId is Guid envId)
        {
            envelope = await db.Envelopes.SingleOrDefaultAsync(e => e.Id == envId && e.OwnerId == ownerId, ct)
                       ?? throw new DomainException("Envelope not found in your workspace.");
        }

        Goal? goal = null;
        if (request.GoalId is Guid goalId)
        {
            goal = await db.Goals.SingleOrDefaultAsync(g => g.Id == goalId && g.OwnerId == ownerId, ct)
                   ?? throw new DomainException("Goal not found in your workspace.");
        }

        Business? business = null;
        if (request.BusinessId is Guid bizId)
        {
            business = await db.Businesses.SingleOrDefaultAsync(b => b.Id == bizId && b.OwnerId == ownerId, ct)
                       ?? throw new DomainException("Business not found in your workspace.");
        }

        FamilyRecipient? recipient = null;
        if (request.FamilyRecipientId is Guid recId)
        {
            recipient = await db.FamilyRecipients.SingleOrDefaultAsync(r => r.Id == recId && r.OwnerId == ownerId, ct)
                        ?? throw new DomainException("Family recipient not found in your workspace.");
        }

        return (account, counterparty, category, envelope, goal, business, recipient);
    }

    private static string SnapshotSource(string? source)
    {
        var value = string.IsNullOrWhiteSpace(source) ? "manual" : source.Trim().ToLowerInvariant();
        if (value is not ("opening" or "manual"))
        {
            throw new DomainException("Enter an opening balance or the current figure. Other sources are not recorded.");
        }
        return value;
    }

    private static string[] SplitCsv(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        foreach (var ch in line)
        {
            if (ch == '"') { quoted = !quoted; continue; }
            if (ch == ',' && !quoted) { result.Add(current.ToString()); current.Clear(); continue; }
            current.Append(ch);
        }
        result.Add(current.ToString());
        return [.. result];
    }
}
