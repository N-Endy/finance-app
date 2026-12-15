using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using FinanceOS.Application.Abstractions;
using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using FinanceOS.Domain.Services;
using FinanceOS.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FinanceOS.Infrastructure.Services;

public sealed class FinanceOsService(
    FinanceDbContext db,
    IPasswordHasher<Owner> passwords,
    OpenAiLedgerClient llm,
    FxRateClient fxRates,
    IBankStatementParserService statementParser,
    ICurrentUser? currentUser = null)
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public async Task<Owner?> GetOwnerAsync(CancellationToken ct)
    {
        if (currentUser?.UserId is { } uid)
        {
            return await db.Owners.SingleOrDefaultAsync(o => o.Id == uid, ct);
        }
        return await db.Owners.FirstOrDefaultAsync(ct);
    }

    public async Task<AuthStatusDto> StatusAsync(bool authenticated, CancellationToken ct)
    {
        var owner = await GetOwnerAsync(ct);
        var anyOwner = await db.Owners.AnyAsync(ct);
        return new AuthStatusDto(
            !anyOwner,
            authenticated && owner is not null,
            owner?.DisplayName,
            owner?.Email,
            owner?.BaseCurrency.ToString().ToUpperInvariant() ?? "USD",
            owner?.OnboardingCompleted ?? true);
    }

    public async Task<Owner> RegisterAsync(RegisterRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Email))
        {
            throw new DomainException("Email is required.");
        }

        var email = request.Email.Trim().ToLowerInvariant();
        if (await db.Owners.AnyAsync(o => o.Email == email, ct))
        {
            throw new DomainException("An account with this email already exists.");
        }

        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 10)
        {
            throw new DomainException("Choose a password of at least 10 characters.");
        }

        var ccy = TemplateEngine.ParseCurrency(request.BaseCurrency);
        var hasArchetype = !string.IsNullOrWhiteSpace(request.Archetype);
        var owner = new Owner
        {
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? "User" : request.DisplayName.Trim(),
            Email = email,
            BaseCurrency = ccy,
            Archetype = request.Archetype,
            OnboardingCompleted = hasArchetype
        };

        owner.PasswordHash = passwords.HashPassword(owner, request.Password);
        db.Owners.Add(owner);
        await db.SaveChangesAsync(ct);

        if (hasArchetype)
        {
            await TemplateEngine.ApplyTemplateAsync(db, owner, request.Archetype!, ccy, 0, null, ct);
        }

        await AuditAsync(owner.Id, "register", "Owner", owner.Id, $"New user registered with {owner.BaseCurrency}.", ct);
        return owner;
    }

    public async Task<Owner> ApplyOnboardingAsync(ApplyOnboardingRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var ccy = TemplateEngine.ParseCurrency(request.BaseCurrency);
        await TemplateEngine.ApplyTemplateAsync(db, owner, request.TemplateKey, ccy, request.InitialBalance, request.PrimaryAccountName, ct);
        await AuditAsync(owner.Id, "onboarding", "Owner", owner.Id, $"Applied onboarding template {request.TemplateKey}.", ct);
        return owner;
    }

    public async Task<Owner> SetupAsync(SetupRequest request, CancellationToken ct)
    {
        var email = request.Email.Trim().ToLowerInvariant();
        if (await db.Owners.AnyAsync(o => o.Email == email, ct))
        {
            throw new DomainException("This email is already registered.");
        }

        if (string.IsNullOrWhiteSpace(request.Password) || request.Password.Length < 10)
        {
            throw new DomainException("Choose a password of at least 10 characters.");
        }

        var ccy = TemplateEngine.ParseCurrency(request.BaseCurrency);
        var hasArchetype = !string.IsNullOrWhiteSpace(request.Archetype);
        var owner = new Owner
        {
            DisplayName = string.IsNullOrWhiteSpace(request.DisplayName) ? "User" : request.DisplayName.Trim(),
            Email = email,
            BaseCurrency = ccy,
            Archetype = request.Archetype,
            OnboardingCompleted = hasArchetype
        };
        owner.PasswordHash = passwords.HashPassword(owner, request.Password);
        db.Owners.Add(owner);
        await db.SaveChangesAsync(ct);

        if (hasArchetype)
        {
            await TemplateEngine.ApplyTemplateAsync(db, owner, request.Archetype!, ccy, 0, null, ct);
        }
        else if (email.Equals("nnamdi@local", StringComparison.OrdinalIgnoreCase))
        {
            await PlanSeeder.SeedAsync(db, owner, ct);
        }

        await AuditAsync(owner.Id, "setup", "Owner", owner.Id, $"Owner created with {owner.BaseCurrency}.", ct);
        return owner;
    }

    public async Task<Owner> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        var owner = await db.Owners.SingleOrDefaultAsync(x => x.Email == request.Email.Trim().ToLowerInvariant(), ct)
                    ?? throw new DomainException("Email or password is wrong.");
        var result = passwords.VerifyHashedPassword(owner, owner.PasswordHash, request.Password);
        if (result == PasswordVerificationResult.Failed)
        {
            throw new DomainException("Email or password is wrong.");
        }

        return owner;
    }

    public async Task<DashboardDto> DashboardAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var today = MoneyMapping.Today();
        var (start, end) = MoneyMapping.MonthBounds(today);
        var netWorth = await BuildNetWorthAsync(owner, ct);
        var spendable = await BuildSpendableAsync(owner, ct);
        var month = await MonthTotalsAsync(owner.Id, start, end, ct);
        var (emergency, emergencySentence) = await EmergencyFundStatusAsync(owner, ct);
        var housing = await HousingMoneyAsync(owner, ct);
        var actions = await GenerateActionsAsync(owner, today, ct);
        var unknowns = await UnknownFactsAsync(owner, ct);

        var income = month.Income.Minor ?? 0;
        var saved = (month.Savings.Minor ?? 0) + (month.Investments.Minor ?? 0);
        string? savingsRate = income <= 0
            ? "Savings rate is UNKNOWN this month because no income has been recorded yet."
            : $"This month you directed {Money.FromMajor(saved / 100m, owner.BaseCurrency)} of {Money.FromMajor(income / 100m, owner.BaseCurrency)} toward savings and investments.";

        var hasLegacyDemo = await db.Accounts.AnyAsync(a => a.OwnerId == owner.Id && (a.Slug == "stanbic" || a.Slug == "cowrywise-emergency" || a.Slug == "cowrywise-mmf"), ct);

        return new DashboardDto(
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
            unknowns,
            hasLegacyDemo);
    }

    public async Task<ExplainDto> ExplainAsync(string metric, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        return metric.ToLowerInvariant() switch
        {
            "net-worth" or "networth" => await BuildNetWorthAsync(owner, ct),
            "spendable" => (await BuildSpendableAsync(owner, ct)).Explain,
            "housing" or "housing-gap" => (await HousingMoneyAsync(owner, ct)).Explain,
            "savings-rate" => await SavingsRateExplainAsync(owner, ct),
            var name when name.StartsWith("budget-", StringComparison.Ordinal) =>
                await BudgetExplainAsync(owner, name["budget-".Length..], ct),
            _ => throw new DomainException($"No explanation is registered for '{metric}'.")
        };
    }

    public async Task<IReadOnlyList<AccountDto>> AccountsAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.OwnerId == owner.Id && a.IsActive).OrderBy(a => a.Name).ToListAsync(ct);
        if (accounts.Count == 0) return [];

        var metricsByAccount = await LoadAccountMetricsBatchAsync(accounts, ct);
        var accountIds = accounts.Select(a => a.Id).ToList();
        var today = MoneyMapping.Today();
        var (monthStart, monthEnd) = MoneyMapping.MonthBounds(today);

        var spentByAccount = await db.Transactions.AsNoTracking()
            .Where(t => accountIds.Contains(t.AccountId) && !t.IsVoided && t.Date >= monthStart && t.Date <= monthEnd && t.Type == TransactionType.Expense)
            .GroupBy(t => t.AccountId)
            .Select(g => new { AccountId = g.Key, Total = g.Sum(t => t.AmountMinor) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Total, ct);

        var dueByAccount = await db.Subscriptions.AsNoTracking()
            .Where(s => accountIds.Contains(s.PaymentAccountId) && s.IsActive && s.NextBillingDate <= today.AddDays(7) && s.AmountMinor > 0)
            .GroupBy(s => s.PaymentAccountId)
            .Select(g => new { AccountId = g.Key, Total = g.Sum(s => s.AmountMinor) })
            .ToDictionaryAsync(x => x.AccountId, x => x.Total, ct);

        var result = new List<AccountDto>(accounts.Count);
        foreach (var account in accounts)
        {
            var metrics = metricsByAccount[account.Id];
            var spent = spentByAccount.GetValueOrDefault(account.Id);
            var due = dueByAccount.GetValueOrDefault(account.Id);
            var (health, sentence) = EvaluateHealth(owner, account, metrics.Reconciliation, metrics.EffectiveBalance, spent, due);
            result.Add(new AccountDto(
                account.Id, account.Slug, account.Name, account.Institution, account.Role.ToString(),
                account.Job, account.DoNotPutHere, MoneyMapping.HealthName(health), sentence,
                metrics.EffectiveBalance,
                metrics.Reconciliation.Status.ToString()));
        }

        return result;
    }

    public async Task<AccountDto> CreateAccountAsync(CreateAccountRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException("Account name is required.");
        }

        var slug = Slugify(name);
        if (string.IsNullOrWhiteSpace(slug)) slug = "account";
        var count = await db.Accounts.CountAsync(a => a.OwnerId == owner.Id && a.Slug.StartsWith(slug), ct);
        if (count > 0)
        {
            slug = $"{slug}-{count + 1}";
        }

        var role = Enum.TryParse<AccountRole>(request.Role, true, out var parsedRole) ? parsedRole : AccountRole.DailySpending;
        var ccy = !string.IsNullOrWhiteSpace(request.Currency) ? TemplateEngine.ParseCurrency(request.Currency) : owner.BaseCurrency;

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

        if (request.InitialBalance.HasValue && request.InitialBalance.Value != 0)
        {
            var minor = Money.FromMajor(request.InitialBalance.Value, ccy).MinorUnits;
            db.BalanceSnapshots.Add(new BalanceSnapshot
            {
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

        await AuditAsync(owner.Id, "create-account", "FinancialAccount", account.Id, $"Created account {account.Name}.", ct);
        return (await AccountsAsync(ct)).First(a => a.Id == account.Id);
    }

    public async Task<AccountDto> UpdateAccountAsync(Guid id, UpdateAccountRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id && a.OwnerId == owner.Id, ct)
            ?? throw new DomainException("Account not found.");

        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            account.Name = request.Name.Trim();
        }
        if (request.Institution is not null)
        {
            account.Institution = request.Institution.Trim();
        }
        if (Enum.TryParse<AccountRole>(request.Role, true, out var parsedRole))
        {
            account.Role = parsedRole;
            account.AllowsDailySpending = parsedRole is AccountRole.DailySpending or AccountRole.Clearing or AccountRole.CashOnHand;
        }
        if (request.Job is not null)
        {
            account.Job = request.Job.Trim();
        }
        if (request.DoNotPutHere is not null)
        {
            account.DoNotPutHere = request.DoNotPutHere.Trim();
        }
        account.IsActive = request.IsActive;

        await db.SaveChangesAsync(ct);
        await AuditAsync(owner.Id, "update-account", "FinancialAccount", account.Id, $"Updated account {account.Name}.", ct);
        return (await AccountsAsync(ct)).First(a => a.Id == account.Id);
    }

    public async Task DeleteAccountByIdAsync(Guid id, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == id && a.OwnerId == owner.Id, ct)
            ?? throw new DomainException("Account not found.");

        var hasTxs = await db.Transactions.AnyAsync(t => (t.AccountId == id || t.CounterpartyAccountId == id) && !t.IsVoided, ct);
        if (hasTxs)
        {
            account.IsActive = false;
        }
        else
        {
            var snaps = await db.BalanceSnapshots.Where(s => s.AccountId == id).ToListAsync(ct);
            db.BalanceSnapshots.RemoveRange(snaps);
            var assigns = await db.Assignments.Where(a => a.AccountId == id).ToListAsync(ct);
            db.Assignments.RemoveRange(assigns);
            db.Accounts.Remove(account);
        }

        await db.SaveChangesAsync(ct);
        await AuditAsync(owner.Id, "delete-account", "FinancialAccount", id, $"Deleted/archived account {account.Name}.", ct);
    }

    private static string Slugify(string input)
    {
        var cleaned = System.Text.RegularExpressions.Regex.Replace(input.ToLowerInvariant(), @"[^a-z0-9\s-]", "");
        return System.Text.RegularExpressions.Regex.Replace(cleaned, @"\s+", "-").Trim('-');
    }

    public async Task<ReconciliationResult> AccountReconciliationAsync(Guid accountId, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId && a.OwnerId == owner.Id, ct)
                      ?? throw new DomainException($"Account '{accountId}' not found.");
        return await ReconcileAsync(account, ct);
    }

    public async Task AddSnapshotAsync(Guid accountId, SnapshotRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId && a.OwnerId == owner.Id, ct)
                      ?? throw new DomainException($"Account '{accountId}' not found.");
        var provenance = Enum.Parse<Provenance>(request.Provenance, true);
        var source = SnapshotSource(request.Source);
        db.BalanceSnapshots.Add(new BalanceSnapshot
        {
            AccountId = account.Id,
            AmountMinor = Money.FromMajor(request.Amount, MoneyMapping.ParseCurrency(request.Currency)).MinorUnits,
            Currency = MoneyMapping.ParseCurrency(request.Currency),
            AsOf = request.AsOf,
            Provenance = provenance,
            Source = source,
            Notes = request.Notes
        });
        await AuditAsync(owner.Id, "snapshot", "Account", account.Id, $"{source} balance {request.Amount} recorded as {provenance}.", ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task AssignAsync(Guid accountId, AssignmentRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId && a.OwnerId == owner.Id, ct)
                      ?? throw new DomainException($"Account '{accountId}' not found.");
        var effective = await GetEffectiveAccountBalanceAsync(account, ct);
        if (effective.Minor is null)
        {
            throw new DomainException($"Cannot assign money in {account.Name} until a balance is entered.");
        }

        var existing = await db.Assignments.Where(a => a.AccountId == account.Id).SumAsync(a => a.AmountMinor, ct);
        var next = Money.FromMajor(request.Amount, account.Currency).MinorUnits;
        if (existing + next > effective.Minor.Value)
        {
            throw new DomainException("Assignments cannot exceed the recorded account balance. Unassigned remainder stays visible as money with no job.");
        }

        db.Assignments.Add(new EnvelopeAssignment
        {
            AccountId = account.Id,
            EnvelopeId = request.EnvelopeId,
            AmountMinor = next,
            Currency = account.Currency,
            AsOf = request.AsOf,
            Notes = request.Notes
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<UnassignedCashDto> GetUnassignedCashAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var cashAccounts = await db.Accounts
            .Where(a => a.OwnerId == owner.Id && a.IsActive &&
                        (a.Role == AccountRole.DailySpending || a.Role == AccountRole.StrategicBuffer ||
                         a.Role == AccountRole.SavingsVault || a.Role == AccountRole.CashOnHand ||
                         a.Role == AccountRole.Clearing))
            .ToListAsync(ct);

        var metricsByAccount = await LoadAccountMetricsBatchAsync(cashAccounts, ct);
        var totalLiquidMinor = 0L;
        foreach (var acc in cashAccounts)
        {
            var effective = metricsByAccount[acc.Id].EffectiveBalance;
            if (effective.Minor is { } m && acc.Currency == owner.BaseCurrency)
            {
                totalLiquidMinor += m;
            }
        }

        var totalAssignedMinor = await db.Assignments
            .Join(db.Accounts, a => a.AccountId, acc => acc.Id, (a, acc) => new { a, acc })
            .Where(x => x.acc.OwnerId == owner.Id && x.a.Currency == owner.BaseCurrency)
            .SumAsync(x => x.a.AmountMinor, ct);

        var unassignedMinor = totalLiquidMinor - totalAssignedMinor;
        var totalLiquid = MoneyDto.Of(totalLiquidMinor, owner.BaseCurrency, Provenance.Confirmed);
        var totalAssigned = MoneyDto.Of(totalAssignedMinor, owner.BaseCurrency, Provenance.Confirmed);
        var unassigned = MoneyDto.Of(unassignedMinor, owner.BaseCurrency, Provenance.Confirmed);

        string sentence = unassignedMinor switch
        {
            > 0 => $"You have {unassigned.Formatted} unassigned liquid cash waiting to be given a job.",
            0 => $"Every single {owner.BaseCurrency} has a job. Zero-based budget perfectly balanced!",
            < 0 => $"Alert: You have over-assigned by {Money.FromMajor(Math.Abs(unassignedMinor) / 100m, owner.BaseCurrency)}. Envelopes exceed physical cash."
        };

        return new UnassignedCashDto(totalLiquid, totalAssigned, unassigned, sentence, unassignedMinor == 0);
    }

    public async Task BatchAssignAsync(BatchEnvelopeAssignRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        if (request.Assignments is null || request.Assignments.Count == 0) return;

        foreach (var item in request.Assignments)
        {
            if (item.Amount <= 0) continue;
            var account = await db.Accounts.SingleAsync(a => a.Id == item.AccountId && a.OwnerId == owner.Id, ct);
            var envelope = await db.Envelopes.SingleAsync(e => e.Id == item.EnvelopeId && e.OwnerId == owner.Id, ct);
            var effective = await GetEffectiveAccountBalanceAsync(account, ct);
            if (effective.Minor is null)
            {
                throw new DomainException($"Cannot assign money in {account.Name} until a balance is recorded.");
            }

            var existing = await db.Assignments.Where(a => a.AccountId == account.Id).SumAsync(a => a.AmountMinor, ct);
            var next = Money.FromMajor(item.Amount, account.Currency).MinorUnits;
            if (existing + next > effective.Minor.Value)
            {
                throw new DomainException($"Assigning {Money.FromMajor(item.Amount, account.Currency)} to '{envelope.Name}' exceeds remaining balance in {account.Name}.");
            }

            db.Assignments.Add(new EnvelopeAssignment
            {
                AccountId = account.Id,
                EnvelopeId = envelope.Id,
                AmountMinor = next,
                Currency = account.Currency,
                AsOf = item.AsOf,
                Notes = item.Notes
            });
        }

        await db.SaveChangesAsync(ct);
        await AuditAsync(owner.Id, "batch-assign", "EnvelopeAssignment", null, $"Assigned {request.Assignments.Count} envelope allocations.", ct);
    }

    public async Task<IReadOnlyList<TransactionDto>> TransactionsAsync(string? account, string? category, bool? business, bool? betting, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var query = db.Transactions.Include(t => t.Account).Include(t => t.Category)
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided);
        if (account is not null)
        {
            query = query.Where(t => t.Account!.Slug == account);
        }

        if (category is not null)
        {
            query = query.Where(t => t.Category!.Slug == category);
        }

        if (business is true) query = query.Where(t => t.IsBusiness);
        if (betting is true) query = query.Where(t => t.Category!.IsBetting);

        var rows = await query.OrderByDescending(t => t.Date).ThenByDescending(t => t.CreatedAtUtc).Take(500).ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    public async Task<PreviewDto> PreviewQuickAsync(string text, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var accounts = await db.Accounts.Where(a => a.OwnerId == owner.Id).ToListAsync(ct);
        var hints = accounts.ToDictionary(a => a.Slug, a => a.Slug, StringComparer.OrdinalIgnoreCase);
        foreach (var row in accounts)
        {
            hints.TryAdd(row.Name.ToLowerInvariant(), row.Slug);
        }

        var draft = QuickEntryParser.Parse(text, MoneyMapping.Today(), hints);
        if (draft.IsAmbiguous || draft.AmountMinor is null || draft.Type is null || draft.AccountHint is null)
        {
            return new PreviewDto(null, "This entry needs confirmation of the missing facts before it can be recorded.",
                draft.Questions, [], [], false);
        }

        var account = accounts.Single(a => a.Slug == draft.AccountHint);
        var counter = draft.CounterpartyHint is null ? null : accounts.SingleOrDefault(a => a.Slug == draft.CounterpartyHint);
        var category = await db.Categories.SingleOrDefaultAsync(c => c.OwnerId == owner.Id && c.Slug == draft.CategoryHint, ct);
        var envelope = await db.Envelopes.SingleOrDefaultAsync(e => e.OwnerId == owner.Id && e.Slug == draft.EnvelopeHint, ct);
        var proposed = new TransactionWriteRequest(
            draft.Date, draft.Type.Value.ToString(), account.Id, counter?.Id,
            draft.AmountMinor.Value / 100m, 0, "NGN", category?.Id, envelope?.Id, null, null, null,
            draft.Description, null, null, string.Join(',', draft.Tags), draft.IsBusiness, false);

        return new PreviewDto(proposed, $"Record {draft.Type} of {Money.FromMajor(draft.AmountMinor.Value / 100m, Currency.Ngn)} on {account.Name}.",
            [],
            [$"{account.Name} will move by {Money.FromMajor((draft.Type == TransactionType.Income || draft.Type == TransactionType.Deposit ? draft.AmountMinor.Value : -draft.AmountMinor.Value) / 100m, Currency.Ngn)}."],
            category is null ? [] : [$"{category.Name} will include this amount."],
            true);
    }

    public async Task<PreviewDto> PreviewDetailedAsync(TransactionWriteRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var account = await db.Accounts.SingleAsync(a => a.Id == request.AccountId && a.OwnerId == owner.Id, ct);
        var questions = new List<string>();
        if (request.Amount == 0) questions.Add("Amount is 0. Confirm this is intentional.");
        if (string.Equals(request.Type, "Transfer", StringComparison.OrdinalIgnoreCase) && request.CounterpartyAccountId is null)
        {
            questions.Add("Which account is the other side of this transfer?");
        }

        return new PreviewDto(request,
            $"Record {request.Type} of {Money.FromMajor(request.Amount, MoneyMapping.ParseCurrency(request.Currency))} on {account.Name}.",
            questions, [$"{account.Name} will change."], [], questions.Count == 0);
    }

    public async Task<TransactionDto> CreateTransactionAsync(TransactionWriteRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var type = MoneyMapping.ParseType(request.Type);
        if (type == TransactionType.Transfer && request.CounterpartyAccountId is null)
        {
            throw new DomainException("A transfer needs both accounts. Transfers are not expenses.");
        }

        var account = await db.Accounts.SingleAsync(a => a.Id == request.AccountId, ct);
        var currency = MoneyMapping.ParseCurrency(request.Currency);
        var amount = Money.FromMajor(request.Amount, currency);
        var fee = Money.FromMajor(request.Fee, currency);
        var category = request.CategoryId is null ? null : await db.Categories.SingleAsync(c => c.Id == request.CategoryId, ct);
        var tx = new LedgerTransaction
        {
            OwnerId = owner.Id,
            Date = request.Date,
            Type = type,
            AccountId = request.AccountId,
            CounterpartyAccountId = request.CounterpartyAccountId,
            AmountMinor = amount.MinorUnits,
            FeeMinor = fee.MinorUnits,
            Currency = currency,
            CategoryId = request.CategoryId,
            EnvelopeId = request.EnvelopeId ?? category?.EnvelopeId,
            GoalId = request.GoalId,
            BusinessId = request.BusinessId,
            FamilyRecipientId = request.FamilyRecipientId,
            Description = request.Description,
            Merchant = request.Merchant,
            Notes = request.Notes,
            Tags = request.Tags,
            IsBusiness = request.IsBusiness || (category?.IsBusiness ?? false),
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

        if (type == TransactionType.Transfer && request.CounterpartyAccountId is Guid otherId)
        {
            tx.Postings.Add(new Posting { AccountId = otherId, AmountMinor = amount.MinorUnits, Currency = currency, Role = "counterparty" });
        }

        db.Transactions.Add(tx);
        foreach (var check in RuleEngine.EvaluateTransaction(tx, category?.Slug, account.Slug, null))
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

        if (request.FamilyRecipientId is Guid recipientId)
        {
            var recipient = await db.FamilyRecipients.SingleAsync(r => r.Id == recipientId, ct);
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
        await AuditAsync(owner.Id, "create", "Transaction", tx.Id, request.Description, ct);
        await db.SaveChangesAsync(ct);
        tx.Account = account;
        tx.Category = category;
        return ToDto(tx);
    }

    public async Task<TransactionDto> UpdateTransactionAsync(Guid id, TransactionWriteRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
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
            .SingleAsync(t => t.Id == id && t.OwnerId == owner.Id, ct);

        if (tx.IsVoided)
        {
            throw new DomainException("Cannot edit a voided transaction.");
        }

        var beforeJson = JsonSerializer.Serialize(new
        {
            tx.Date,
            tx.Type,
            tx.AccountId,
            tx.CounterpartyAccountId,
            tx.AmountMinor,
            tx.FeeMinor,
            tx.CategoryId,
            tx.EnvelopeId,
            tx.Description
        });

        var account = await db.Accounts.SingleAsync(a => a.Id == request.AccountId, ct);
        var currency = MoneyMapping.ParseCurrency(request.Currency);
        var amount = Money.FromMajor(request.Amount, currency);
        var fee = Money.FromMajor(request.Fee, currency);
        var category = request.CategoryId is null ? null : await db.Categories.SingleAsync(c => c.Id == request.CategoryId, ct);

        tx.Date = request.Date;
        tx.Type = type;
        tx.AccountId = request.AccountId;
        tx.CounterpartyAccountId = request.CounterpartyAccountId;
        tx.AmountMinor = amount.MinorUnits;
        tx.FeeMinor = fee.MinorUnits;
        tx.Currency = currency;
        tx.CategoryId = request.CategoryId;
        tx.EnvelopeId = request.EnvelopeId ?? category?.EnvelopeId;
        tx.GoalId = request.GoalId;
        tx.BusinessId = request.BusinessId;
        tx.FamilyRecipientId = request.FamilyRecipientId;
        tx.Description = request.Description;
        tx.Merchant = request.Merchant;
        tx.Notes = request.Notes;
        tx.Tags = request.Tags;
        tx.IsBusiness = request.IsBusiness || (category?.IsBusiness ?? false);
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
        if (type == TransactionType.Transfer && request.CounterpartyAccountId is Guid otherId)
        {
            if (counterpartyPosting != null)
            {
                counterpartyPosting.AccountId = otherId;
                counterpartyPosting.AmountMinor = amount.MinorUnits;
                counterpartyPosting.Currency = currency;
            }
            else
            {
                db.Postings.Add(new Posting { TransactionId = tx.Id, AccountId = otherId, AmountMinor = amount.MinorUnits, Currency = currency, Role = "counterparty" });
            }
        }
        else if (counterpartyPosting != null)
        {
            db.Postings.Remove(counterpartyPosting);
        }

        db.Set<TransactionRevision>().Add(new TransactionRevision
        {
            TransactionId = tx.Id,
            Action = "edit",
            BeforeJson = beforeJson,
            AfterJson = JsonSerializer.Serialize(request)
        });

        await AuditAsync(owner.Id, "edit", "Transaction", tx.Id, request.Description, ct);
        await db.SaveChangesAsync(ct);
        tx.Account = account;
        tx.Category = category;
        return ToDto(tx);
    }

    public async Task VoidTransactionAsync(Guid id, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var tx = await db.Transactions.SingleAsync(t => t.Id == id && t.OwnerId == owner.Id, ct);
        if (tx.IsVoided)
        {
            return;
        }

        var before = JsonSerializer.Serialize(new { tx.IsVoided, tx.AmountMinor, tx.Description });
        tx.IsVoided = true;
        db.Set<TransactionRevision>().Add(new TransactionRevision
        {
            TransactionId = tx.Id,
            Action = "void",
            BeforeJson = before,
            AfterJson = """{"isVoided":true}"""
        });
        await AuditAsync(owner.Id, "void", "Transaction", tx.Id, tx.Description, ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<EnvelopeDto>> EnvelopesAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        return await db.Envelopes.Where(e => e.OwnerId == owner.Id && e.IsActive)
            .OrderBy(e => e.Name)
            .Select(e => new EnvelopeDto(e.Id, e.Slug, e.Name, e.Class.ToString(), e.Purpose, e.UseRule))
            .ToListAsync(ct);
    }

    public async Task<EnvelopeDto> CreateEnvelopeAsync(CreateEnvelopeRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var name = request.Name.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException("Envelope name is required.");
        }

        var slug = Slugify(name);
        if (string.IsNullOrWhiteSpace(slug)) slug = "envelope";
        var count = await db.Envelopes.CountAsync(e => e.OwnerId == owner.Id && e.Slug.StartsWith(slug), ct);
        if (count > 0) slug = $"{slug}-{count + 1}";

        var envClass = Enum.TryParse<EnvelopeClass>(request.Class, true, out var parsedClass) ? parsedClass : EnvelopeClass.Spend;
        var env = new Envelope
        {
            OwnerId = owner.Id,
            Name = name,
            Slug = slug,
            Class = envClass,
            Purpose = request.Purpose?.Trim() ?? $"{name} spending envelope.",
            UseRule = request.UseRule?.Trim() ?? "Fund according to plan.",
            IsEssential = request.IsEssential
        };

        db.Envelopes.Add(env);

        var cat = new Category
        {
            OwnerId = owner.Id,
            Name = name,
            Slug = slug,
            EnvelopeId = env.Id
        };
        db.Categories.Add(cat);

        if (request.PlannedAmount.HasValue && request.PlannedAmount.Value > 0)
        {
            var plan = await db.AllocationPlans.Include(p => p.Lines).FirstOrDefaultAsync(p => p.OwnerId == owner.Id && p.IsActive, ct);
            if (plan != null)
            {
                var minor = Money.FromMajor(request.PlannedAmount.Value, owner.BaseCurrency).MinorUnits;
                plan.Lines.Add(new AllocationLine
                {
                    AllocationPlanId = plan.Id,
                    EnvelopeId = env.Id,
                    Name = name,
                    Kind = AllocationKind.Fixed,
                    AmountMinor = minor,
                    SortOrder = plan.Lines.Count + 1,
                    Rule = $"Allocated to {name}."
                });
            }
        }

        await db.SaveChangesAsync(ct);
        await AuditAsync(owner.Id, "create-envelope", "Envelope", env.Id, $"Created envelope {env.Name}.", ct);
        return new EnvelopeDto(env.Id, env.Slug, env.Name, env.Class.ToString(), env.Purpose, env.UseRule);
    }

    public async Task<EnvelopeDto> UpdateEnvelopeAsync(Guid id, UpdateEnvelopeRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var env = await db.Envelopes.FirstOrDefaultAsync(e => e.Id == id && e.OwnerId == owner.Id, ct)
            ?? throw new DomainException("Envelope not found.");

        if (!string.IsNullOrWhiteSpace(request.Name))
        {
            var trimmedName = request.Name.Trim();
            env.Name = trimmedName;

            var cats = await db.Categories.Where(c => c.EnvelopeId == env.Id).ToListAsync(ct);
            foreach (var c in cats) c.Name = trimmedName;

            var lines = await db.AllocationLines.Where(l => l.EnvelopeId == env.Id).ToListAsync(ct);
            foreach (var l in lines) l.Name = trimmedName;
        }
        if (Enum.TryParse<EnvelopeClass>(request.Class, true, out var parsedClass))
        {
            env.Class = parsedClass;
        }
        if (request.Purpose is not null) env.Purpose = request.Purpose.Trim();
        if (request.UseRule is not null) env.UseRule = request.UseRule.Trim();
        env.IsEssential = request.IsEssential;
        env.IsActive = request.IsActive;

        if (request.PlannedAmount.HasValue && request.PlannedAmount.Value >= 0)
        {
            var plan = await db.AllocationPlans.Include(p => p.Lines).FirstOrDefaultAsync(p => p.OwnerId == owner.Id && p.IsActive, ct)
                       ?? await db.AllocationPlans.Include(p => p.Lines).FirstOrDefaultAsync(p => p.OwnerId == owner.Id, ct);
            if (plan != null)
            {
                var minor = Money.FromMajor(request.PlannedAmount.Value, owner.BaseCurrency).MinorUnits;
                var line = plan.Lines.FirstOrDefault(l => l.EnvelopeId == env.Id);
                if (line != null)
                {
                    line.AmountMinor = minor;
                }
                else
                {
                    plan.Lines.Add(new AllocationLine
                    {
                        AllocationPlanId = plan.Id,
                        EnvelopeId = env.Id,
                        Name = env.Name,
                        Kind = AllocationKind.Fixed,
                        AmountMinor = minor,
                        SortOrder = plan.Lines.Count + 1,
                        Rule = $"Allocated to {env.Name}."
                    });
                }
            }
        }

        await db.SaveChangesAsync(ct);
        await AuditAsync(owner.Id, "update-envelope", "Envelope", env.Id, $"Updated envelope {env.Name}.", ct);
        return new EnvelopeDto(env.Id, env.Slug, env.Name, env.Class.ToString(), env.Purpose, env.UseRule);
    }

    public async Task DeleteEnvelopeAsync(Guid id, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var env = await db.Envelopes.FirstOrDefaultAsync(e => e.Id == id && e.OwnerId == owner.Id, ct)
            ?? throw new DomainException("Envelope not found.");

        var planLines = await db.AllocationLines.Where(l => l.EnvelopeId == id).ToListAsync(ct);
        db.AllocationLines.RemoveRange(planLines);

        var hasTxs = await db.Transactions.AnyAsync(t => t.EnvelopeId == id && !t.IsVoided, ct);
        if (hasTxs)
        {
            env.IsActive = false;
        }
        else
        {
            var cats = await db.Categories.Where(c => c.EnvelopeId == id).ToListAsync(ct);
            foreach (var c in cats) c.EnvelopeId = null;
            db.Envelopes.Remove(env);
        }

        await db.SaveChangesAsync(ct);
        await AuditAsync(owner.Id, "delete-envelope", "Envelope", id, $"Deleted/archived envelope {env.Name}.", ct);
    }

    public async Task ResetWorkspaceAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        await PlanSeeder.ClearOwnerPlanAsync(db, owner, ct);
        owner.Archetype = null;
        owner.OnboardingCompleted = false;
        await db.SaveChangesAsync(ct);
        await AuditAsync(owner.Id, "reset-workspace", "Owner", owner.Id, "Cleared workspace and reset onboarding status.", ct);
    }

    public async Task<IReadOnlyList<AllocationLineDto>> AllocationPlanAsync(string source, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var plan = await db.AllocationPlans.Include(p => p.Lines).Include(p => p.IncomeSource)
            .SingleAsync(p => p.OwnerId == owner.Id && p.IncomeSource!.Slug == source, ct);
        var income = plan.IncomeSource!.ExpectedAmountMinor;
        var allocated = plan.Lines.Where(l => l.Kind == AllocationKind.Fixed).Sum(l => l.AmountMinor ?? 0);
        if (allocated > income)
        {
            throw new DomainException($"RED ALERT. Allocations exceed {source} income.");
        }

        return plan.Lines.OrderBy(l => l.SortOrder).Select(l =>
            new AllocationLineDto(l.Id, l.SortOrder, l.Name, l.Kind.ToString(),
                l.AmountMinor is null ? null : MoneyDto.Of(l.AmountMinor.Value, l.Currency, Provenance.Plan),
                l.Rule)).ToList();
    }

    public async Task<IncomePreviewDto> PreviewIncomeAsync(string source, DateOnly date, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        if (source == "secondary")
        {
            var rise = await db.ActualCharges.SingleOrDefaultAsync(c => c.OwnerId == owner.Id && c.Key == "risevest-25", ct);
            var bamboo = await db.ActualCharges.SingleOrDefaultAsync(c => c.OwnerId == owner.Id && c.Key == "bamboo-30", ct);
            var result = SecondaryWaterfall.Apply(40_000_000, rise?.AmountMinor, bamboo?.AmountMinor);
            return new IncomePreviewDto("Secondary ₦400,000 waterfall",
                result.Lines.Select(l => new ExplainLineDto(l.Name,
                    l.AmountMinor is null ? MoneyDto.Unknown(l.Note) : MoneyDto.Of(l.AmountMinor.Value, Currency.Ngn, l.Provenance),
                    l.Note)).ToList(),
                result.RemainderMinor is null ? MoneyDto.Unknown("Enter actual Risevest and Bamboo naira charges.") : MoneyDto.Of(result.RemainderMinor.Value, Currency.Ngn, Provenance.Confirmed),
                result.Sentence + $" Dated {date:yyyy-MM-dd}. Confirming will record the income and the planned transfers. No real-world money will move.",
                result.RemainderMinor is not null);
        }

        var lines = await AllocationPlanAsync("salary", ct);
        var total = lines.Where(l => l.Amount?.Minor is not null).Sum(l => l.Amount!.Minor!.Value);
        AllocationMath.EnsureSalaryBalances(54_300_000, total);
        return new IncomePreviewDto("Salary ₦543,000",
            lines.Select(l => new ExplainLineDto(l.Name, l.Amount ?? MoneyDto.Unknown(l.Rule), l.Rule)).ToList(),
            MoneyDto.Of(54_300_000 - total, Currency.Ngn, Provenance.Plan),
            total == 54_300_000
                ? $"The ₦543,000 salary on {date:yyyy-MM-dd} is fully assigned. Confirming records the income and the planned envelope movements. No real-world money will move."
                : $"₦{((54_300_000 - total) / 100m):N2} is unallocated. It will stay visible rather than being hidden.",
            true);
    }

    public async Task ConfirmIncomeAsync(string source, DateOnly date, CancellationToken ct)
    {
        var preview = await PreviewIncomeAsync(source, date, ct);
        if (!preview.CanConfirm)
        {
            throw new DomainException(preview.Sentence);
        }

        var owner = await RequireOwner(ct);
        var income = await db.IncomeSources.SingleAsync(s => s.OwnerId == owner.Id && s.Slug == source, ct);
        await CreateTransactionAsync(new TransactionWriteRequest(
            date, nameof(TransactionType.Income), income.DestinationAccountId, null,
            income.ExpectedAmountMinor / 100m, 0, "NGN", null, null, null, null, null,
            income.Name, null, "Confirmed from income waterfall. Plan movement only.", source, false, true), ct);

        var plan = await db.AllocationPlans.Include(p => p.Lines)
            .SingleAsync(p => p.OwnerId == owner.Id && p.IncomeSourceId == income.Id, ct);
        foreach (var line in plan.Lines.Where(l => l.Kind == AllocationKind.Fixed && l.AmountMinor > 0 && l.DestinationAccountId is not null))
        {
            if (line.DestinationAccountId == income.DestinationAccountId) continue;
            await CreateTransactionAsync(new TransactionWriteRequest(
                date, nameof(TransactionType.Transfer), income.DestinationAccountId, line.DestinationAccountId,
                line.AmountMinor!.Value / 100m, 0, "NGN", null, line.EnvelopeId, line.GoalId, null, null,
                line.Name, null, "Planned allocation. Confirm the real-world transfer separately.", "allocation", false, true), ct);
        }
    }

    public async Task<IReadOnlyList<GoalDto>> GoalsAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var goals = await db.Goals.Where(g => g.OwnerId == owner.Id && g.IsActive).ToListAsync(ct);
        var list = new List<GoalDto>();
        foreach (var goal in goals)
        {
            var current = await GoalCurrentAsync(owner, goal, ct);
            var remaining = current.Minor is null ? (long?)null : goal.TargetMinor - current.Minor.Value;
            var sentence = goal.IsAspiration
                ? $"{Money.FromMajor(goal.TargetMinor / 100m, goal.Currency)} is an aspiration."
                : current.Minor is null
                    ? $"Current progress is UNKNOWN. {current.Needed}"
                    : remaining <= 0
                        ? $"{goal.Name} has reached its recorded target on confirmed or last-known figures as labelled."
                        : $"You're {Money.FromMajor((remaining ?? 0) / 100m, goal.Currency)} away from the {goal.Name} target.";
            var math = SinkingFundMath.RequiredMonthly(goal.TargetMinor, current.Minor, goal.Deadline, MoneyMapping.Today(), goal.MonthlyContributionMinor);
            list.Add(new GoalDto(goal.Id, goal.Slug, goal.Name, goal.Kind.ToString(),
                MoneyDto.Of(goal.TargetMinor, goal.Currency, Provenance.Plan),
                current, sentence, MoneyDto.Of(goal.MonthlyContributionMinor, goal.Currency, Provenance.Plan),
                goal.Deadline,
                math.RequiredMonthlyMinor is null ? null : MoneyDto.Of(math.RequiredMonthlyMinor.Value, goal.Currency, Provenance.Plan),
                math.ProjectedCompletion, goal.IsAspiration, goal.FundingAccountId));
        }

        return list;
    }

    public async Task<GoalDto> CreateGoalAsync(CreateGoalRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            throw new DomainException("Goal name cannot be empty.");
        }

        var slug = Slugify(request.Name);
        var kind = Enum.TryParse<GoalKind>(request.Kind, true, out var parsedKind) ? parsedKind : GoalKind.SinkingFund;
        var targetMinor = Money.FromMajor(request.Target, owner.BaseCurrency).MinorUnits;
        var monthlyMinor = Money.FromMajor(request.Monthly, owner.BaseCurrency).MinorUnits;

        var goal = new Goal
        {
            OwnerId = owner.Id,
            Slug = slug,
            Name = request.Name.Trim(),
            Kind = kind,
            TargetMinor = targetMinor,
            MonthlyContributionMinor = monthlyMinor,
            Currency = owner.BaseCurrency,
            Deadline = request.Deadline,
            FundingAccountId = request.FundingAccountId,
            IsAspiration = request.IsAspiration,
            IsActive = true
        };

        db.Goals.Add(goal);
        await db.SaveChangesAsync(ct);
        await AuditAsync(owner.Id, "create-goal", "Goal", goal.Id, $"Created goal {goal.Name}.", ct);

        var current = await GoalCurrentAsync(owner, goal, ct);
        return new GoalDto(goal.Id, goal.Slug, goal.Name, goal.Kind.ToString(),
            MoneyDto.Of(goal.TargetMinor, goal.Currency, Provenance.Plan),
            current,
            $"Target is {Money.FromMajor(request.Target, goal.Currency)}.",
            MoneyDto.Of(goal.MonthlyContributionMinor, goal.Currency, Provenance.Plan),
            goal.Deadline,
            null,
            null,
            goal.IsAspiration,
            goal.FundingAccountId);
    }

    public async Task UpdateGoalAsync(Guid id, UpdateGoalRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var goal = await db.Goals.SingleOrDefaultAsync(g => g.Id == id && g.OwnerId == owner.Id, ct)
            ?? throw new DomainException("Goal not found.");

        if (!string.IsNullOrWhiteSpace(request.Name)) goal.Name = request.Name.Trim();
        if (request.Kind is not null && Enum.TryParse<GoalKind>(request.Kind, true, out var parsedKind)) goal.Kind = parsedKind;
        if (request.Target.HasValue) goal.TargetMinor = Money.FromMajor(request.Target.Value, owner.BaseCurrency).MinorUnits;
        if (request.Monthly.HasValue) goal.MonthlyContributionMinor = Money.FromMajor(request.Monthly.Value, owner.BaseCurrency).MinorUnits;
        if (request.Deadline.HasValue) goal.Deadline = request.Deadline.Value;
        if (request.FundingAccountId.HasValue) goal.FundingAccountId = request.FundingAccountId.Value;
        if (request.IsAspiration.HasValue) goal.IsAspiration = request.IsAspiration.Value;
        if (request.IsActive.HasValue) goal.IsActive = request.IsActive.Value;

        await db.SaveChangesAsync(ct);
        await AuditAsync(owner.Id, "update-goal", "Goal", goal.Id, $"Updated goal {goal.Name}.", ct);
    }

    public async Task DeleteGoalAsync(Guid id, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var goal = await db.Goals.SingleOrDefaultAsync(g => g.Id == id && g.OwnerId == owner.Id, ct)
            ?? throw new DomainException("Goal not found.");

        db.Goals.Remove(goal);
        await db.SaveChangesAsync(ct);
        await AuditAsync(owner.Id, "delete-goal", "Goal", id, $"Deleted goal {goal.Name}.", ct);
    }

    public async Task ConvertHousingToNextRentAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        if (!owner.HasMoved)
        {
            throw new DomainException("Mark that you have moved in Settings before converting the housing goal to next rent.");
        }

        var housing = await db.Goals.FirstOrDefaultAsync(g => g.OwnerId == owner.Id && g.Slug == "housing", ct);
        var next = await db.Goals.FirstOrDefaultAsync(g => g.OwnerId == owner.Id && g.Slug == "next-rent", ct);
        if (housing is null || next is null) return;
        housing.IsActive = false;
        next.ConvertedFromHousing = true;
        next.IsActive = true;
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<MoneyMapNodeDto>> MoneyMapAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var nodes = new List<MoneyMapNodeDto>();

        var accounts = await db.Accounts.Where(a => a.OwnerId == owner.Id && a.IsActive).OrderBy(a => a.Name).ToListAsync(ct);
        var incomeSources = await db.IncomeSources.Where(i => i.OwnerId == owner.Id).OrderBy(i => i.Name).ToListAsync(ct);
        var allPlans = await db.AllocationPlans.AsNoTracking().Include(p => p.Lines).ThenInclude(l => l.Envelope)
            .Where(p => p.OwnerId == owner.Id)
            .ToListAsync(ct);
        var activePlans = allPlans.Where(p => p.IsActive).ToList();
        var plans = activePlans.Count > 0 ? activePlans : allPlans;
        var envelopes = await db.Envelopes.Where(e => e.OwnerId == owner.Id && e.IsActive).OrderBy(e => e.Name).ToListAsync(ct);
        var goals = await db.Goals.Where(g => g.OwnerId == owner.Id && g.IsActive).OrderBy(g => g.Name).ToListAsync(ct);

        // 1. Income Sources
        foreach (var income in incomeSources)
        {
            var childAccountNodes = new List<string>();
            if (income.DestinationAccountId != Guid.Empty)
            {
                var targetAcc = accounts.FirstOrDefault(a => a.Id == income.DestinationAccountId);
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

        // 2. Financial Accounts
        var accountMetrics = await LoadAccountMetricsBatchAsync(accounts, ct);
        foreach (var account in accounts)
        {
            var effective = accountMetrics[account.Id].EffectiveBalance;
            var childNodes = new List<string>();

            var linkedEnvelopes = envelopes.Where(e => e.DefaultFundingAccountId == account.Id).ToList();
            foreach (var env in linkedEnvelopes)
            {
                childNodes.Add($"env-{env.Slug}");
            }
            var linkedGoals = goals.Where(g => g.FundingAccountId == account.Id).ToList();
            foreach (var g in linkedGoals)
            {
                childNodes.Add($"goal-{g.Slug}");
            }

            var kind = account.Role switch
            {
                AccountRole.Clearing => "clearing",
                AccountRole.DailySpending => "spending",
                AccountRole.StrategicBuffer => "buffer",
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

        // 3. Envelopes
        foreach (var env in envelopes)
        {
            var line = plans.SelectMany(p => p.Lines).FirstOrDefault(l => l.EnvelopeId == env.Id);
            var amount = line?.AmountMinor is long m
                ? MoneyDto.Of(m, Currency.Ngn, Provenance.Plan)
                : MoneyDto.Unknown("Unallocated envelope target.");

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

        // 4. Goals
        foreach (var goal in goals)
        {
            var current = await GoalCurrentAsync(owner, goal, ct);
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

    private async Task<MoneyDto> AccountMoneyAsync(Guid ownerId, string slug, CancellationToken ct)
    {
        var account = await db.Accounts.SingleOrDefaultAsync(a => a.OwnerId == ownerId && a.Slug == slug, ct);
        if (account is null) return MoneyDto.Unknown($"No account with slug '{slug}' exists.");
        return await GetEffectiveAccountBalanceAsync(account, ct);
    }

    public async Task<IReadOnlyList<BudgetItemDto>> BudgetAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var today = MoneyMapping.Today();
        var (start, end) = MoneyMapping.MonthBounds(today);
        var allPlans = await db.AllocationPlans.AsNoTracking()
            .Include(p => p.Lines).ThenInclude(l => l.Envelope)
            .Include(p => p.IncomeSource)
            .Where(p => p.OwnerId == owner.Id)
            .ToListAsync(ct);
        var activePlans = allPlans.Where(p => p.IsActive).ToList();
        var plans = activePlans.Count > 0 ? activePlans : allPlans.Take(1).ToList();

        var txs = await db.Transactions.Include(t => t.Category).Include(t => t.Envelope)
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= start && t.Date <= end && !t.IsTransfer && !t.IsBusiness)
            .ToListAsync(ct);

        var items = new List<BudgetItemDto>();
        var allLines = plans.SelectMany(p => p.Lines)
            .Where(l => l.Envelope != null && l.Envelope.IsActive && (l.Envelope.Class is EnvelopeClass.Spend or EnvelopeClass.Committed or EnvelopeClass.Sinking or EnvelopeClass.Business))
            .ToList();

        var coveredEnvelopeIds = new HashSet<Guid>();
        foreach (var line in allLines)
        {
            if (line.EnvelopeId.HasValue) coveredEnvelopeIds.Add(line.EnvelopeId.Value);
            var actual = txs.Where(t => 
                (t.EnvelopeId == line.EnvelopeId || (t.EnvelopeId == null && t.Category != null && t.Category.EnvelopeId == line.EnvelopeId)) 
                && t.Type is TransactionType.Expense or TransactionType.Fee)
                .Sum(t => t.AmountMinor);
            var budget = line.AmountMinor ?? 0;
            var (status, sentence, percent) = BudgetStatusCalculator.Evaluate(budget, actual, owner.WatchPercent, owner.WarningPercent, owner.OverBudgetPercent);
            items.Add(new BudgetItemDto(line.Name,
                MoneyDto.Of(budget, owner.BaseCurrency, Provenance.Plan),
                MoneyDto.Of(actual, owner.BaseCurrency, Provenance.Confirmed),
                MoneyDto.Of(budget - actual, owner.BaseCurrency, Provenance.Confirmed),
                percent is null ? "UNKNOWN" : $"{percent:0.#}%",
                status.ToString(),
                sentence,
                line.EnvelopeId));
        }

        var otherActiveEnvelopes = await db.Envelopes
            .Where(e => e.OwnerId == owner.Id && e.IsActive && e.Class != EnvelopeClass.DoNotTouch && !coveredEnvelopeIds.Contains(e.Id))
            .ToListAsync(ct);

        foreach (var env in otherActiveEnvelopes)
        {
            var actual = txs.Where(t => 
                (t.EnvelopeId == env.Id || (t.EnvelopeId == null && t.Category != null && t.Category.EnvelopeId == env.Id)) 
                && t.Type is TransactionType.Expense or TransactionType.Fee)
                .Sum(t => t.AmountMinor);
            var (status, sentence, percent) = BudgetStatusCalculator.Evaluate(0, actual, owner.WatchPercent, owner.WarningPercent, owner.OverBudgetPercent);
            items.Add(new BudgetItemDto(env.Name,
                MoneyDto.Of(0, owner.BaseCurrency, Provenance.Plan),
                MoneyDto.Of(actual, owner.BaseCurrency, Provenance.Confirmed),
                MoneyDto.Of(-actual, owner.BaseCurrency, Provenance.Confirmed),
                "0%",
                status.ToString(),
                sentence,
                env.Id));
        }

        var bettingActual = txs.Where(t => t.Category is { IsBetting: true }).Sum(t => t.AmountMinor);
        if (bettingActual > 0)
        {
            var betting = BudgetStatusCalculator.Evaluate(0, bettingActual, owner.WatchPercent, owner.WarningPercent, owner.OverBudgetPercent);
            items.Add(new BudgetItemDto("Betting",
                MoneyDto.Of(0, owner.BaseCurrency, Provenance.Plan),
                MoneyDto.Of(bettingActual, owner.BaseCurrency, Provenance.Confirmed),
                MoneyDto.Of(-bettingActual, owner.BaseCurrency, Provenance.Confirmed),
                "over",
                "OverBudget",
                $"Betting activity of {Money.FromMajor(bettingActual / 100m, owner.BaseCurrency)} was recorded."));
        }

        return items;
    }

    public async Task UpdateBudgetLineAsync(string category, decimal amount, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var planIds = await db.AllocationPlans
            .Where(p => p.OwnerId == owner.Id && p.IsActive)
            .Select(p => p.Id)
            .ToListAsync(ct);
        if (planIds.Count == 0)
        {
            planIds = await db.AllocationPlans
                .Where(p => p.OwnerId == owner.Id)
                .Select(p => p.Id)
                .ToListAsync(ct);
        }
        var lines = await db.AllocationLines
            .Where(l => planIds.Contains(l.AllocationPlanId))
            .ToListAsync(ct);
        var line = lines.SingleOrDefault(l => string.Equals(l.Name, category, StringComparison.OrdinalIgnoreCase))
                   ?? lines.FirstOrDefault(l => l.Name.Contains(category, StringComparison.OrdinalIgnoreCase));

        if (line != null)
        {
            line.AmountMinor = Money.FromMajor(amount, owner.BaseCurrency).MinorUnits;
        }
        else
        {
            var plan = await db.AllocationPlans.Include(p => p.Lines).FirstOrDefaultAsync(p => p.OwnerId == owner.Id && p.IsActive, ct)
                       ?? await db.AllocationPlans.Include(p => p.Lines).FirstOrDefaultAsync(p => p.OwnerId == owner.Id, ct);
            if (plan != null)
            {
                var env = await db.Envelopes.FirstOrDefaultAsync(e => e.OwnerId == owner.Id && e.Name.ToLower() == category.ToLower(), ct);
                var minor = Money.FromMajor(amount, owner.BaseCurrency).MinorUnits;
                plan.Lines.Add(new AllocationLine
                {
                    AllocationPlanId = plan.Id,
                    EnvelopeId = env?.Id,
                    Name = category,
                    Kind = AllocationKind.Fixed,
                    AmountMinor = minor,
                    SortOrder = plan.Lines.Count + 1,
                    Rule = $"Allocated to {category}."
                });
            }
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<HoldingDto>> HoldingsAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var rows = await db.Holdings.Where(h => h.OwnerId == owner.Id).OrderBy(h => h.Name).ToListAsync(ct);
        return rows.Select(h =>
        {
            decimal? pnl = null;
            if (h.UnitsHeld.HasValue && h.CurrentUnitPrice.HasValue && h.CostBasisMajor.HasValue)
            {
                pnl = (h.UnitsHeld.Value * h.CurrentUnitPrice.Value) - (h.UnitsHeld.Value * h.CostBasisMajor.Value);
            }
            return new HoldingDto(
                h.Id, h.Name,
                h.Provenance == Provenance.Unknown
                    ? MoneyDto.Unknown(h.StatusNote, h.Currency)
                    : MoneyDto.Of(h.AmountMinor, h.Currency, h.Provenance, h.AsOf),
                h.Liquidity, h.Purpose, h.StatusNote, h.IsExpectedReceivable,
                h.UnitsHeld, h.CostBasisMajor, h.CurrentUnitPrice, h.Symbol, h.AssetClass, pnl);
        }).ToList();
    }

    public async Task<HoldingDto> UpdateHoldingValuationAsync(string slug, HoldingValuationUpdateRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var holding = await db.Holdings.FirstOrDefaultAsync(h => h.OwnerId == owner.Id && h.Slug == slug, ct)
                      ?? throw new DomainException($"Holding '{slug}' was not found.");

        holding.UnitsHeld = request.UnitsHeld;
        holding.CostBasisMajor = request.CostBasisMajor;
        holding.CurrentUnitPrice = request.CurrentUnitPrice;
        if (!string.IsNullOrWhiteSpace(request.Symbol)) holding.Symbol = request.Symbol.Trim();
        if (!string.IsNullOrWhiteSpace(request.AssetClass)) holding.AssetClass = request.AssetClass.Trim();
        holding.AsOf = request.AsOf;

        if (request.UnitsHeld.HasValue && request.CurrentUnitPrice.HasValue)
        {
            var calculatedValue = request.UnitsHeld.Value * request.CurrentUnitPrice.Value;
            holding.AmountMinor = Money.FromMajor(calculatedValue, holding.Currency).MinorUnits;
            holding.Provenance = Provenance.Confirmed;
        }

        await db.SaveChangesAsync(ct);
        await AuditAsync(owner.Id, "update", "Holding", holding.Id, $"Updated unit valuation for {holding.Name}.", ct);

        decimal? pnl = null;
        if (holding.UnitsHeld.HasValue && holding.CurrentUnitPrice.HasValue && holding.CostBasisMajor.HasValue)
        {
            pnl = (holding.UnitsHeld.Value * holding.CurrentUnitPrice.Value) - (holding.UnitsHeld.Value * holding.CostBasisMajor.Value);
        }

        return new HoldingDto(
            holding.Id, holding.Name,
            holding.Provenance == Provenance.Unknown
                ? MoneyDto.Unknown(holding.StatusNote, holding.Currency)
                : MoneyDto.Of(holding.AmountMinor, holding.Currency, holding.Provenance, holding.AsOf),
            holding.Liquidity, holding.Purpose, holding.StatusNote, holding.IsExpectedReceivable,
            holding.UnitsHeld, holding.CostBasisMajor, holding.CurrentUnitPrice, holding.Symbol, holding.AssetClass, pnl);
    }

    public async Task UpdateHoldingAsync(Guid id, decimal amount, string provenance, DateOnly asOf, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var holding = await db.Holdings.SingleAsync(h => h.Id == id && h.OwnerId == owner.Id, ct);
        holding.AmountMinor = Money.FromMajor(amount, holding.Currency).MinorUnits;
        holding.Provenance = Enum.Parse<Provenance>(provenance, true);
        holding.AsOf = asOf;
        if (holding.AccountId is Guid accountId)
        {
            db.BalanceSnapshots.Add(new BalanceSnapshot
            {
                AccountId = accountId,
                AmountMinor = holding.AmountMinor,
                Currency = holding.Currency,
                AsOf = asOf,
                Provenance = holding.Provenance,
                Source = "holding-update",
                Notes = "Entered as the current holding balance."
            });
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ExchangeRateDto>> ExchangeRatesAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        return await db.ExchangeRates.Where(r => r.OwnerId == owner.Id)
            .OrderByDescending(r => r.AsOf)
            .Select(r => new ExchangeRateDto(r.From.ToString(), r.To.ToString(), r.Rate, r.AsOf, r.Source))
            .ToListAsync(ct);
    }

    public async Task AddExchangeRateAsync(string from, string to, decimal rate, DateOnly asOf, string source, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        if (rate <= 0) throw new DomainException("An FX rate must be a positive number you actually observed.");
        db.ExchangeRates.Add(new ExchangeRate
        {
            OwnerId = owner.Id,
            From = MoneyMapping.ParseCurrency(from),
            To = MoneyMapping.ParseCurrency(to),
            Rate = rate,
            AsOf = asOf,
            Source = string.IsNullOrWhiteSpace(source) ? "manual" : source.Trim()
        });
        await db.SaveChangesAsync(ct);
    }

    public async Task<ExchangeRateDto> EnsureTodaysUsdNgnAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var today = MoneyMapping.Today();
        var existing = await TodaysUsdNgnAsync(owner.Id, today, ct);
        if (existing is not null)
        {
            return ToRateDto(existing);
        }

        var fetched = await fxRates.FetchUsdNgnAsync(ct);
        if (fetched is null)
        {
            throw new DomainException("Today's USD/NGN rate is UNKNOWN. The published feed did not return a figure.");
        }

        db.ExchangeRates.Add(new ExchangeRate
        {
            OwnerId = owner.Id,
            From = Currency.Usd,
            To = Currency.Ngn,
            Rate = fetched.Value.Rate,
            AsOf = today,
            Source = FxRateClient.SourceName
        });
        await db.SaveChangesAsync(ct);
        return new ExchangeRateDto("USD", "NGN", fetched.Value.Rate, today, FxRateClient.SourceName);
    }

    private async Task<ExchangeRate?> TodaysUsdNgnAsync(Guid ownerId, DateOnly today, CancellationToken ct)
    {
        var rows = await db.ExchangeRates
            .Where(r => r.OwnerId == ownerId && r.From == Currency.Usd && r.To == Currency.Ngn && r.AsOf == today)
            .ToListAsync(ct);
        return rows
            .OrderByDescending(r => r.Source == "manual")
            .ThenByDescending(r => r.RecordedAtUtc)
            .FirstOrDefault();
    }

    private static ExchangeRateDto ToRateDto(ExchangeRate rate) =>
        new(rate.From.ToString(), rate.To.ToString(), rate.Rate, rate.AsOf, rate.Source);

    public async Task<PensionDto> PensionAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var pension = await db.Pensions.FirstOrDefaultAsync(p => p.OwnerId == owner.Id, ct);
        if (pension?.CurrentBalanceMinor is null)
        {
            return new PensionDto(MoneyDto.Unknown("Retirement / pension balance is unknown until recorded."),
                null, null, "Pension balance is unrecorded.");
        }

        return new PensionDto(
            MoneyDto.Of(pension.CurrentBalanceMinor.Value, pension.Currency, pension.Provenance),
            pension.EmployeeContributionMinor is null ? null : MoneyDto.Of(pension.EmployeeContributionMinor.Value, pension.Currency, Provenance.Confirmed),
            pension.EmployerContributionMinor is null ? null : MoneyDto.Of(pension.EmployerContributionMinor.Value, pension.Currency, Provenance.Confirmed),
            pension.Provenance == Provenance.Confirmed ? "Retirement figures are as entered." : "Last-known retirement balance.");
    }

    public async Task UpdatePensionAsync(decimal? balance, decimal? employee, decimal? employer, int? retirementAge, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var pension = await db.Pensions.FirstOrDefaultAsync(p => p.OwnerId == owner.Id, ct);
        if (pension is null)
        {
            pension = new PensionAccount { OwnerId = owner.Id, Currency = owner.BaseCurrency };
            db.Pensions.Add(pension);
        }
        pension.CurrentBalanceMinor = balance is null ? null : (long)(balance.Value * 100);
        pension.EmployeeContributionMinor = employee is null ? null : (long)(employee.Value * 100);
        pension.EmployerContributionMinor = employer is null ? null : (long)(employer.Value * 100);
        pension.RetirementAge = retirementAge;
        pension.Provenance = balance is null ? Provenance.Unknown : Provenance.Confirmed;
        await db.SaveChangesAsync(ct);
    }

    public async Task<RetirementDto> RetirementAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var assumptions = await db.RetirementAssumptions.FirstOrDefaultAsync(r => r.OwnerId == owner.Id, ct);
        if (assumptions is null)
        {
            assumptions = new RetirementAssumption { OwnerId = owner.Id };
            db.RetirementAssumptions.Add(assumptions);
            await db.SaveChangesAsync(ct);
        }
        var invested = await db.Holdings.Where(h => h.OwnerId == owner.Id && h.IncludeInNetWorth && !h.IsExpectedReceivable && h.Provenance == Provenance.Confirmed && h.Currency == owner.BaseCurrency)
            .SumAsync(h => (long?)h.AmountMinor, ct) ?? 0;
        var scenarios = RetirementCalculator.Project(
            assumptions.CurrentAge ?? owner.Age,
            assumptions.RetirementAge,
            invested == 0 ? null : invested,
            assumptions.InvestmentsConfirmed,
            assumptions.MonthlyContributionMinor,
            assumptions.ConservativeReturn,
            assumptions.BaseReturn,
            assumptions.AggressiveReturn,
            assumptions.Inflation);
        return new RetirementDto(scenarios[0].Sentence,
            scenarios.Select(s => new RetirementScenarioDto(s.Name, s.Sentence,
                s.FutureValueMinor is null ? null : MoneyDto.Estimate(s.FutureValueMinor.Value, owner.BaseCurrency, s.Sentence))).ToList());
    }

    public async Task UpdateRetirementAsync(RetirementAssumption patch, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var row = await db.RetirementAssumptions.FirstOrDefaultAsync(r => r.OwnerId == owner.Id, ct);
        if (row is null)
        {
            row = new RetirementAssumption { OwnerId = owner.Id };
            db.RetirementAssumptions.Add(row);
        }
        row.CurrentAge = patch.CurrentAge;
        row.RetirementAge = patch.RetirementAge;
        row.MonthlyContributionMinor = patch.MonthlyContributionMinor;
        row.ConservativeReturn = patch.ConservativeReturn;
        row.BaseReturn = patch.BaseReturn;
        row.AggressiveReturn = patch.AggressiveReturn;
        row.Inflation = patch.Inflation;
        row.DesiredAnnualSpendingMinor = patch.DesiredAnnualSpendingMinor;
        row.WithdrawalRate = patch.WithdrawalRate;
        row.InvestmentsConfirmed = patch.InvestmentsConfirmed;
        owner.Age = patch.CurrentAge;
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<BusinessDto>> BusinessesAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var businesses = await db.Businesses.Where(b => b.OwnerId == owner.Id && b.IsActive).OrderBy(b => b.Name).ToListAsync(ct);
        var list = new List<BusinessDto>();
        foreach (var b in businesses)
        {
            list.Add(await CalculateBusinessDtoAsync(owner, b, ct));
        }
        return list;
    }

    public async Task<BusinessDto?> BusinessBySlugAsync(string slug, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var business = await db.Businesses.FirstOrDefaultAsync(b => b.OwnerId == owner.Id && b.Slug == slug, ct);
        if (business is null) return null;
        return await CalculateBusinessDtoAsync(owner, business, ct);
    }

    public async Task<BusinessDto?> BusinessAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var business = await db.Businesses.FirstOrDefaultAsync(b => b.OwnerId == owner.Id && b.Slug == "matchpredictor", ct)
                       ?? await db.Businesses.FirstOrDefaultAsync(b => b.OwnerId == owner.Id, ct);
        if (business is null) return null;
        return await CalculateBusinessDtoAsync(owner, business, ct);
    }

    public async Task<BusinessDto> CreateBusinessAsync(BusinessWriteRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var slug = string.IsNullOrWhiteSpace(request.Slug)
            ? request.Name.Trim().ToLowerInvariant().Replace(" ", "-")
            : request.Slug.Trim().ToLowerInvariant();

        if (await db.Businesses.AnyAsync(b => b.OwnerId == owner.Id && b.Slug == slug, ct))
        {
            throw new DomainException($"A business with identifier '{slug}' already exists.");
        }

        var business = new Business
        {
            OwnerId = owner.Id,
            Slug = slug,
            Name = request.Name.Trim(),
            Description = request.Description?.Trim(),
            ReinvestPercent = request.ReinvestPercent > 0 ? request.ReinvestPercent : 70,
            PersonalPercent = request.PersonalPercent > 0 ? request.PersonalPercent : 30,
            IsActive = true
        };

        db.Businesses.Add(business);
        await AuditAsync(owner.Id, "create", "Business", business.Id, $"Created business {business.Name}.", ct);
        await db.SaveChangesAsync(ct);
        return await CalculateBusinessDtoAsync(owner, business, ct);
    }

    private async Task<BusinessDto> CalculateBusinessDtoAsync(Owner owner, Business business, CancellationToken ct)
    {
        var txs = await db.Transactions.Include(t => t.Category)
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided &&
                        (t.BusinessId == business.Id || (business.Slug == "matchpredictor" && t.BusinessId == null && t.IsBusiness)))
            .ToListAsync(ct);
        var revenue = txs.Where(t => t.Type == TransactionType.BusinessRevenue).Sum(t => t.AmountMinor);
        var expenses = txs.Where(t => t.Type is TransactionType.BusinessExpense or TransactionType.Expense).Sum(t => t.AmountMinor);

        List<BusinessBaselineLineRequest> baselines = [];
        if (!string.IsNullOrWhiteSpace(business.BaselineCostsJson))
        {
            try
            {
                baselines = System.Text.Json.JsonSerializer.Deserialize<List<BusinessBaselineLineRequest>>(business.BaselineCostsJson) ?? [];
            }
            catch { }
        }

        if (baselines.Count == 0 && business.Slug == "matchpredictor")
        {
            baselines.Add(new BusinessBaselineLineRequest("Hosting", 0, "NGN", "Unknown", "Enter the actual Railway naira charge."));
            baselines.Add(new BusinessBaselineLineRequest("Domain", 0, "NGN", "Unknown", "Enter the actual domain naira charge."));
            baselines.Add(new BusinessBaselineLineRequest("Database", 15000, "NGN", "Estimate", "Workbook listed Neon at ₦15,000 as a plan estimate."));
            baselines.Add(new BusinessBaselineLineRequest("AI / API", 0, "NGN", "Unknown", "Enter the actual AI token naira charge."));
        }

        var lines = new List<BusinessLineDto>();
        long baselineExpensesSum = 0;

        var txGroups = txs.Where(t => t.Type != TransactionType.BusinessRevenue)
            .GroupBy(t => t.Category?.Name ?? "Other")
            .ToDictionary(g => g.Key, g => g.Sum(x => x.AmountMinor));

        var processedCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in baselines)
        {
            processedCategories.Add(b.Category);
            if (txGroups.TryGetValue(b.Category, out var txSum))
            {
                lines.Add(new BusinessLineDto(b.Category, MoneyDto.Of(txSum, Currency.Ngn, Provenance.Confirmed)));
            }
            else
            {
                var minor = (long)(b.AmountMajor * 100m);
                baselineExpensesSum += minor;
                if (minor > 0)
                {
                    var prov = Enum.TryParse<Provenance>(b.Provenance, true, out var p) ? p : Provenance.Estimate;
                    lines.Add(new BusinessLineDto(b.Category, MoneyDto.Of(minor, Currency.Ngn, prov, asOf: null, needed: b.Notes)));
                }
                else
                {
                    lines.Add(new BusinessLineDto(b.Category, MoneyDto.Unknown(b.Notes ?? $"Enter the actual {b.Category} naira charge.")));
                }
            }
        }

        foreach (var (cat, sum) in txGroups)
        {
            if (!processedCategories.Contains(cat))
            {
                lines.Add(new BusinessLineDto(cat, MoneyDto.Of(sum, Currency.Ngn, Provenance.Confirmed)));
            }
        }

        var totalExpensesMinor = expenses > 0 ? expenses : baselineExpensesSum;
        var expensesDto = expenses > 0
            ? MoneyDto.Of(expenses, Currency.Ngn, Provenance.Confirmed)
            : (baselineExpensesSum > 0
                ? MoneyDto.Of(baselineExpensesSum, Currency.Ngn, Provenance.Estimate, asOf: null, needed: "Calculated from configured baseline costs.")
                : MoneyDto.Unknown($"No confirmed {business.Name} expenses have been entered yet."));

        var netMinor = revenue - totalExpensesMinor;
        var netDto = expenses == 0 && revenue == 0 && baselineExpensesSum == 0
            ? MoneyDto.Unknown("Net result is UNKNOWN until actual costs and revenue are entered.")
            : MoneyDto.Of(netMinor, Currency.Ngn, expenses > 0 || revenue > 0 ? Provenance.Confirmed : Provenance.Estimate);

        return new BusinessDto(
            business.Id,
            business.Slug,
            business.Name,
            business.Description,
            MoneyDto.Of(revenue, Currency.Ngn, Provenance.Confirmed),
            expensesDto,
            netDto,
            business.ReinvestPercent,
            business.PersonalPercent,
            business.IsActive,
            lines);
    }

    public async Task<BusinessDto> LogBusinessTransactionAsync(string slug, BusinessTransactionRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var business = await db.Businesses.FirstOrDefaultAsync(b => b.OwnerId == owner.Id && b.Slug == slug, ct)
                       ?? throw new DomainException($"Business '{slug}' was not found.");
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.OwnerId == owner.Id && a.Id == request.AccountId, ct)
                      ?? throw new DomainException("Selected payment account does not exist.");

        var currency = MoneyMapping.ParseCurrency(request.Currency);
        var amount = Money.FromMajor(request.Amount, currency);
        if (amount.MinorUnits <= 0) throw new DomainException("Transaction amount must be greater than zero.");

        var isRevenue = request.Type.Equals("Revenue", StringComparison.OrdinalIgnoreCase) ||
                        request.Type.Equals("BusinessRevenue", StringComparison.OrdinalIgnoreCase);
        var txType = isRevenue ? TransactionType.BusinessRevenue : TransactionType.BusinessExpense;

        var catName = string.IsNullOrWhiteSpace(request.Category) ? (isRevenue ? "Business Revenue" : "Business Expense") : request.Category.Trim();
        var catSlug = $"biz-{slug}-{catName.ToLowerInvariant().Replace(" ", "-").Replace("/", "-")}";

        var category = await db.Categories.FirstOrDefaultAsync(c => c.OwnerId == owner.Id && (c.Slug == catSlug || c.Name == catName), ct);
        if (category is null)
        {
            category = new Category
            {
                OwnerId = owner.Id,
                Slug = catSlug,
                Name = catName,
                IsBusiness = true
            };
            db.Categories.Add(category);
        }

        var description = string.IsNullOrWhiteSpace(request.Description)
            ? $"{business.Name} {catName}"
            : request.Description.Trim();

        var tx = new LedgerTransaction
        {
            OwnerId = owner.Id,
            Date = request.Date,
            Type = txType,
            AccountId = account.Id,
            AmountMinor = amount.MinorUnits,
            FeeMinor = 0,
            Currency = currency,
            CategoryId = category.Id,
            BusinessId = business.Id,
            Description = description,
            Notes = request.Notes?.Trim(),
            Tags = $"business,{slug},{catName.ToLowerInvariant()}",
            IsBusiness = true,
            IsTransfer = false,
            CreatedAtUtc = DateTime.UtcNow
        };

        var signed = isRevenue ? amount.MinorUnits : -amount.MinorUnits;
        tx.Postings.Add(new Posting
        {
            AccountId = account.Id,
            AmountMinor = signed,
            Currency = currency,
            Role = "primary"
        });

        db.Transactions.Add(tx);
        await AuditAsync(owner.Id, "create", "Transaction", tx.Id, $"Logged {txType} of {amount.Format()} for {business.Name}.", ct);
        await db.SaveChangesAsync(ct);

        return await CalculateBusinessDtoAsync(owner, business, ct);
    }

    public async Task<BusinessDto> UpdateBusinessBaselineLineAsync(string slug, BusinessBaselineLineRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var business = await db.Businesses.FirstOrDefaultAsync(b => b.OwnerId == owner.Id && b.Slug == slug, ct)
                       ?? throw new DomainException($"Business '{slug}' was not found.");

        List<BusinessBaselineLineRequest> baselines = [];
        if (!string.IsNullOrWhiteSpace(business.BaselineCostsJson))
        {
            try
            {
                baselines = System.Text.Json.JsonSerializer.Deserialize<List<BusinessBaselineLineRequest>>(business.BaselineCostsJson) ?? [];
            }
            catch { }
        }

        if (baselines.Count == 0 && business.Slug == "matchpredictor")
        {
            baselines.Add(new BusinessBaselineLineRequest("Hosting", 0, "NGN", "Unknown", "Enter the actual Railway naira charge."));
            baselines.Add(new BusinessBaselineLineRequest("Domain", 0, "NGN", "Unknown", "Enter the actual domain naira charge."));
            baselines.Add(new BusinessBaselineLineRequest("Database", 15000, "NGN", "Estimate", "Workbook listed Neon at ₦15,000 as a plan estimate."));
            baselines.Add(new BusinessBaselineLineRequest("AI / API", 0, "NGN", "Unknown", "Enter the actual AI token naira charge."));
        }

        var idx = baselines.FindIndex(b => b.Category.Equals(request.Category, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            baselines[idx] = request;
        }
        else
        {
            baselines.Add(request);
        }

        business.BaselineCostsJson = System.Text.Json.JsonSerializer.Serialize(baselines);
        await AuditAsync(owner.Id, "update", "BusinessBaseline", business.Id, $"Updated baseline cost for {business.Name} line {request.Category}.", ct);
        await db.SaveChangesAsync(ct);

        return await CalculateBusinessDtoAsync(owner, business, ct);
    }

    public async Task<BusinessDto> UpdateBusinessBaselineAsync(string slug, List<BusinessBaselineLineRequest> request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var business = await db.Businesses.FirstOrDefaultAsync(b => b.OwnerId == owner.Id && b.Slug == slug, ct)
                       ?? throw new DomainException($"Business '{slug}' was not found.");

        business.BaselineCostsJson = System.Text.Json.JsonSerializer.Serialize(request);
        await AuditAsync(owner.Id, "update", "BusinessBaseline", business.Id, $"Updated all baseline costs for {business.Name}.", ct);
        await db.SaveChangesAsync(ct);

        return await CalculateBusinessDtoAsync(owner, business, ct);
    }

    public async Task UpdateBusinessSplitAsync(string slug, int reinvest, int personal, CancellationToken ct)
    {
        if (reinvest + personal != 100) throw new DomainException("Reinvestment and personal percentages must add to 100.");
        var owner = await RequireOwner(ct);
        var business = await db.Businesses.SingleAsync(b => b.OwnerId == owner.Id && b.Slug == slug, ct);
        business.ReinvestPercent = reinvest;
        business.PersonalPercent = personal;
        if (slug == "matchpredictor")
        {
            owner.BusinessReinvestPercent = reinvest;
            owner.BusinessPersonalPercent = personal;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task UpdateBusinessSplitAsync(int reinvest, int personal, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var biz = await db.Businesses.FirstOrDefaultAsync(b => b.OwnerId == owner.Id && b.Slug == "matchpredictor", ct)
                  ?? await db.Businesses.FirstOrDefaultAsync(b => b.OwnerId == owner.Id, ct);
        if (biz != null)
        {
            await UpdateBusinessSplitAsync(biz.Slug, reinvest, personal, ct);
        }
        else
        {
            if (reinvest + personal != 100) throw new DomainException("Reinvestment and personal percentages must add to 100.");
            owner.BusinessReinvestPercent = reinvest;
            owner.BusinessPersonalPercent = personal;
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<IReadOnlyList<LiabilityDto>> LiabilitiesAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var rows = await db.Liabilities.Where(l => l.OwnerId == owner.Id && l.IsActive).OrderBy(l => l.Name).ToListAsync(ct);
        return rows.Select(l => new LiabilityDto(
            l.Id, l.Slug, l.Name, l.Lender,
            MoneyDto.Of(l.PrincipalMinor, l.Currency, l.Provenance),
            MoneyDto.Of(l.BalanceMinor, l.Currency, l.Provenance),
            l.InterestRatePercent,
            MoneyDto.Of(l.MonthlyPaymentMinor, l.Currency, l.Provenance),
            l.DueDate,
            l.Provenance.ToString().ToLowerInvariant(),
            l.Notes,
            l.IsActive)).ToList();
    }

    public async Task<LiabilityDto> CreateLiabilityAsync(LiabilityWriteRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var currency = MoneyMapping.ParseCurrency(request.Currency);
        var slug = string.IsNullOrWhiteSpace(request.Slug)
            ? request.Name.Trim().ToLowerInvariant().Replace(" ", "-")
            : request.Slug.Trim().ToLowerInvariant();

        var liability = new Liability
        {
            OwnerId = owner.Id,
            Slug = slug,
            Name = request.Name.Trim(),
            Lender = request.Lender.Trim(),
            PrincipalMinor = Money.FromMajor(request.Principal, currency).MinorUnits,
            BalanceMinor = Money.FromMajor(request.Balance, currency).MinorUnits,
            Currency = currency,
            InterestRatePercent = request.InterestRatePercent,
            MonthlyPaymentMinor = Money.FromMajor(request.MonthlyPayment, currency).MinorUnits,
            DueDate = request.DueDate,
            Notes = request.Notes,
            Provenance = Provenance.Confirmed,
            IsActive = true
        };

        db.Liabilities.Add(liability);
        await AuditAsync(owner.Id, "create", "Liability", liability.Id, $"Recorded liability {liability.Name}.", ct);
        await db.SaveChangesAsync(ct);

        return new LiabilityDto(
            liability.Id, liability.Slug, liability.Name, liability.Lender,
            MoneyDto.Of(liability.PrincipalMinor, liability.Currency, liability.Provenance),
            MoneyDto.Of(liability.BalanceMinor, liability.Currency, liability.Provenance),
            liability.InterestRatePercent,
            MoneyDto.Of(liability.MonthlyPaymentMinor, liability.Currency, liability.Provenance),
            liability.DueDate,
            liability.Provenance.ToString().ToLowerInvariant(),
            liability.Notes,
            liability.IsActive);
    }

    public async Task UpdateLiabilityAsync(Guid id, decimal balance, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var liability = await db.Liabilities.SingleAsync(l => l.Id == id && l.OwnerId == owner.Id, ct);
        liability.BalanceMinor = Money.FromMajor(balance, liability.Currency).MinorUnits;
        if (liability.BalanceMinor <= 0)
        {
            liability.IsActive = false;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<CounterpartyLoanDto>> CounterpartyLoansAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var rows = await db.CounterpartyLoans.Where(l => l.OwnerId == owner.Id && l.IsActive).OrderByDescending(l => l.LentDate).ToListAsync(ct);
        return rows.Select(l => new CounterpartyLoanDto(
            l.Id, l.BorrowerName,
            MoneyDto.Of(l.AmountMinor, l.Currency, Provenance.Confirmed),
            MoneyDto.Of(l.BalanceRemainingMinor, l.Currency, Provenance.Confirmed),
            l.LentDate, l.ExpectedRepaymentDate, l.Status, l.Notes, l.IsActive)).ToList();
    }

    public async Task<CounterpartyLoanDto> CreateCounterpartyLoanAsync(CounterpartyLoanWriteRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var currency = MoneyMapping.ParseCurrency(request.Currency);
        var loan = new CounterpartyLoan
        {
            OwnerId = owner.Id,
            BorrowerName = request.BorrowerName.Trim(),
            AmountMinor = Money.FromMajor(request.Amount, currency).MinorUnits,
            BalanceRemainingMinor = Money.FromMajor(request.BalanceRemaining, currency).MinorUnits,
            Currency = currency,
            LentDate = request.LentDate,
            ExpectedRepaymentDate = request.ExpectedRepaymentDate,
            Notes = request.Notes,
            Status = "Active",
            IsActive = true
        };

        db.CounterpartyLoans.Add(loan);
        await AuditAsync(owner.Id, "create", "CounterpartyLoan", loan.Id, $"Recorded loan to {loan.BorrowerName}.", ct);
        await db.SaveChangesAsync(ct);

        return new CounterpartyLoanDto(
            loan.Id, loan.BorrowerName,
            MoneyDto.Of(loan.AmountMinor, loan.Currency, Provenance.Confirmed),
            MoneyDto.Of(loan.BalanceRemainingMinor, loan.Currency, Provenance.Confirmed),
            loan.LentDate, loan.ExpectedRepaymentDate, loan.Status, loan.Notes, loan.IsActive);
    }

    public async Task UpdateCounterpartyLoanAsync(Guid id, decimal balanceRemaining, string status, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var loan = await db.CounterpartyLoans.SingleAsync(l => l.Id == id && l.OwnerId == owner.Id, ct);
        loan.BalanceRemainingMinor = Money.FromMajor(balanceRemaining, loan.Currency).MinorUnits;
        loan.Status = status;
        if (loan.BalanceRemainingMinor <= 0 || status.Equals("Repaid", StringComparison.OrdinalIgnoreCase))
        {
            loan.IsActive = false;
        }
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<FixedAssetDto>> FixedAssetsAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var rows = await db.FixedAssets.Where(f => f.OwnerId == owner.Id && f.IsActive).OrderBy(f => f.Name).ToListAsync(ct);
        return rows.Select(f => new FixedAssetDto(
            f.Id, f.Name, f.Category,
            MoneyDto.Of(f.PurchasePriceMinor, f.Currency, Provenance.Confirmed),
            MoneyDto.Of(f.CurrentValuationMinor, f.Currency, Provenance.Confirmed),
            f.PurchaseDate, f.UsefulLifeMonths,
            MoneyDto.Of(f.SalvageValueMinor, f.Currency, Provenance.Confirmed),
            f.Notes, f.IncludeInNetWorth, f.IsActive)).ToList();
    }

    public async Task<FixedAssetDto> CreateFixedAssetAsync(FixedAssetWriteRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var currency = MoneyMapping.ParseCurrency(request.Currency);
        var asset = new FixedAsset
        {
            OwnerId = owner.Id,
            Name = request.Name.Trim(),
            Category = request.Category.Trim(),
            PurchasePriceMinor = Money.FromMajor(request.PurchasePrice, currency).MinorUnits,
            CurrentValuationMinor = Money.FromMajor(request.CurrentValuation, currency).MinorUnits,
            Currency = currency,
            PurchaseDate = request.PurchaseDate,
            UsefulLifeMonths = request.UsefulLifeMonths > 0 ? request.UsefulLifeMonths : 36,
            SalvageValueMinor = Money.FromMajor(request.SalvageValue, currency).MinorUnits,
            Notes = request.Notes,
            IncludeInNetWorth = request.IncludeInNetWorth,
            IsActive = true
        };

        db.FixedAssets.Add(asset);
        await AuditAsync(owner.Id, "create", "FixedAsset", asset.Id, $"Added fixed asset {asset.Name}.", ct);
        await db.SaveChangesAsync(ct);

        return new FixedAssetDto(
            asset.Id, asset.Name, asset.Category,
            MoneyDto.Of(asset.PurchasePriceMinor, asset.Currency, Provenance.Confirmed),
            MoneyDto.Of(asset.CurrentValuationMinor, asset.Currency, Provenance.Confirmed),
            asset.PurchaseDate, asset.UsefulLifeMonths,
            MoneyDto.Of(asset.SalvageValueMinor, asset.Currency, Provenance.Confirmed),
            asset.Notes, asset.IncludeInNetWorth, asset.IsActive);
    }

    public async Task UpdateFixedAssetAsync(Guid id, FixedAssetWriteRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var asset = await db.FixedAssets.SingleAsync(f => f.Id == id && f.OwnerId == owner.Id, ct);
        var currency = MoneyMapping.ParseCurrency(request.Currency);
        asset.Name = request.Name.Trim();
        asset.Category = request.Category.Trim();
        asset.PurchasePriceMinor = Money.FromMajor(request.PurchasePrice, currency).MinorUnits;
        asset.CurrentValuationMinor = Money.FromMajor(request.CurrentValuation, currency).MinorUnits;
        asset.Currency = currency;
        asset.PurchaseDate = request.PurchaseDate;
        asset.UsefulLifeMonths = request.UsefulLifeMonths > 0 ? request.UsefulLifeMonths : 36;
        asset.SalvageValueMinor = Money.FromMajor(request.SalvageValue, currency).MinorUnits;
        asset.Notes = request.Notes;
        asset.IncludeInNetWorth = request.IncludeInNetWorth;
        await db.SaveChangesAsync(ct);
    }

    public async Task<SpendingVelocityDto> GetSpendingVelocityAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var today = MoneyMapping.Today();
        var (start, end) = MoneyMapping.MonthBounds(today);
        var month = await MonthTotalsAsync(owner.Id, start, end, ct);
        var spendable = await BuildSpendableAsync(owner, ct);

        var daysInMonth = DateTime.DaysInMonth(today.Year, today.Month);
        var daysElapsed = Math.Max(1, today.Day);
        var daysRemaining = Math.Max(1, daysInMonth - today.Day + 1);

        var spendableMinor = Math.Max(0, spendable.Amount.Minor ?? 0);
        var monthToDateExpensesMinor = Math.Max(0, month.Expenses.Minor ?? 0);

        var actualDailySpendMinor = monthToDateExpensesMinor / daysElapsed;
        var allowedBurnPerDayMinor = daysRemaining > 0 ? (spendableMinor / daysRemaining) : 0;

        var pacingRatio = allowedBurnPerDayMinor > 0
            ? Math.Round((decimal)actualDailySpendMinor / allowedBurnPerDayMinor, 2)
            : 1.0m;

        string status;
        string sentence;
        if (spendableMinor <= 0)
        {
            status = "Exhausted";
            sentence = "Daily spendable pool is exhausted for the remainder of this month.";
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
            sentence = $"Burning faster than target ({Money.FromMajor(actualDailySpendMinor / 100m, owner.BaseCurrency)}/day vs {Money.FromMajor(allowedBurnPerDayMinor / 100m, owner.BaseCurrency)}/day allowed). Slow down to avoid running out.";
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

    public async Task<StatementParseResultDto> ParseStatementAsync(StatementParseRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        return await statementParser.ParseStatementAsync(owner.Id, request, ct);
    }

    public async Task<int> CommitStatementAsync(StatementCommitRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var count = 0;
        foreach (var tx in request.Transactions)
        {
            await CreateTransactionAsync(tx, ct);
            count++;
        }
        await AuditAsync(owner.Id, "commit", "Statement", owner.Id, $"Committed {count} statement transactions.", ct);
        return count;
    }

    public async Task RebalanceEnvelopesAsync(EnvelopeRebalanceRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var fromEnv = await db.Envelopes.SingleOrDefaultAsync(e => e.Id == request.FromEnvelopeId && e.OwnerId == owner.Id, ct)
                      ?? throw new DomainException("Source envelope not found.");
        var toEnv = await db.Envelopes.SingleOrDefaultAsync(e => e.Id == request.ToEnvelopeId && e.OwnerId == owner.Id, ct)
                    ?? throw new DomainException("Target envelope not found.");

        var transferAmountMinor = (long)(request.Amount * 100m);
        if (transferAmountMinor <= 0)
        {
            throw new DomainException("Rebalance amount must be positive.");
        }

        var fromAssignments = await db.Assignments.Where(a => a.EnvelopeId == fromEnv.Id).ToListAsync(ct);
        var totalFromMinor = fromAssignments.Sum(a => a.AmountMinor);
        if (totalFromMinor < transferAmountMinor)
        {
            throw new DomainException($"Cannot transfer {Money.FromMajor(request.Amount, owner.BaseCurrency)} from {fromEnv.Name}; envelope only holds {Money.FromMajor(totalFromMinor / 100m, owner.BaseCurrency)}.");
        }

        var targetAccount = fromAssignments.First().AccountId;
        db.Assignments.Add(new EnvelopeAssignment
        {
            AccountId = targetAccount,
            EnvelopeId = fromEnv.Id,
            AmountMinor = -transferAmountMinor,
            Currency = owner.BaseCurrency,
            AsOf = MoneyMapping.Today(),
            Notes = $"Rebalance to {toEnv.Name}: {request.Notes}"
        });

        db.Assignments.Add(new EnvelopeAssignment
        {
            AccountId = targetAccount,
            EnvelopeId = toEnv.Id,
            AmountMinor = transferAmountMinor,
            Currency = owner.BaseCurrency,
            AsOf = MoneyMapping.Today(),
            Notes = $"Rebalance from {fromEnv.Name}: {request.Notes}"
        });

        await db.SaveChangesAsync(ct);
        await AuditAsync(owner.Id, "rebalance", "Envelope", toEnv.Id, $"Rebalanced {Money.FromMajor(request.Amount, owner.BaseCurrency)} from {fromEnv.Name} to {toEnv.Name}.", ct);
    }

    public async Task<IReadOnlyList<ActionDto>> ActionsAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        return await GenerateActionsAsync(owner, MoneyMapping.Today(), ct);
    }

    public async Task ResolveActionAsync(Guid id, ActionState state, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var action = await db.Actions.SingleAsync(a => a.Id == id && a.OwnerId == owner.Id, ct);
        action.State = state;
        action.ResolvedAtUtc = DateTime.UtcNow;
        if (state == ActionState.Snoozed) action.SnoozeUntil = MoneyMapping.Today().AddDays(1);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<CalendarItemDto>> CalendarAsync(int year, int month, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var start = new DateOnly(year, month, 1);
        var end = start.AddMonths(1).AddDays(-1);
        var items = new List<CalendarItemDto>();
        foreach (var row in await db.RecurringItems.Where(r => r.OwnerId == owner.Id && r.IsActive).ToListAsync(ct))
        {
            var day = Math.Min(row.DayOfMonth, DateTime.DaysInMonth(year, month));
            items.Add(new CalendarItemDto(new DateOnly(year, month, day), row.Name, row.Kind,
                row.AmountMinor is null ? null : MoneyDto.Of(row.AmountMinor.Value, row.Currency, Provenance.Plan)));
        }

        foreach (var sub in await db.Subscriptions.Where(s => s.OwnerId == owner.Id && s.IsActive && s.NextBillingDate >= start && s.NextBillingDate <= end).ToListAsync(ct))
        {
            items.Add(new CalendarItemDto(sub.NextBillingDate, sub.Name, "subscription",
                sub.AmountMinor == 0 ? MoneyDto.Unknown($"Enter the actual {sub.Name} charge.") : MoneyDto.Of(sub.AmountMinor, sub.Currency, Provenance.Plan)));
        }

        return items.OrderBy(i => i.Date).ToList();
    }

    public async Task<IReadOnlyList<AlertDto>> AlertsAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var alerts = new List<AlertDto>();
        var accounts = await db.Accounts.AsNoTracking().Where(a => a.OwnerId == owner.Id && a.IsActive).ToListAsync(ct);
        var metricsByAccount = await LoadAccountMetricsBatchAsync(accounts, ct);
        var accountById = accounts.ToDictionary(a => a.Id);

        foreach (var account in accounts)
        {
            var recon = metricsByAccount[account.Id].Reconciliation;
            if (recon.Status == ReconciliationStatus.Unreconciled)
            {
                alerts.Add(new AlertDto("Reconciliation", recon.Sentence));
            }
        }

        var budget = await BudgetAsync(ct);
        foreach (var item in budget.Where(b => b.Status is "OverBudget" or "Warning"))
        {
            alerts.Add(new AlertDto(item.Status == "OverBudget" ? "Overspending" : "CashFlow", item.Sentence));
        }

        var today = MoneyMapping.Today();
        var (start, _) = MoneyMapping.MonthBounds(today);
        var emergencyGoal = await db.Goals.AsNoTracking().FirstOrDefaultAsync(g => g.OwnerId == owner.Id && (g.Kind == GoalKind.Emergency || g.Slug.Contains("emergency")), ct);
        if (emergencyGoal != null && emergencyGoal.MonthlyContributionMinor is long targetContribution && targetContribution > 0)
        {
            var emergencyMoved = await db.Transactions.AsNoTracking().AnyAsync(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= start && (t.Description.Contains("Emergency") || (t.Envelope != null && t.Envelope.Class == EnvelopeClass.Emergency)), ct);
            if (today.Day >= 28 && !emergencyMoved)
            {
                alerts.Add(new AlertDto("MissedSavings", $"The planned {MoneyDto.Of(targetContribution, owner.BaseCurrency, Provenance.Plan).Formatted} emergency contribution has not been recorded this month."));
            }
        }

        var due = await db.Subscriptions.AsNoTracking().Where(s => s.OwnerId == owner.Id && s.IsActive && s.NextBillingDate <= today.AddDays(7)).ToListAsync(ct);
        foreach (var sub in due)
        {
            if (!accountById.TryGetValue(sub.PaymentAccountId, out var subAcc)) continue;
            var subAccSnap = metricsByAccount[subAcc.Id].LatestSnapshot;
            if (subAccSnap is null)
            {
                alerts.Add(new AlertDto("SubscriptionFunding", $"{MoneyDto.Of(sub.AmountMinor, sub.Currency, Provenance.Plan).Formatted} for {sub.Name} is scheduled in the next 7 days from {subAcc.Name}. Balance is unconfirmed."));
            }
            else if (subAccSnap.AmountMinor < sub.AmountMinor)
            {
                alerts.Add(new AlertDto("SubscriptionFunding", $"{subAcc.Name} needs {MoneyDto.Of(sub.AmountMinor - subAccSnap.AmountMinor, sub.Currency, Provenance.Plan).Formatted} before {sub.Name} renews."));
            }
        }

        return alerts
            .OrderBy(a => a.Priority switch
            {
                "Reconciliation" => 1,
                "CashFlow" => 2,
                "Overspending" => 3,
                "MissedSavings" => 4,
                "GoalDelay" => 5,
                _ => 6
            })
            .ToList();
    }

    public async Task<IReadOnlyList<SubscriptionDto>> SubscriptionsAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        return await db.Subscriptions.Where(s => s.OwnerId == owner.Id)
            .OrderBy(s => s.NextBillingDate)
            .Select(s => new SubscriptionDto(s.Id, s.Name,
                s.AmountMinor == 0 ? MoneyDto.Unknown($"Enter the actual {s.Name} charge.") : MoneyDto.Of(s.AmountMinor, s.Currency, Provenance.Plan),
                s.Frequency.ToString(), s.PaymentAccountId, s.NextBillingDate, s.Category, s.IsBusiness, s.IsActive))
            .ToListAsync(ct);
    }

    public async Task UpsertSubscriptionAsync(Subscription row, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        row.OwnerId = owner.Id;
        if (row.Id == Guid.Empty) db.Subscriptions.Add(row);
        else db.Subscriptions.Update(row);
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<FamilySupportDto>> FamilyAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var rows = await db.FamilySupports.Include(f => f.Recipient)
            .Where(f => f.OwnerId == owner.Id)
            .OrderByDescending(f => f.Date)
            .ToListAsync(ct);
        var recurring = await db.FamilyRecipients.Where(r => r.OwnerId == owner.Id && r.IsRecurring).ToListAsync(ct);
        var result = recurring.Select(r => new FamilySupportDto(r.Id, r.Name, MoneyMapping.Today(),
            r.RecurringAmountMinor is null ? MoneyDto.Unknown("Set the recurring amount.") : MoneyDto.Of(r.RecurringAmountMinor.Value, Currency.Ngn, Provenance.Plan),
            "Recurring", r.Purpose)).ToList();
        result.AddRange(rows.Select(r => new FamilySupportDto(r.Id, r.Recipient!.Name, r.Date,
            MoneyDto.Of(r.AmountMinor, r.Currency, Provenance.Confirmed), r.Kind.ToString(), r.Purpose)));
        return result;
    }

    public async Task UpdateFamilyRecipientAsync(Guid id, decimal amount, string purpose, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var recipients = await db.FamilyRecipients.Where(r => r.OwnerId == owner.Id && r.IsRecurring).ToListAsync(ct);
        var row = recipients.Single(r => r.Id == id);
        row.RecurringAmountMinor = Money.NgnFromMajor(amount).MinorUnits;
        row.Purpose = purpose;
        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<RuleDto>> RulesAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        return await db.Rules.Where(r => r.OwnerId == owner.Id)
            .Select(r => new RuleDto(r.Id, r.Code, r.Title, r.Action, r.Control, r.IsActive))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ViolationDto>> ViolationsAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        return await db.Violations.Where(v => v.OwnerId == owner.Id)
            .Join(db.Rules, v => v.RuleId, r => r.Id, (v, r) => new ViolationDto(v.Id, r.Title, v.Message, v.Date, v.IsOpen))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<RecurringItemDto>> RecurringAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var rows = await db.RecurringItems.Where(r => r.OwnerId == owner.Id).ToListAsync(ct);
        return rows.Select(r => new RecurringItemDto(r.Id, r.Name, r.DayOfMonth,
            r.AmountMinor is null ? null : MoneyDto.Of(r.AmountMinor.Value, r.Currency, Provenance.Plan), r.Kind)).ToList();
    }

    public async Task<SettingsDto> SettingsAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var family = await db.FamilyRecipients.Where(r => r.OwnerId == owner.Id && r.IsRecurring).ToListAsync(ct);
        return new SettingsDto(owner.DisplayName,
            owner.OpayMonthlyAllowanceMinor is null
                ? MoneyDto.Unknown("Monthly discretionary allowance not set.")
                : MoneyDto.Of(owner.OpayMonthlyAllowanceMinor.Value, owner.BaseCurrency, Provenance.Confirmed),
            owner.WatchPercent, owner.WarningPercent, owner.OverBudgetPercent,
            owner.BusinessReinvestPercent, owner.BusinessPersonalPercent,
            family.Select(f => new FamilyLineDto(f.Id, f.Name,
                f.RecurringAmountMinor is null ? null : MoneyDto.Of(f.RecurringAmountMinor.Value, owner.BaseCurrency, Provenance.Plan),
                f.Purpose, f.IsRecurring)).ToList(),
            owner.HasMoved);
    }

    public async Task UpdateSettingsAsync(UpdateSettingsRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        if (request.OpayAllowance is not null)
        {
            if (request.OpayAllowance < 0)
            {
                throw new DomainException("Monthly spending allowance cannot be negative.");
            }

            owner.OpayMonthlyAllowanceMinor = (long)(request.OpayAllowance.Value * 100m);
        }

        owner.WatchPercent = request.WatchPercent ?? owner.WatchPercent;
        owner.WarningPercent = request.WarningPercent ?? owner.WarningPercent;
        owner.OverBudgetPercent = request.OverBudgetPercent ?? owner.OverBudgetPercent;
        owner.BusinessReinvestPercent = request.BusinessReinvestPercent ?? owner.BusinessReinvestPercent;
        owner.BusinessPersonalPercent = request.BusinessPersonalPercent ?? owner.BusinessPersonalPercent;
        owner.HasMoved = request.HasMoved ?? owner.HasMoved;
        await db.SaveChangesAsync(ct);
    }

    public async Task RecordActualChargeAsync(string key, decimal amount, DateOnly asOf, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var existing = await db.ActualCharges.SingleOrDefaultAsync(c => c.OwnerId == owner.Id && c.Key == key, ct);
        var minor = Money.NgnFromMajor(amount).MinorUnits;
        if (existing is null)
        {
            db.ActualCharges.Add(new ActualCharge { OwnerId = owner.Id, Key = key, AmountMinor = minor, AsOf = asOf });
        }
        else
        {
            existing.AmountMinor = minor;
            existing.AsOf = asOf;
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<ReportDto> ReportAsync(string name, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var txs = await db.Transactions.Include(t => t.Category).Include(t => t.Account)
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= from && t.Date <= to)
            .ToListAsync(ct);

        IReadOnlyList<ExplainLineDto> lines;
        string summary;
        switch (name.ToLowerInvariant())
        {
            case "spending":
                var spend = txs.Where(t => t.Type == TransactionType.Expense && !t.IsBusiness && t.Category is not { IsBetting: true } && !t.IsTransfer)
                    .GroupBy(t => t.Category?.Name ?? "Other")
                    .Select(g => new ExplainLineDto(g.Key, MoneyDto.Of(g.Sum(x => x.AmountMinor), Currency.Ngn, Provenance.Confirmed), null))
                    .ToList();
                summary = spend.Count == 0
                    ? "No personal expenses were recorded in this period."
                    : $"Personal spending in this period is {Money.FromMajor(spend.Sum(s => s.Amount.Minor ?? 0) / 100m, Currency.Ngn)}.";
                lines = spend;
                break;
            case "family":
                var family = txs.Where(t => t.Category is { IsFamily: true })
                    .Select(t => new ExplainLineDto(t.Description, MoneyDto.Of(t.AmountMinor, t.Currency, Provenance.Confirmed), t.Notes))
                    .ToList();
                summary = $"Family support recorded in this period: {Money.FromMajor(family.Sum(f => f.Amount.Minor ?? 0) / 100m, Currency.Ngn)}. One-off transfers are not turned into recurring obligations.";
                lines = family;
                break;
            case "betting":
                var bets = txs.Where(t => t.Category is { IsBetting: true }).ToList();
                var note = await db.ExternalNotes.SingleOrDefaultAsync(n => n.OwnerId == owner.Id && n.Topic == "sportybet-august", ct);
                lines = bets.Select(t => new ExplainLineDto(t.Description, MoneyDto.Of(t.AmountMinor, t.Currency, Provenance.Confirmed), t.Notes)).ToList();
                summary = bets.Count == 0
                    ? "No betting deposits were recorded in this period. Monthly allocation is ₦0."
                    : $"Betting deposits in the ledger: {Money.FromMajor(bets.Sum(b => b.AmountMinor) / 100m, Currency.Ngn)}. Net result is UNKNOWN without stakes and winnings. {(note?.Body ?? "")}";
                break;
            case "cash-flow":
                var income = txs.Where(t => t.Type is TransactionType.Income or TransactionType.BusinessRevenue).Sum(t => t.AmountMinor);
                var expense = txs.Where(t => t.Type is TransactionType.Expense or TransactionType.BusinessExpense or TransactionType.Fee).Sum(t => t.AmountMinor);
                lines =
                [
                    new ExplainLineDto("Income", MoneyDto.Of(income, Currency.Ngn, Provenance.Confirmed), "Transfers excluded."),
                    new ExplainLineDto("Expenses and fees", MoneyDto.Of(expense, Currency.Ngn, Provenance.Confirmed), "Own-account transfers excluded.")
                ];
                summary = $"Income {Money.FromMajor(income / 100m, Currency.Ngn)} minus expenses and fees {Money.FromMajor(expense / 100m, Currency.Ngn)}.";
                break;
            case "business":
                var biz = await BusinessAsync(ct);
                summary = biz?.Net.Formatted ?? "No business registered";
                lines = biz?.Lines.Select(l => new ExplainLineDto(l.Category, l.Amount, null)).ToList() ?? [];
                break;
            case "reconciliation":
                var recLines = new List<ExplainLineDto>();
                var activeRecAccounts = await db.Accounts.AsNoTracking().Where(a => a.OwnerId == owner.Id && a.IsActive).ToListAsync(ct);
                var recMetrics = await LoadAccountMetricsBatchAsync(activeRecAccounts, ct);
                foreach (var account in activeRecAccounts)
                {
                    var recon = recMetrics[account.Id].Reconciliation;
                    recLines.Add(new ExplainLineDto(account.Name,
                        recon.DifferenceMinor is null ? MoneyDto.Unknown(recon.Sentence) : MoneyDto.Of(recon.DifferenceMinor.Value, Currency.Ngn, Provenance.Confirmed),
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

    public async Task<(string FileName, string ContentType, byte[] Content)> ExportAsync(string format, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var txs = await db.Transactions.Include(t => t.Account).Include(t => t.Category)
            .Where(t => t.OwnerId == owner.Id).OrderBy(t => t.Date).ToListAsync(ct);
        if (format == "json")
        {
            var payload = new
            {
                owner.DisplayName,
                exportedAt = DateTime.UtcNow,
                transactions = txs.Select(ToDto),
                accounts = await AccountsAsync(ct),
                holdings = await HoldingsAsync(ct)
            };
            return ("financeos-export.json", "application/json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts)));
        }

        var csv = new StringBuilder();
        csv.AppendLine("Date,Account,Type,Category,Description,Amount,Fee,Currency,Transfer,Business,Voided,Notes");
        foreach (var tx in txs)
        {
            csv.AppendLine(string.Join(',',
                tx.Date.ToString("yyyy-MM-dd"), Csv(tx.Account?.Name), tx.Type, Csv(tx.Category?.Name), Csv(tx.Description),
                (tx.AmountMinor / 100m).ToString(CultureInfo.InvariantCulture),
                (tx.FeeMinor / 100m).ToString(CultureInfo.InvariantCulture),
                tx.Currency, tx.IsTransfer, tx.IsBusiness, tx.IsVoided, Csv(tx.Notes)));
        }

        if (format == "xlsx")
        {
            return ("financeos-export.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                MinimalXlsx("Transactions", csv.ToString()));
        }

        return ("financeos-export.csv", "text/csv", Encoding.UTF8.GetBytes(csv.ToString()));
    }

    public async Task<int> ImportCsvAsync(string csv, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var accounts = await db.Accounts.Where(a => a.OwnerId == owner.Id).ToListAsync(ct);
        var categories = await db.Categories.Where(c => c.OwnerId == owner.Id).ToListAsync(ct);
        var lines = csv.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var imported = 0;
        foreach (var line in lines.Skip(1))
        {
            var cols = SplitCsv(line);
            if (cols.Length < 7) continue;
            var account = accounts.FirstOrDefault(a => a.Name.Equals(cols[1], StringComparison.OrdinalIgnoreCase) || a.Slug.Equals(cols[1], StringComparison.OrdinalIgnoreCase));
            if (account is null) throw new DomainException($"Import stopped. Account '{cols[1]}' is unknown. Nothing after this line was saved.");
            if (!decimal.TryParse(cols[5], CultureInfo.InvariantCulture, out var amount))
            {
                throw new DomainException($"Import stopped. Amount '{cols[5]}' is not a number.");
            }

            var category = categories.FirstOrDefault(c => c.Name.Equals(cols[3], StringComparison.OrdinalIgnoreCase) || c.Slug.Equals(cols[3], StringComparison.OrdinalIgnoreCase));
            await CreateTransactionAsync(new TransactionWriteRequest(
                DateOnly.Parse(cols[0], CultureInfo.InvariantCulture),
                cols[2], account.Id, null, amount,
                cols.Length > 6 && decimal.TryParse(cols[6], CultureInfo.InvariantCulture, out var fee) ? fee : 0,
                cols.Length > 7 ? cols[7] : "NGN", category?.Id, category?.EnvelopeId, null, null, null,
                cols[4], null, "Imported", "import", false, false), ct);
            imported++;
        }

        return imported;
    }

    public async Task DeleteAllDataAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        await PlanSeeder.ClearOwnerPlanAsync(db, owner, ct);
        owner.PlanSeeded = false;
        if (!string.IsNullOrWhiteSpace(owner.Archetype))
        {
            await TemplateEngine.ApplyTemplateAsync(db, owner, owner.Archetype, owner.BaseCurrency, 0, null, ct);
        }
        else
        {
            await PlanSeeder.SeedAsync(db, owner, ct);
        }
        await AuditAsync(owner.Id, "reset", "Owner", owner.Id, "User requested delete and reseed.", ct);
    }

    public async Task<string> ExportDataJsonAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var data = new
        {
            ExportedAtUtc = DateTime.UtcNow,
            Owner = new { owner.DisplayName, owner.Email, BaseCurrency = owner.BaseCurrency.ToString(), owner.CreatedAtUtc },
            Accounts = await db.Accounts.Where(a => a.OwnerId == owner.Id).ToListAsync(ct),
            Envelopes = await db.Envelopes.Where(e => e.OwnerId == owner.Id).ToListAsync(ct),
            Categories = await db.Categories.Where(c => c.OwnerId == owner.Id).ToListAsync(ct),
            Transactions = await db.Transactions.Include(t => t.Postings).Where(t => t.OwnerId == owner.Id).ToListAsync(ct),
            Goals = await db.Goals.Where(g => g.OwnerId == owner.Id).ToListAsync(ct),
            Holdings = await db.Holdings.Where(h => h.OwnerId == owner.Id).ToListAsync(ct),
            Liabilities = await db.Liabilities.Where(l => l.OwnerId == owner.Id).ToListAsync(ct)
        };
        return JsonSerializer.Serialize(data, JsonOpts);
    }

    public async Task DeleteTenantAccountAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);

        // 1. Clear all ledger lines, accounts, categories, plans, envelopes, and financial records
        await PlanSeeder.ClearOwnerPlanAsync(db, owner, ct);

        // 2. Clear user audit logs
        var auditLogs = await db.AuditLogs.Where(a => a.OwnerId == owner.Id).ToListAsync(ct);
        if (auditLogs.Count > 0)
        {
            db.AuditLogs.RemoveRange(auditLogs);
        }

        // 3. Clear household workspaces owned by this user & cascade member links
        var ownedWorkspaces = await db.HouseholdWorkspaces.Include(w => w.Members)
            .Where(w => w.PrimaryOwnerId == owner.Id).ToListAsync(ct);

        foreach (var ws in ownedWorkspaces)
        {
            var memberUserIds = ws.Members.Select(m => m.UserId).ToList();
            if (memberUserIds.Count > 0)
            {
                var partnerOwners = await db.Owners.Where(o => memberUserIds.Contains(o.Id)).ToListAsync(ct);
                foreach (var partner in partnerOwners)
                {
                    if (partner.ActiveWorkspaceId == ws.Id)
                    {
                        partner.ActiveWorkspaceId = null;
                    }
                }
            }
            db.HouseholdMembers.RemoveRange(ws.Members);
        }
        if (ownedWorkspaces.Count > 0)
        {
            db.HouseholdWorkspaces.RemoveRange(ownedWorkspaces);
        }

        // 4. Remove membership in other households
        var externalMemberships = await db.HouseholdMembers.Where(m => m.UserId == owner.Id).ToListAsync(ct);
        if (externalMemberships.Count > 0)
        {
            db.HouseholdMembers.RemoveRange(externalMemberships);
        }

        // 5. Delete the owner account
        db.Owners.Remove(owner);
        await db.SaveChangesAsync(ct);
    }

    public async Task<AssistantResponseDto> AskAsync(string message, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var today = MoneyMapping.Today();
        var (start, end) = MoneyMapping.MonthBounds(today);
        var month = await MonthTotalsAsync(owner.Id, start, end, ct);
        var spendable = await BuildSpendableAsync(owner, ct);
        var budget = await BudgetAsync(ct);
        var remainingSpend = budget.Where(b => b.Category is not "Betting")
            .Sum(b => Math.Max(0, b.Remaining.Minor ?? 0));
        var housing = await HousingMoneyAsync(owner, ct);
        var biz = await BusinessAsync(ct);
        var violations = await ViolationsAsync(ct);
        var yearStart = new DateOnly(today.Year, 1, 1);
        var familyYear = await db.Transactions.Include(t => t.Category)
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= yearStart && t.Category!.IsFamily)
            .SumAsync(t => t.AmountMinor, ct);
        var open = violations.Where(v => v.IsOpen).ToList();
        var accounts = await db.Accounts.Where(a => a.OwnerId == owner.Id && a.IsActive).ToListAsync(ct);
        var businesses = await db.Businesses.Where(b => b.OwnerId == owner.Id && b.IsActive).ToListAsync(ct);
        var facts = new List<LedgerFact>
        {
            Fact("Actually spendable", spendable.Amount),
            Fact("This month income", month.Income),
            Fact("This month personal expenses", month.Expenses),
            Fact("This month savings", month.Savings),
            Fact("This month family support", month.FamilySupport),
            Fact("This month transfers (not expenses)", month.Transfers),
            Fact("Remaining spend envelopes", MoneyDto.Of(remainingSpend, owner.BaseCurrency, Provenance.Confirmed)),
            Fact("Discretionary monthly allowance", owner.OpayMonthlyAllowanceMinor is long allowance
                ? MoneyDto.Of(allowance, owner.BaseCurrency, Provenance.Confirmed)
                : MoneyDto.Unknown("Monthly allowance not set")),
            Fact("Housing", housing.Amount),
            new("Housing sentence", housing.Sentence, "plan"),
            Fact("Family support this year", MoneyDto.Of(familyYear, owner.BaseCurrency, Provenance.Confirmed)),
            new("Open rule violations", open.Count == 0 ? "none" : $"{open.Count}: {open[0].Message}", "confirmed")
        };

        if (month.Betting.Minor > 0)
        {
            facts.Add(Fact("This month betting recorded", month.Betting));
        }

        if (biz is not null)
        {
            facts.Add(Fact($"{biz.Name} revenue", biz.Revenue));
            facts.Add(Fact($"{biz.Name} expenses", biz.Expenses));
            facts.Add(Fact($"{biz.Name} net", biz.Net));
        }

        foreach (var acc in accounts)
        {
            var accBal = await GetEffectiveAccountBalanceAsync(acc, ct);
            facts.Add(Fact($"{acc.Name} balance", accBal));
            if (acc.MonthlyAllowanceMinor is long accCap)
            {
                facts.Add(Fact($"{acc.Name} monthly allowance", MoneyDto.Of(accCap, acc.Currency, Provenance.Confirmed)));
            }
        }

        foreach (var b in businesses)
        {
            if (b.Slug != "matchpredictor")
            {
                var bDto = await BusinessBySlugAsync(b.Slug, ct);
                if (bDto != null)
                {
                    facts.Add(Fact($"{b.Name} revenue", bDto.Revenue));
                    facts.Add(Fact($"{b.Name} expenses", bDto.Expenses));
                    facts.Add(Fact($"{b.Name} net", bDto.Net));
                }
            }
        }

        if (llm.IsConfigured)
        {
            var user = $"Question: {message}\n\nFacts:\n{LedgerFacts.ToJson(facts)}";
            var text = await llm.CompleteAsync(LedgerFacts.SystemPrompt, user, ct);
            if (!string.IsNullOrWhiteSpace(text))
            {
                return new AssistantResponseDto(message, text, Evidence(facts), false, LedgerFacts.MissingLabels(facts));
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
            var accBal = await GetEffectiveAccountBalanceAsync(matchedAcc, ct);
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
            var parsed = QuickEntryParser.Parse(message, today, new Dictionary<string, string>());
            var amount = parsed.AmountMinor ?? 10_000_000;
            answer = AssistantEngine.AffordPurchase(amount, spendable.Amount.Minor ?? 0, remainingSpend, spendable.Amount.Minor is not null);
        }
        else if (lower.Contains("weekend") || lower.Contains("safely spend"))
        {
            var remainingDays = Math.Max(1, end.DayNumber - today.DayNumber);
            answer = AssistantEngine.WeekendSpend(remainingSpend, remainingDays);
        }
        else if (lower.Contains("disappearing") || lower.Contains("what happened"))
        {
            var bettingText = month.Betting.Minor > 0 ? $", betting {month.Betting.Formatted}" : "";
            answer = AssistantEngine.FromFacts("What happened to my money this month?",
                $"This month: income {month.Income.Formatted}, personal expenses {month.Expenses.Formatted}, savings {month.Savings.Formatted}, family {month.FamilySupport.Formatted}, career/business {month.CareerBusiness.Formatted}{bettingText}. Transfers {month.Transfers.Formatted} are capital movements.",
                []);
        }
        else if (lower.Contains("move") || lower.Contains("housing") || lower.Contains("rent"))
        {
            answer = AssistantEngine.FromFacts("Am I on track with my housing / milestone goal?", housing.Sentence,
                housing.Explain.Lines.Select(l => new ExplainLine(l.Label, l.Amount.Minor, owner.BaseCurrency, Provenance.Confirmed, l.Note)).ToList());
        }
        else if ((lower.Contains("allowance") || lower.Contains("discretionary") || lower.Contains("opay")) && (lower.Contains("transfer") || lower.Contains("should") || lower.Contains("spend")))
        {
            var discretionaryAllowance = owner.OpayMonthlyAllowanceMinor;
            answer = discretionaryAllowance is null
                ? AssistantEngine.FromFacts("How much is my spending allowance?",
                    "A monthly discretionary allowance is not set in Settings. Configure a monthly allowance to track your spending ceiling.",
                    [])
                : AssistantEngine.FromFacts("How much is my spending allowance?",
                    $"Your configured monthly allowance is {Money.FromMajor(discretionaryAllowance.Value / 100m, owner.BaseCurrency)}.",
                    []);
        }
        else if (lower.Contains("family") && (lower.Contains("year") || lower.Contains("given") || lower.Contains("how much")))
        {
            answer = AssistantEngine.FromFacts("How much have I given my family this year?",
                $"Recorded family support this year is {Money.FromMajor(familyYear / 100m, owner.BaseCurrency)}.",
                []);
        }
        else if (lower.Contains("software") || lower.Contains("cursor") || lower.Contains("tools"))
        {
            answer = AssistantEngine.FromFacts("How much have I spent on software & tools?",
                $"Career/business spending recorded this month is {month.CareerBusiness.Formatted}.",
                []);
        }
        else if (biz != null && (lower.Contains("business") || lower.Contains("company") || lower.Contains("venture") || lower.Contains(biz.Name.ToLowerInvariant())))
        {
            answer = AssistantEngine.FromFacts($"How is {biz.Name} performing?",
                $"{biz.Name} revenue {biz.Revenue.Formatted}, expenses {biz.Expenses.Formatted}, net {biz.Net.Formatted}.",
                biz.Lines.Select(l => new ExplainLine(l.Category, l.Amount.Minor, owner.BaseCurrency, Provenance.Confirmed, null)).ToList());
        }
        else if (lower.Contains("following") || lower.Contains("on track") || lower.Contains("plan"))
        {
            answer = AssistantEngine.FromFacts("Am I following my financial plan?",
                open.Count == 0
                    ? "No open rule violations are recorded. Continue recording every transaction and reconciling accounts."
                    : $"There are {open.Count} open rule flags. First: {open[0].Message}",
                []);
        }
        else if (lower.Contains("increase") && lower.Contains("invest"))
        {
            answer = AssistantEngine.FromFacts("Can I increase my investment contribution?",
                "Only from unassigned money that has no other job. Do not take the increase from your emergency reserve or essential living expenses.",
                []);
        }
        else
        {
            answer = AssistantEngine.FromFacts(message,
                "I can answer from your ledger, budget envelopes, and confirmed balances. Ask about spendable cash, this month's spending, goals, or whether you are following your budget plan.",
                []);
        }

        return new AssistantResponseDto(answer.Question, answer.Answer,
            answer.Evidence.Select(MoneyMapping.Line).ToList(), answer.UsedEstimate, answer.MissingFacts);
    }

    public async Task<AiPaydayAllocationPlanDto> RecommendPaydayAllocationsAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var unassignedDto = await GetUnassignedCashAsync(ct);
        var unassignedMinor = unassignedDto.UnassignedCash.Minor ?? 0;
        var unassignedMajor = unassignedMinor > 0 ? unassignedMinor / 100m : 0m;
        var ccy = owner.BaseCurrency;
        var ccyCode = ccy.ToString().ToUpperInvariant();

        var envelopes = await db.Envelopes.Where(e => e.OwnerId == owner.Id && e.IsActive).ToListAsync(ct);
        if (envelopes.Count == 0 || unassignedMajor <= 0)
        {
            return new AiPaydayAllocationPlanDto(
                unassignedMajor,
                ccyCode,
                [],
                0,
                unassignedMajor <= 0
                    ? "All liquid cash is currently assigned. No unassigned funds to distribute."
                    : "No active envelopes found. Create envelopes before running allocation.");
        }

        // Try AI generation with gpt-6-luna
        if (llm.IsConfigured)
        {
            try
            {
                var envSummary = envelopes.Select(e => new { e.Id, e.Name, Class = e.Class.ToString(), e.Purpose, e.IsEssential });
                var system = """
                    You are Finance OS AI Co-Pilot, an elite zero-based budgeting advisor.
                    Rule of Zero-Based Budgeting: Give every dollar/currency unit a specific job until unassigned cash equals exactly zero.
                    Priority Order:
                    1. Committed bills, rent, and non-negotiables.
                    2. Essential living (groceries, utilities, transit).
                    3. Emergency reserve and sinking buffers.
                    4. Discretionary spending, dining, lifestyle.
                    You MUST return strict JSON matching this schema:
                    {
                      "recommendations": [
                        { "envelopeId": "guid-string", "envelopeName": "string", "recommendedAmount": number, "rationale": "short explanation" }
                      ],
                      "summaryRationale": "string summarizing distribution strategy"
                    }
                    The sum of recommendedAmount across all recommendations MUST EXACTLY equal the target amount. Never return unallocated remainder.
                    """;

                var user = $"Target unassigned cash to allocate: {unassignedMajor} {ccyCode}.\nAvailable envelopes:\n{JsonSerializer.Serialize(envSummary)}";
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
                            var envIdStr = item.GetProperty("envelopeId").GetString();
                            if (!Guid.TryParse(envIdStr, out var envId)) continue;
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
                                var first = recList[0];
                                recList[0] = first with { RecommendedAmount = Math.Max(0, first.RecommendedAmount + diff) };
                            }

                            return new AiPaydayAllocationPlanDto(unassignedMajor, ccyCode, recList, unassignedMajor, summary);
                        }
                    }
                }
            }
            catch
            {
                // Fall back to deterministic heuristic below
            }
        }

        // Deterministic Mathematical Allocator (Guaranteed Zero-Remainder Distribution)
        var recommendations = new List<AiEnvelopeRecommendation>();
        var committed = envelopes.Where(e => e.Class == EnvelopeClass.Committed || e.Class == EnvelopeClass.Housing || e.IsEssential).ToList();
        var spend = envelopes.Where(e => e.Class == EnvelopeClass.Spend).ToList();
        var savings = envelopes.Where(e => e.Class is EnvelopeClass.Savings or EnvelopeClass.Emergency or EnvelopeClass.Buffer or EnvelopeClass.Sinking).ToList();

        var poolCommitted = decimal.Round(unassignedMajor * 0.50m, 2, MidpointRounding.AwayFromZero);
        var poolSpend = decimal.Round(unassignedMajor * 0.30m, 2, MidpointRounding.AwayFromZero);
        var poolSavings = unassignedMajor - poolCommitted - poolSpend;

        void Distribute(List<Envelope> targetEnvs, decimal pool, string categoryName)
        {
            if (targetEnvs.Count == 0 || pool <= 0) return;
            var perEnv = decimal.Round(pool / targetEnvs.Count, 2, MidpointRounding.AwayFromZero);
            var running = 0m;
            for (var i = 0; i < targetEnvs.Count; i++)
            {
                var env = targetEnvs[i];
                var amt = (i == targetEnvs.Count - 1) ? pool - running : perEnv;
                running += amt;
                recommendations.Add(new AiEnvelopeRecommendation(
                    env.Id, env.Name, env.Class.ToString(), amt,
                    $"Allocated from {categoryName} pool (zero-based rule)."));
            }
        }

        Distribute(committed, poolCommitted, "Committed Bills & Essentials (50%)");
        Distribute(spend, poolSpend, "Everyday Living & Discretionary (30%)");
        Distribute(savings, poolSavings, "Savings, Buffer & Vault (20%)");

        if (recommendations.Count == 0)
        {
            var perEnv = decimal.Round(unassignedMajor / envelopes.Count, 2, MidpointRounding.AwayFromZero);
            var running = 0m;
            for (var i = 0; i < envelopes.Count; i++)
            {
                var env = envelopes[i];
                var amt = (i == envelopes.Count - 1) ? unassignedMajor - running : perEnv;
                running += amt;
                recommendations.Add(new AiEnvelopeRecommendation(env.Id, env.Name, env.Class.ToString(), amt, "Proportional allocation across available envelopes."));
            }
        }

        return new AiPaydayAllocationPlanDto(
            unassignedMajor,
            ccyCode,
            recommendations,
            recommendations.Sum(r => r.RecommendedAmount),
            "Deterministic zero-based allocation giving every dollar a job across committed bills (50%), living expenses (30%), and savings/reserves (20%).");
    }

    public async Task<NaturalLanguageParseResultDto> ParseNaturalLanguageEntryAsync(NaturalLanguageParseRequest request, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var accounts = await db.Accounts.Where(a => a.OwnerId == owner.Id && a.IsActive).ToListAsync(ct);
        var envelopes = await db.Envelopes.Where(e => e.OwnerId == owner.Id && e.IsActive).ToListAsync(ct);
        var categories = await db.Categories.Where(c => c.OwnerId == owner.Id).ToListAsync(ct);
        var refDate = request.ReferenceDate ?? MoneyMapping.Today();

        if (accounts.Count == 0)
        {
            return new NaturalLanguageParseResultDto(false, null, "None", null, null, "Please create at least one account before recording transactions.", ["No accounts exist."]);
        }

        // Try AI extraction with gpt-6-luna
        if (llm.IsConfigured && !string.IsNullOrWhiteSpace(request.Input))
        {
            try
            {
                var accList = accounts.Select(a => new { a.Id, a.Slug, a.Name, Currency = a.Currency.ToString() });
                var envList = envelopes.Select(e => new { e.Id, e.Slug, e.Name });
                var catList = categories.Select(c => new { c.Id, c.Slug, c.Name, c.IsBusiness, c.IsBetting });

                var system = $$"""
                    You are Finance OS AI Co-Pilot. Extract transaction details from user free-text into strict JSON.
                    Today's Date: {{refDate:yyyy-MM-dd}}.
                    User Base Currency: {{owner.BaseCurrency}}.
                    Valid Accounts: {{JsonSerializer.Serialize(accList)}}
                    Valid Envelopes: {{JsonSerializer.Serialize(envList)}}
                    Valid Categories: {{JsonSerializer.Serialize(catList)}}
                    Output JSON Schema:
                    {
                      "date": "YYYY-MM-DD",
                      "type": "Expense" | "Income" | "Transfer",
                      "amount": number,
                      "currency": "USD" | "EUR" | "GBP" | "NGN" | "USDT",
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
                        var dtStr = root.TryGetProperty("date", out var dtProp) ? dtProp.GetString() : null;
                        var date = DateOnly.TryParse(dtStr, out var d) ? d : refDate;
                        var typeStr = root.TryGetProperty("type", out var tProp) ? tProp.GetString() ?? "Expense" : "Expense";
                        var ccyStr = root.TryGetProperty("currency", out var cProp) ? cProp.GetString() ?? owner.BaseCurrency.ToString() : owner.BaseCurrency.ToString();

                        var accIdStr = root.TryGetProperty("accountId", out var aProp) ? aProp.GetString() : null;
                        var acc = (Guid.TryParse(accIdStr, out var aid) ? accounts.FirstOrDefault(a => a.Id == aid) : null) ?? accounts.FirstOrDefault(a => a.AllowsDailySpending) ?? accounts[0];

                        Guid? counterId = null;
                        if (root.TryGetProperty("counterpartyAccountId", out var cpProp) && Guid.TryParse(cpProp.GetString(), out var cpid))
                        {
                            counterId = accounts.FirstOrDefault(a => a.Id == cpid)?.Id;
                        }

                        Guid? envId = null;
                        if (root.TryGetProperty("envelopeId", out var eProp) && Guid.TryParse(eProp.GetString(), out var eid))
                        {
                            envId = envelopes.FirstOrDefault(e => e.Id == eid)?.Id;
                        }

                        Guid? catId = null;
                        if (root.TryGetProperty("categoryId", out var catProp) && Guid.TryParse(catProp.GetString(), out var cid))
                        {
                            catId = categories.FirstOrDefault(c => c.Id == cid)?.Id;
                        }

                        var merchant = root.TryGetProperty("merchant", out var mProp) ? mProp.GetString() : null;
                        var desc = root.TryGetProperty("description", out var descProp) ? descProp.GetString() ?? "Transaction" : "Transaction";
                        var isBiz = root.TryGetProperty("isBusiness", out var bProp) && bProp.GetBoolean();
                        var summary = root.TryGetProperty("summary", out var sProp) ? sProp.GetString() ?? $"Record {typeStr} of {amt} on {acc.Name}." : $"Record {typeStr} of {amt} on {acc.Name}.";

                        var proposed = new TransactionWriteRequest(
                            date, typeStr, acc.Id, counterId, amt, 0, ccyStr,
                            catId, envId, null, null, null, desc, merchant, null, null, isBiz, false);

                        return new NaturalLanguageParseResultDto(
                            true,
                            proposed,
                            acc.Name,
                            envelopes.FirstOrDefault(e => e.Id == envId)?.Name,
                            categories.FirstOrDefault(c => c.Id == catId)?.Name,
                            summary,
                            []);
                    }
                }
            }
            catch
            {
                // Fall back to built-in quick parser
            }
        }

        // Deterministic Fallback Parser via QuickEntryParser
        var hints = accounts.ToDictionary(a => a.Slug, a => a.Slug, StringComparer.OrdinalIgnoreCase);
        foreach (var a in accounts) hints.TryAdd(a.Name.ToLowerInvariant(), a.Slug);
        var parsed = QuickEntryParser.Parse(request.Input, refDate, hints);

        if (parsed.AmountMinor is null || parsed.AmountMinor <= 0)
        {
            return new NaturalLanguageParseResultDto(
                false, null, accounts[0].Name, null, null,
                "Could not extract transaction amount from your text. Please mention an amount (e.g. '$45.00' or '₦12,000').",
                ["Amount was not recognized."]);
        }

        var matchedAccount = (parsed.AccountHint is not null ? accounts.FirstOrDefault(a => a.Slug == parsed.AccountHint) : null)
                             ?? accounts.FirstOrDefault(a => a.AllowsDailySpending) ?? accounts[0];
        var matchedCounter = parsed.CounterpartyHint is not null ? accounts.FirstOrDefault(a => a.Slug == parsed.CounterpartyHint) : null;
        var matchedCat = parsed.CategoryHint is not null ? categories.FirstOrDefault(c => c.Slug == parsed.CategoryHint) : null;
        var matchedEnv = parsed.EnvelopeHint is not null ? envelopes.FirstOrDefault(e => e.Slug == parsed.EnvelopeHint) : matchedCat?.EnvelopeId is Guid ceid ? envelopes.FirstOrDefault(e => e.Id == ceid) : null;

        var amountMajor = parsed.AmountMinor.Value / 100m;
        var txType = parsed.Type?.ToString() ?? "Expense";

        var draftTx = new TransactionWriteRequest(
            parsed.Date, txType, matchedAccount.Id, matchedCounter?.Id,
            amountMajor, 0, matchedAccount.Currency.ToString(),
            matchedCat?.Id, matchedEnv?.Id, null, null, null,
            parsed.Description, null, null, string.Join(',', parsed.Tags), parsed.IsBusiness, false);

        return new NaturalLanguageParseResultDto(
            true,
            draftTx,
            matchedAccount.Name,
            matchedEnv?.Name,
            matchedCat?.Name,
            $"Staged {txType} of {Money.FromMajor(amountMajor, matchedAccount.Currency)} on {matchedAccount.Name}.",
            parsed.Questions);
    }

    public async Task<BurnVelocityRadarDto> GetBurnVelocityRadarAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var today = MoneyMapping.Today();
        var (start, end) = MoneyMapping.MonthBounds(today);
        var daysElapsed = Math.Max(1, today.Day);
        var totalDays = DateTime.DaysInMonth(today.Year, today.Month);
        var daysRemaining = Math.Max(0, totalDays - daysElapsed);

        var envelopes = await db.Envelopes.Where(e => e.OwnerId == owner.Id && e.IsActive).ToListAsync(ct);
        var txs = await db.Transactions
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= start && t.Date <= end && t.Type == TransactionType.Expense)
            .ToListAsync(ct);

        var assignments = await db.Assignments.Where(a => a.AsOf >= start && a.AsOf <= end).ToListAsync(ct);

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

            if (remainingMinor <= 0 && assignedMinor > 0)
            {
                status = "CriticalDepleted";
                message = $"Over budget by {Money.FromMajor(Math.Abs(remainingMinor) / 100m, owner.BaseCurrency)}. Rebalance from another envelope.";
                warningCount++;
            }
            else if (dailyBurnMinor > 0 && remainingMinor > 0)
            {
                var estDays = (int)(remainingMinor / dailyBurnMinor);
                daysToDepletion = estDays;
                if (estDays < daysRemaining)
                {
                    status = "Warning";
                    message = $"Spending pace will exhaust this envelope in ~{estDays} days ({daysRemaining - estDays} days before next payday).";
                    warningCount++;
                }
                else
                {
                    status = "OnTrack";
                    message = $"Pacing safely. At current rate, envelope will sustain for {estDays} days.";
                }
            }
            else
            {
                status = "OnTrack";
                message = "Pacing safely with minimal activity recorded this cycle.";
            }

            radarItems.Add(new EnvelopeBurnRadarItem(
                env.Id,
                env.Name,
                env.Class.ToString(),
                MoneyDto.Of(assignedMinor, owner.BaseCurrency, Provenance.Confirmed),
                MoneyDto.Of(spentMinor, owner.BaseCurrency, Provenance.Confirmed),
                MoneyDto.Of(remainingMinor, owner.BaseCurrency, Provenance.Confirmed),
                dailyBurnMajor,
                daysRemaining,
                daysToDepletion,
                status,
                message));
        }

        var assessment = warningCount == 0
            ? "✨ All envelopes are burning sustainably within their allocated monthly pace."
            : $"⚠️ {warningCount} envelope{(warningCount > 1 ? "s are" : " is")} burning faster than month-end trajectory. Check recommendations.";

        return new BurnVelocityRadarDto(daysElapsed, totalDays, radarItems, assessment);
    }

    public async Task<HouseholdWorkspaceDto> GetHouseholdWorkspaceAsync(CancellationToken ct)
    {
        var user = await GetOwnerAsync(ct) ?? throw new DomainException("Sign in required.");
        HouseholdWorkspace? ws = null;
        if (user.ActiveWorkspaceId is { } wsId)
        {
            ws = await db.HouseholdWorkspaces.Include(w => w.Members).SingleOrDefaultAsync(w => w.Id == wsId, ct);
        }

        if (ws is null)
        {
            ws = await db.HouseholdWorkspaces.Include(w => w.Members).FirstOrDefaultAsync(w => w.PrimaryOwnerId == user.Id, ct);
            if (ws is null)
            {
                var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
                var newWsId = Guid.NewGuid();
                ws = new HouseholdWorkspace
                {
                    Id = newWsId,
                    PrimaryOwnerId = user.Id,
                    Name = $"{user.DisplayName}'s Household",
                    InviteToken = token,
                    InviteExpiresAtUtc = DateTime.UtcNow.AddDays(7)
                };
                db.HouseholdWorkspaces.Add(ws);
                var initialMember = new HouseholdMember
                {
                    WorkspaceId = newWsId,
                    UserId = user.Id,
                    Role = "Owner",
                    JoinedAtUtc = DateTime.UtcNow
                };
                db.HouseholdMembers.Add(initialMember);
                user.ActiveWorkspaceId = ws.Id;
                await db.SaveChangesAsync(ct);
            }
            else
            {
                user.ActiveWorkspaceId = ws.Id;
                await db.SaveChangesAsync(ct);
            }
        }

        var memberUserIds = ws.Members.Select(m => m.UserId).Distinct().ToList();
        var memberUsers = await db.Owners.Where(o => memberUserIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, ct);

        var memberDtos = ws.Members.Select(m =>
        {
            var u = memberUsers.GetValueOrDefault(m.UserId);
            return new HouseholdMemberDto(
                m.UserId,
                u?.DisplayName ?? "Member",
                u?.Email ?? "",
                m.Role,
                m.JoinedAtUtc);
        }).ToList();

        var primary = await db.Owners.SingleOrDefaultAsync(o => o.Id == ws.PrimaryOwnerId, ct) ?? user;
        var myRole = ws.PrimaryOwnerId == user.Id ? "Owner" : (ws.Members.FirstOrDefault(m => m.UserId == user.Id)?.Role ?? "Member");

        return new HouseholdWorkspaceDto(
            ws.Id,
            ws.Name,
            primary.BaseCurrency.ToString().ToUpperInvariant(),
            myRole,
            memberDtos,
            ws.InviteToken);
    }

    public async Task<HouseholdInviteResultDto> CreateHouseholdInviteAsync(string? role, CancellationToken ct)
    {
        var user = await GetOwnerAsync(ct) ?? throw new DomainException("Sign in required.");
        var wsDto = await GetHouseholdWorkspaceAsync(ct);
        var ws = await db.HouseholdWorkspaces.SingleAsync(w => w.Id == wsDto.Id, ct);

        if (ws.PrimaryOwnerId != user.Id)
        {
            throw new DomainException("Only the household owner can generate invite links.");
        }

        ws.InviteToken = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        ws.InviteExpiresAtUtc = DateTime.UtcNow.AddDays(7);
        await db.SaveChangesAsync(ct);

        return new HouseholdInviteResultDto(
            ws.InviteToken,
            $"/join?token={ws.InviteToken}",
            ws.InviteExpiresAtUtc.Value);
    }

    public async Task<HouseholdJoinResultDto> JoinHouseholdAsync(HouseholdJoinRequest request, CancellationToken ct)
    {
        var user = await GetOwnerAsync(ct) ?? throw new DomainException("Sign in required.");
        if (string.IsNullOrWhiteSpace(request.Token))
        {
            throw new DomainException("Invite token is required.");
        }

        var token = request.Token.Trim().ToLowerInvariant();
        var ws = await db.HouseholdWorkspaces.Include(w => w.Members).SingleOrDefaultAsync(w => w.InviteToken == token, ct);
        if (ws is null || (ws.InviteExpiresAtUtc.HasValue && ws.InviteExpiresAtUtc.Value < DateTime.UtcNow))
        {
            throw new DomainException("This invite link is invalid or has expired.");
        }

        if (ws.PrimaryOwnerId == user.Id)
        {
            return new HouseholdJoinResultDto(true, "You are already the primary owner of this household.");
        }

        if (!ws.Members.Any(m => m.UserId == user.Id))
        {
            var partnerMember = new HouseholdMember
            {
                WorkspaceId = ws.Id,
                UserId = user.Id,
                Role = "Partner",
                JoinedAtUtc = DateTime.UtcNow
            };
            db.HouseholdMembers.Add(partnerMember);
        }

        user.ActiveWorkspaceId = ws.Id;
        await db.SaveChangesAsync(ct);
        await AuditAsync(ws.PrimaryOwnerId, "join", "HouseholdWorkspace", ws.Id, $"{user.DisplayName} ({user.Email}) joined the household.", ct);

        return new HouseholdJoinResultDto(true, $"Successfully joined {ws.Name}! Joint ledger transparency is now active.");
    }

    public async Task<bool> RemoveHouseholdMemberAsync(Guid targetUserId, CancellationToken ct)
    {
        var user = await GetOwnerAsync(ct) ?? throw new DomainException("Sign in required.");
        if (user.ActiveWorkspaceId is not { } wsId)
        {
            throw new DomainException("You are not part of any household workspace.");
        }

        var ws = await db.HouseholdWorkspaces.Include(w => w.Members).SingleOrDefaultAsync(w => w.Id == wsId, ct);
        if (ws is null)
        {
            throw new DomainException("Household workspace not found.");
        }

        if (ws.PrimaryOwnerId != user.Id && user.Id != targetUserId)
        {
            throw new DomainException("Only the household owner can remove members.");
        }

        if (targetUserId == ws.PrimaryOwnerId)
        {
            throw new DomainException("The household primary owner cannot be removed.");
        }

        var member = ws.Members.FirstOrDefault(m => m.UserId == targetUserId);
        if (member is not null)
        {
            ws.Members.Remove(member);
            db.HouseholdMembers.Remove(member);
        }

        var targetOwner = await db.Owners.SingleOrDefaultAsync(o => o.Id == targetUserId, ct);
        if (targetOwner is not null)
        {
            targetOwner.ActiveWorkspaceId = null;
        }

        await db.SaveChangesAsync(ct);
        await AuditAsync(ws.PrimaryOwnerId, "leave", "HouseholdWorkspace", ws.Id, $"Member {targetUserId} left or was removed from the household.", ct);
        return true;
    }

    public async Task<CashFlowForecastDto> GetCashFlowForecastAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var today = MoneyMapping.Today();
        var ccy = owner.BaseCurrency;

        // 1. Current liquid cash
        var accounts = await db.Accounts.Where(a => a.OwnerId == owner.Id && a.IsActive).ToListAsync(ct);
        var liquidAccounts = accounts.Where(a => a.Role != AccountRole.InvestmentBroker).ToList();
        var liquidMetrics = await LoadAccountMetricsBatchAsync(liquidAccounts, ct);
        var liquidCashMinor = 0L;
        foreach (var acc in liquidAccounts)
        {
            var bal = liquidMetrics[acc.Id].EffectiveBalance;
            if (bal.Minor.HasValue && bal.Minor.Value > 0)
            {
                liquidCashMinor += bal.Minor.Value;
            }
        }

        // 2. Trailing 30-day burn & income
        var monthAgo = today.AddDays(-30);
        var trailingExpenses = await db.Transactions
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= monthAgo && t.Date <= today && t.Type == TransactionType.Expense)
            .SumAsync(t => (long?)t.AmountMinor, ct) ?? 0L;

        var trailingIncome = await db.Transactions
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= monthAgo && t.Date <= today && t.Type == TransactionType.Income)
            .SumAsync(t => (long?)t.AmountMinor, ct) ?? 0L;

        var envelopeMonthlySum = await db.Envelopes
            .Where(e => e.OwnerId == owner.Id && e.IsActive)
            .CountAsync(ct) * 250_00m;
        var monthlyBurnMinor = trailingExpenses > 0 ? trailingExpenses : (long)(envelopeMonthlySum * 100m);
        if (monthlyBurnMinor <= 0) monthlyBurnMinor = 1_000_00L;

        var dailyBaselineBurn = monthlyBurnMinor / 30m;

        // 3. Commitments (Subscriptions, Liabilities payments)
        var subscriptions = await db.Subscriptions.Where(s => s.OwnerId == owner.Id && s.IsActive).ToListAsync(ct);
        var liabilities = await db.Liabilities.Where(l => l.OwnerId == owner.Id && l.BalanceMinor > 0).ToListAsync(ct);

        var commitments = new List<ForecastCommitmentItem>();
        var timeline = new List<DayForecastPoint>();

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
            var dayInflows = 0m;
            var dayOutflows = dailyBaselineBurn;

            // Inflow: Salary/Income simulation
            if (date.Day == 27 && trailingIncome > 0)
            {
                dayInflows += trailingIncome;
                if (offset <= 30)
                {
                    commitments.Add(new ForecastCommitmentItem(date, "Scheduled Monthly Income", "Income", MoneyDto.Of((long)trailingIncome, ccy, Provenance.Confirmed), "Income"));
                }
            }

            // Outflow: Subscriptions due
            foreach (var sub in subscriptions)
            {
                if (sub.NextBillingDate.Day == date.Day)
                {
                    var amt = sub.AmountMinor;
                    dayOutflows += amt;
                    if (offset <= 30)
                    {
                        commitments.Add(new ForecastCommitmentItem(date, sub.Name, "Subscription", MoneyDto.Of(amt, ccy, Provenance.Confirmed), "Committed"));
                    }
                }
            }

            // Outflow: Debt payments due
            foreach (var liab in liabilities)
            {
                var dueDay = liab.DueDate.HasValue ? liab.DueDate.Value.Day : 15;
                if (dueDay == date.Day && liab.MonthlyPaymentMinor > 0)
                {
                    var amt = liab.MonthlyPaymentMinor;
                    dayOutflows += amt;
                    if (offset <= 30)
                    {
                        commitments.Add(new ForecastCommitmentItem(date, $"{liab.Name} payment", "Debt", MoneyDto.Of(amt, ccy, Provenance.Confirmed), "Debt"));
                    }
                }
            }

            runningInflows += dayInflows;
            runningOutflows += dayOutflows;
            runningBalance += (dayInflows - dayOutflows);

            if (runningBalance < lowestDip)
            {
                lowestDip = runningBalance;
                lowestDipDate = date;
            }

            var pt = new DayForecastPoint(
                offset,
                date,
                MoneyDto.Of((long)runningBalance, ccy, Provenance.Confirmed),
                MoneyDto.Of((long)runningInflows, ccy, Provenance.Confirmed),
                MoneyDto.Of((long)runningOutflows, ccy, Provenance.Confirmed));

            timeline.Add(pt);

            if (offset == 30) point30 = pt;
            if (offset == 60) point60 = pt;
            if (offset == 90) point90 = pt;
        }

        // 4. Runway calculation
        int? runwayDays = null;
        decimal? runwayMonths = null;
        string runwayStatus;

        var netMonthlyBurn = monthlyBurnMinor - trailingIncome;
        if (netMonthlyBurn <= 0)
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
        if (runwayStatus == "Infinite")
        {
            insights.Add("Cash flow is net positive: your monthly inflows comfortably exceed trailing monthly expenditure.");
        }
        else
        {
            insights.Add($"Liquid runway is approximately {runwayMonths:F1} months ({runwayDays} days) at your trailing burn pace.");
        }

        if (lowestDip < 0)
        {
            insights.Add($"⚠️ Warning: Without additional inflows, cash is projected to dip negative on {lowestDipDate:MMM d, yyyy}.");
        }
        else
        {
            insights.Add($"Lowest projected cash point over the next 90 days is {Money.FromMajor(lowestDip / 100m, ccy).Format()} on {lowestDipDate:MMM d, yyyy}.");
        }

        return new CashFlowForecastDto(
            MoneyDto.Of(liquidCashMinor, ccy, Provenance.Confirmed),
            MoneyDto.Of(monthlyBurnMinor, ccy, Provenance.Confirmed),
            runwayDays,
            runwayMonths,
            runwayStatus,
            point30,
            point60,
            point90,
            MoneyDto.Of((long)lowestDip, ccy, Provenance.Confirmed),
            lowestDipDate,
            timeline,
            commitments,
            insights);
    }

    public async Task<DebtPayoffSimulationDto> SimulateDebtPayoffAsync(decimal extraMonthly, CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var ccy = owner.BaseCurrency;
        var liabilities = await db.Liabilities.Where(l => l.OwnerId == owner.Id && l.BalanceMinor > 0).ToListAsync(ct);

        var totalDebtMinor = liabilities.Sum(l => l.BalanceMinor);
        var baselineMonthlyMinor = liabilities.Sum(l => l.MonthlyPaymentMinor > 0 ? l.MonthlyPaymentMinor : (long)(l.BalanceMinor * 0.03m));
        var extraMinor = (long)(Math.Max(0, extraMonthly) * 100m);
        var totalMonthlyPoolMinor = baselineMonthlyMinor + extraMinor;

        if (liabilities.Count == 0 || totalDebtMinor <= 0)
        {
            var empty = new DebtStrategyResultDto("None", 0, MoneyMapping.Today(), MoneyDto.Of(0, ccy, Provenance.Confirmed), MoneyDto.Of(0, ccy, Provenance.Confirmed), []);
            return new DebtPayoffSimulationDto(
                MoneyDto.Of(0, ccy, Provenance.Confirmed),
                MoneyDto.Of(0, ccy, Provenance.Confirmed),
                MoneyDto.Of(extraMinor, ccy, Provenance.Confirmed),
                MoneyDto.Of(extraMinor, ccy, Provenance.Confirmed),
                empty,
                empty,
                MoneyDto.Of(0, ccy, Provenance.Confirmed),
                0,
                "You have no outstanding debts! Your net worth is 100% debt-free.");
        }

        DebtStrategyResultDto RunStrategy(string name, List<Liability> orderedDebts)
        {
            var debts = orderedDebts.Select(d => new
            {
                d.Id,
                d.Name,
                d.Lender,
                d.InterestRatePercent,
                Balance = (decimal)d.BalanceMinor,
                MinPay = (decimal)(d.MonthlyPaymentMinor > 0 ? d.MonthlyPaymentMinor : (long)(d.BalanceMinor * 0.03m)),
                TotalInterest = 0m,
                EliminatedMonth = 0
            }).ToList();

            var currentPool = (decimal)totalMonthlyPoolMinor;
            var month = 0;
            var maxMonths = 360;
            var today = MoneyMapping.Today();

            while (debts.Any(d => d.Balance > 0) && month < maxMonths)
            {
                month++;
                for (var i = 0; i < debts.Count; i++)
                {
                    var d = debts[i];
                    if (d.Balance <= 0) continue;
                    var monthlyRate = (decimal)d.InterestRatePercent / 100m / 12m;
                    var interest = Math.Round(d.Balance * monthlyRate, 2);
                    debts[i] = d with { Balance = d.Balance + interest, TotalInterest = d.TotalInterest + interest };
                }

                var unallocatedThisMonth = currentPool;
                for (var i = 0; i < debts.Count; i++)
                {
                    var d = debts[i];
                    if (d.Balance <= 0) continue;
                    var pay = Math.Min(d.Balance, d.MinPay);
                    debts[i] = d with { Balance = d.Balance - pay };
                    unallocatedThisMonth -= pay;
                }

                for (var i = 0; i < debts.Count; i++)
                {
                    var d = debts[i];
                    if (d.Balance <= 0) continue;
                    var extra = Math.Min(d.Balance, unallocatedThisMonth);
                    debts[i] = d with { Balance = d.Balance - extra };
                    unallocatedThisMonth -= extra;
                    if (debts[i].Balance <= 0 && debts[i].EliminatedMonth == 0)
                    {
                        debts[i] = debts[i] with { EliminatedMonth = month };
                    }
                    if (unallocatedThisMonth <= 0) break;
                }
            }

            var steps = debts.Select(d => new DebtPayoffStepDto(
                d.Id,
                d.Name,
                d.Lender,
                MoneyDto.Of((long)orderedDebts.First(o => o.Id == d.Id).BalanceMinor, ccy, Provenance.Confirmed),
                (decimal)d.InterestRatePercent,
                d.EliminatedMonth > 0 ? d.EliminatedMonth : month,
                today.AddMonths(d.EliminatedMonth > 0 ? d.EliminatedMonth : month),
                MoneyDto.Of((long)d.TotalInterest, ccy, Provenance.Confirmed)
            )).ToList();

            var totalInterestPaid = (long)debts.Sum(d => d.TotalInterest);
            return new DebtStrategyResultDto(
                name,
                month,
                today.AddMonths(month),
                MoneyDto.Of(totalInterestPaid, ccy, Provenance.Confirmed),
                MoneyDto.Of((long)currentPool, ccy, Provenance.Confirmed),
                steps);
        }

        var snowballOrder = liabilities.OrderBy(l => l.BalanceMinor).ToList();
        var snowballResult = RunStrategy("Snowball", snowballOrder);

        var avalancheOrder = liabilities.OrderByDescending(l => l.InterestRatePercent).ToList();
        var avalancheResult = RunStrategy("Avalanche", avalancheOrder);

        var interestSavedMinor = Math.Max(0, (snowballResult.TotalInterestPaid.Minor ?? 0) - (avalancheResult.TotalInterestPaid.Minor ?? 0));
        var monthsDiff = snowballResult.TotalMonthsToDebtFree - avalancheResult.TotalMonthsToDebtFree;

        var rec = interestSavedMinor > 0
            ? $"The Avalanche method saves {Money.FromMajor(interestSavedMinor / 100m, ccy).Format()} in interest{(monthsDiff > 0 ? $" and finishes {monthsDiff} month(s) sooner" : "")}. If you prioritize psychological momentum, Snowball eliminates your smallest balance first."
            : "Both strategies yield similar interest costs. The Snowball method is recommended for faster behavioral wins.";

        return new DebtPayoffSimulationDto(
            MoneyDto.Of(totalDebtMinor, ccy, Provenance.Confirmed),
            MoneyDto.Of(baselineMonthlyMinor, ccy, Provenance.Confirmed),
            MoneyDto.Of(extraMinor, ccy, Provenance.Confirmed),
            MoneyDto.Of(totalMonthlyPoolMinor, ccy, Provenance.Confirmed),
            snowballResult,
            avalancheResult,
            MoneyDto.Of(interestSavedMinor, ccy, Provenance.Confirmed),
            monthsDiff,
            rec);
    }

    public async Task<TaxReserveStatusDto> GetTaxReserveStatusAsync(CancellationToken ct)
    {
        var owner = await RequireOwner(ct);
        var ccy = owner.BaseCurrency;
        var today = MoneyMapping.Today();
        var yearStart = new DateOnly(today.Year, 1, 1);

        var grossRevenueMinor = await db.Transactions
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= yearStart && (t.Type == TransactionType.BusinessRevenue || t.IsBusiness))
            .SumAsync(t => (long?)t.AmountMinor, ct) ?? 0L;

        var targetPercent = 30.0m;
        var targetRequiredMinor = (long)(grossRevenueMinor * (targetPercent / 100m));

        var taxEnvelopes = await db.Envelopes
            .Where(e => e.OwnerId == owner.Id && e.IsActive && (e.Slug.Contains("tax") || e.Name.ToLower().Contains("tax")))
            .ToListAsync(ct);

        var taxEnvIds = taxEnvelopes.Select(e => e.Id).ToList();
        var taxAssignedMinor = await db.Assignments
            .Where(a => taxEnvIds.Contains(a.EnvelopeId))
            .SumAsync(a => (long?)a.AmountMinor, ct) ?? 0L;
        var taxSpentMinor = await db.Transactions
            .Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.EnvelopeId.HasValue && taxEnvIds.Contains(t.EnvelopeId.Value))
            .SumAsync(t => (long?)t.AmountMinor, ct) ?? 0L;
        var taxVaultMinor = Math.Max(0L, taxAssignedMinor - taxSpentMinor);

        var diffMinor = taxVaultMinor - targetRequiredMinor;
        var isAdequate = diffMinor >= 0;

        DateOnly nextDeadline;
        if (today < new DateOnly(today.Year, 4, 15)) nextDeadline = new DateOnly(today.Year, 4, 15);
        else if (today < new DateOnly(today.Year, 6, 15)) nextDeadline = new DateOnly(today.Year, 6, 15);
        else if (today < new DateOnly(today.Year, 9, 15)) nextDeadline = new DateOnly(today.Year, 9, 15);
        else if (today < new DateOnly(today.Year, 12, 31)) nextDeadline = new DateOnly(today.Year + 1, 1, 15);
        else nextDeadline = new DateOnly(today.Year, 4, 15);

        var daysUntil = nextDeadline.DayNumber - today.DayNumber;

        var guidance = isAdequate
            ? $"Tax Reserve Vault is fully funded with a {Money.FromMajor(diffMinor / 100m, ccy).Format()} surplus ahead of the {nextDeadline:MMM d} deadline."
            : $"Tax Reserve is underfunded by {Money.FromMajor(Math.Abs(diffMinor) / 100m, ccy).Format()}. Transfer funds into your Tax Reserve envelope before {nextDeadline:MMM d} ({daysUntil} days remaining).";

        return new TaxReserveStatusDto(
            MoneyDto.Of(grossRevenueMinor, ccy, Provenance.Confirmed),
            targetPercent,
            MoneyDto.Of(targetRequiredMinor, ccy, Provenance.Confirmed),
            MoneyDto.Of(taxVaultMinor, ccy, Provenance.Confirmed),
            MoneyDto.Of(diffMinor, ccy, Provenance.Confirmed),
            isAdequate,
            nextDeadline,
            daysUntil,
            guidance);
    }

    private async Task<List<ActionDto>> GenerateActionsAsync(Owner owner, DateOnly today, CancellationToken ct)
    {
        var existing = await db.Actions.Where(a => a.OwnerId == owner.Id && a.ForDate == today).ToListAsync(ct);
        if (existing.Count == 0)
        {
            var generated = new List<FinancialAction>();
            var (start, _) = MoneyMapping.MonthBounds(today);
            var accounts = await db.Accounts.Where(a => a.OwnerId == owner.Id && a.IsActive).ToListAsync(ct);
            int sort = 1;

            // 1. Reconciliation action for any account that needs reconciliation
            var actionMetrics = await LoadAccountMetricsBatchAsync(accounts, ct);
            foreach (var acc in accounts)
            {
                var recon = actionMetrics[acc.Id].Reconciliation;
                if (recon.Status != ReconciliationStatus.Reconciled)
                {
                    generated.Add(A(owner.Id, today, sort++, $"Reconcile {acc.Name}", recon.Sentence));
                    break;
                }
            }

            // 2. Spending allowance check
            var dailyAcc = accounts.FirstOrDefault(a => a.AllowsDailySpending || a.Role == AccountRole.DailySpending || a.MonthlyAllowanceMinor > 0);
            if (dailyAcc != null)
            {
                var allowance = dailyAcc.MonthlyAllowanceMinor ?? owner.OpayMonthlyAllowanceMinor;
                var spend = await db.Transactions.Where(t => t.OwnerId == owner.Id && !t.IsVoided && t.Date >= start && t.AccountId == dailyAcc.Id && t.Type == TransactionType.Expense).SumAsync(t => t.AmountMinor, ct);
                if (allowance is long cap && spend > cap)
                {
                    generated.Add(A(owner.Id, today, sort++, $"Review {dailyAcc.Name} spending", $"{dailyAcc.Name} spending ({Money.FromMajor(spend / 100m, owner.BaseCurrency)}) has exceeded your {Money.FromMajor(cap / 100m, owner.BaseCurrency)} allowance."));
                }
            }

            // 3. Payday allocation if an active plan exists
            var plan = await db.AllocationPlans.Include(p => p.Lines).FirstOrDefaultAsync(p => p.OwnerId == owner.Id && p.IsActive, ct);
            if (plan != null && today.Day >= 25)
            {
                generated.Add(A(owner.Id, today, sort++, $"Review {plan.Name} Plan", $"Assign incoming cash across your {plan.Lines.Count} envelope targets."));
            }

            // 4. Default actionable prompt if nothing generated
            if (generated.Count == 0)
            {
                generated.Add(A(owner.Id, today, 1, "Review Daily Spend & Envelopes", "Record transactions and verify account balances to keep your financial plan on track."));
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

    private static FinancialAction A(Guid ownerId, DateOnly day, int order, string title, string detail) =>
        new() { OwnerId = ownerId, ForDate = day, SortOrder = order, Title = title, Detail = detail };

    private async Task<Owner> RequireOwner(CancellationToken ct)
    {
        var user = await GetOwnerAsync(ct) ?? throw new DomainException("Create the owner first.");
        if (user.ActiveWorkspaceId is { } wsId)
        {
            var ws = await db.HouseholdWorkspaces.SingleOrDefaultAsync(w => w.Id == wsId, ct);
            if (ws is not null && ws.PrimaryOwnerId != user.Id)
            {
                var primary = await db.Owners.SingleOrDefaultAsync(o => o.Id == ws.PrimaryOwnerId, ct);
                if (primary is not null) return primary;
            }
        }
        return user;
    }

    private async Task AuditAsync(Guid ownerId, string action, string entity, Guid? id, string details, CancellationToken ct)
    {
        var actor = currentUser?.DisplayName ?? "owner";
        db.AuditLogs.Add(new AuditLog { OwnerId = ownerId, Actor = actor, Action = action, Entity = entity, EntityId = id, Details = details });
        await Task.CompletedTask;
    }

    private sealed record SnapshotRow(Guid AccountId, long AmountMinor, DateOnly AsOf, DateTime RecordedAtUtc, Provenance Provenance, string Source);
    private sealed record TxMovementRow(Guid AccountId, Guid? CounterpartyAccountId, TransactionType Type, long AmountMinor, long FeeMinor, bool IsTransfer, DateOnly Date, DateTime CreatedAtUtc);
    private sealed record AccountLedgerMetrics(MoneyDto EffectiveBalance, ReconciliationResult Reconciliation, SnapshotRow? LatestSnapshot);

    private static MoneyDto ComputeEffectiveBalance(FinancialAccount account, SnapshotRow? latestSnapshot, IReadOnlyList<TxMovementRow> accountTxs)
    {
        if (latestSnapshot is null)
        {
            return MoneyDto.Unknown($"Enter the current {account.Name} balance.", account.Currency);
        }

        var baselineMinor = latestSnapshot.AmountMinor;
        var provenance = latestSnapshot.Provenance;
        var asOf = latestSnapshot.AsOf;

        long netMovementMinor = 0;
        int adjustedCount = 0;
        foreach (var tx in accountTxs)
        {
            if (!(tx.Date > latestSnapshot.AsOf || (tx.Date == latestSnapshot.AsOf && tx.CreatedAtUtc > latestSnapshot.RecordedAtUtc)))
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

        var effectiveMinor = baselineMinor + netMovementMinor;
        string? note = adjustedCount > 0
            ? $"Adjusted by {adjustedCount} transaction(s) since {latestSnapshot.AsOf:yyyy-MM-dd} snapshot."
            : null;

        return MoneyDto.Of(effectiveMinor, account.Currency, provenance, asOf > MoneyMapping.Today() ? asOf : MoneyMapping.Today(), note);
    }

    private static ReconciliationResult ComputeReconciliation(FinancialAccount account, SnapshotRow? opening, SnapshotRow? actual, IReadOnlyList<TxMovementRow> accountTxs)
    {
        long inflows = 0, outflows = 0, fees = 0, adjustments = 0;
        foreach (var tx in accountTxs)
        {
            var directedAtThis = tx.AccountId == account.Id;
            if (tx.Type == TransactionType.Adjustment && directedAtThis) { adjustments += tx.AmountMinor; continue; }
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

        return ReconciliationCalculator.Calculate(account.Id, account.Name, opening?.AmountMinor, inflows, outflows, fees, adjustments,
            actual?.AmountMinor, actual?.AsOf, actual?.Provenance);
    }

    private async Task<Dictionary<Guid, AccountLedgerMetrics>> LoadAccountMetricsBatchAsync(IReadOnlyList<FinancialAccount> accounts, CancellationToken ct)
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
        var latestByAccount = new Dictionary<Guid, SnapshotRow>();
        foreach (var s in snapshots)
        {
            if (s.Source == "opening")
            {
                if (!openingByAccount.TryGetValue(s.AccountId, out var existing) || s.AsOf > existing.AsOf)
                {
                    openingByAccount[s.AccountId] = s;
                }
            }
            else
            {
                if (!latestByAccount.TryGetValue(s.AccountId, out var existing) ||
                    s.AsOf > existing.AsOf ||
                    (s.AsOf == existing.AsOf && s.RecordedAtUtc > existing.RecordedAtUtc))
                {
                    latestByAccount[s.AccountId] = s;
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
            latestByAccount.TryGetValue(account.Id, out var latest);
            var accTxs = txsByAccount[account.Id];
            var effective = ComputeEffectiveBalance(account, latest, accTxs);
            var recon = ComputeReconciliation(account, opening, latest, accTxs);
            result[account.Id] = new AccountLedgerMetrics(effective, recon, latest);
        }

        return result;
    }

    public async Task<MoneyDto> GetEffectiveAccountBalanceAsync(FinancialAccount account, CancellationToken ct)
    {
        var latestSnapshot = await db.BalanceSnapshots.AsNoTracking()
            .Where(s => s.AccountId == account.Id && s.Source != "opening")
            .OrderByDescending(s => s.AsOf)
            .ThenByDescending(s => s.RecordedAtUtc)
            .Select(s => new SnapshotRow(s.AccountId, s.AmountMinor, s.AsOf, s.RecordedAtUtc, s.Provenance, s.Source))
            .FirstOrDefaultAsync(ct);

        if (latestSnapshot is null)
        {
            return MoneyDto.Unknown($"Enter the current {account.Name} balance.", account.Currency);
        }

        var txs = await db.Transactions.AsNoTracking()
            .Where(t => !t.IsVoided && (t.AccountId == account.Id || t.CounterpartyAccountId == account.Id))
            .Where(t => t.Date > latestSnapshot.AsOf ||
                (t.Date == latestSnapshot.AsOf && t.CreatedAtUtc > latestSnapshot.RecordedAtUtc))
            .Select(t => new TxMovementRow(t.AccountId, t.CounterpartyAccountId, t.Type, t.AmountMinor, t.FeeMinor, t.IsTransfer, t.Date, t.CreatedAtUtc))
            .ToListAsync(ct);

        return ComputeEffectiveBalance(account, latestSnapshot, txs);
    }

    private async Task<BalanceSnapshot?> LatestSnapshotAsync(Guid accountId, CancellationToken ct) =>
        await db.BalanceSnapshots.AsNoTracking()
            .Where(s => s.AccountId == accountId && s.Source != "opening")
            .OrderByDescending(s => s.AsOf)
            .ThenByDescending(s => s.RecordedAtUtc)
            .FirstOrDefaultAsync(ct);

    private async Task<ReconciliationResult> ReconcileAsync(FinancialAccount account, CancellationToken ct)
    {
        var batch = await LoadAccountMetricsBatchAsync([account], ct);
        return batch[account.Id].Reconciliation;
    }

    private static (AccountHealth Health, string Sentence) EvaluateHealth(
        Owner owner, FinancialAccount account, ReconciliationResult recon, MoneyDto effective, long spentThisMonth, long dueNext7Days)
    {
        if (effective.Minor is null)
        {
            return (AccountHealth.Unknown, $"{account.Name} balance is UNKNOWN. Enter the current figure before a health colour is shown.");
        }

        if (recon.Status == ReconciliationStatus.Unreconciled)
        {
            return (AccountHealth.Attention, recon.Sentence);
        }

        var allowance = account.MonthlyAllowanceMinor ?? (account.Slug == "opay" ? owner.OpayMonthlyAllowanceMinor : null);
        if (allowance is long monthlyCap && monthlyCap > 0 && spentThisMonth > monthlyCap)
        {
            var pct = (spentThisMonth - monthlyCap) * 100m / monthlyCap;
            return (AccountHealth.Watch, $"{account.Name} spending is {pct:0.#}% above the chosen allowance.");
        }

        if (dueNext7Days > 0 && effective.Minor < dueNext7Days)
        {
            return (AccountHealth.Watch, $"{account.Name} needs funding for {Money.FromMajor(dueNext7Days / 100m, account.Currency)} due in the next 7 days.");
        }

        if (account.CreditLimitMinor is long limit && limit > 0)
        {
            if (effective.Minor < -limit)
            {
                return (AccountHealth.Watch, $"{account.Name} balance exceeds the credit limit of {Money.FromMajor(limit / 100m, account.Currency)}.");
            }
        }

        if (effective.ProvenanceLabel != "confirmed")
        {
            return (AccountHealth.Unknown, $"{account.Name} still uses a {effective.ProvenanceLabel} figure from {effective.AsOf:yyyy-MM-dd}. Confirm the current balance.");
        }

        return (AccountHealth.Healthy, $"{account.Name} has a confirmed balance and no open reconciliation difference.");
    }

    private async Task<ExplainDto> BuildNetWorthAsync(Owner owner, CancellationToken ct)
    {
        var holdings = await db.Holdings.Where(h => h.OwnerId == owner.Id).ToListAsync(ct);
        var cashAccounts = await db.Accounts.Where(a => a.OwnerId == owner.Id && a.IncludeInNetWorth &&
            (a.Role == AccountRole.Clearing || a.Role == AccountRole.StrategicBuffer || a.Role == AccountRole.DailySpending || a.Role == AccountRole.CashOnHand || a.Role == AccountRole.BusinessCard))
            .ToListAsync(ct);
        var cashMetrics = await LoadAccountMetricsBatchAsync(cashAccounts, ct);
        var items = new List<(string, long, Currency, Provenance, bool, bool, bool)>();
        foreach (var account in cashAccounts)
        {
            var effective = cashMetrics[account.Id].EffectiveBalance;
            if (effective.Minor is null)
            {
                items.Add((account.Name, 0, account.Currency, Provenance.Unknown, true, false, false));
                continue;
            }

            var prov = Enum.TryParse<Provenance>(effective.Provenance, true, out var p) ? p : Provenance.Confirmed;
            items.Add((account.Name, effective.Minor.Value, account.Currency, prov, true, false, false));
        }

        foreach (var holding in holdings)
        {
            if (holding.Provenance == Provenance.Unknown)
            {
                continue;
            }

            items.Add((holding.Name, holding.AmountMinor, holding.Currency, holding.Provenance, holding.IncludeInNetWorth, holding.IsExpectedReceivable, false));
        }

        var liabilities = await db.Liabilities.Where(l => l.OwnerId == owner.Id && l.IsActive && l.BalanceMinor > 0).ToListAsync(ct);
        foreach (var liability in liabilities)
        {
            items.Add((liability.Name + " (Debt)", liability.BalanceMinor, liability.Currency, liability.Provenance, true, false, true));
        }

        var fixedAssets = await db.FixedAssets.Where(f => f.OwnerId == owner.Id && f.IsActive && f.IncludeInNetWorth && f.CurrentValuationMinor > 0).ToListAsync(ct);
        foreach (var asset in fixedAssets)
        {
            items.Add((asset.Name + " (Asset)", asset.CurrentValuationMinor, asset.Currency, Provenance.Confirmed, true, false, false));
        }

        var fxRows = await db.ExchangeRates.Where(r => r.OwnerId == owner.Id && r.From == Currency.Usd && r.To == Currency.Ngn)
            .ToListAsync(ct);
        var fx = fxRows
            .OrderByDescending(r => r.AsOf)
            .ThenByDescending(r => r.Source == "manual")
            .ThenByDescending(r => r.RecordedAtUtc)
            .FirstOrDefault();
        var explanation = NetWorthCalculator.Calculate(items, fx, owner.BaseCurrency);
        return new ExplainDto(explanation.Metric, explanation.Sentence, explanation.Formula,
            explanation.Lines.Select(MoneyMapping.Line).ToList(),
            explanation.ResultMinor is null
                ? MoneyDto.Unknown("Confirm account and holding balances. Last-known and expected figures are listed in the breakdown.", owner.BaseCurrency)
                : MoneyDto.Of(explanation.ResultMinor.Value, owner.BaseCurrency, explanation.ResultProvenance));
    }

    private async Task<(MoneyDto Amount, string Sentence, ExplainDto Explain)> BuildSpendableAsync(Owner owner, CancellationToken ct)
    {
        var assignments = await db.Assignments.Include(a => a.Envelope)
            .Join(db.Accounts, a => a.AccountId, acc => acc.Id, (a, acc) => new { a, acc })
            .Where(x => x.acc.OwnerId == owner.Id)
            .ToListAsync(ct);
        var rows = assignments.Select(x => (
            x.acc.Name, x.acc.Role, x.acc.AllowsDailySpending, x.a.Envelope!.Name, x.a.Envelope.Class, x.a.AmountMinor, x.a.Currency)).ToList();
        var result = SpendableCalculator.FromAssignments(rows, owner.BaseCurrency);
        var amount = MoneyDto.Of(result.SpendableMinor, owner.BaseCurrency, Provenance.Confirmed);
        var explain = new ExplainDto("spendable", result.Sentence,
            "Actually spendable = unused spend-class envelopes that sit in a daily-spending account. Clearing, savings, and unassigned money are excluded.",
            result.Lines.Select(MoneyMapping.Line).ToList(), amount);
        return (amount, result.Sentence, explain);
    }

    private async Task<ThisMonthDto> MonthTotalsAsync(Guid ownerId, DateOnly start, DateOnly end, CancellationToken ct)
    {
        var txs = await db.Transactions.Include(t => t.Category).Include(t => t.Envelope)
            .Where(t => t.OwnerId == ownerId && !t.IsVoided && t.Date >= start && t.Date <= end)
            .ToListAsync(ct);
        MoneyDto Sum(Func<LedgerTransaction, bool> pred) =>
            MoneyDto.Of(txs.Where(pred).Sum(t => t.AmountMinor), Currency.Ngn, Provenance.Confirmed);

        return new ThisMonthDto(
            Sum(t => t.Type is TransactionType.Income or TransactionType.BusinessRevenue),
            Sum(t => t.Type == TransactionType.Expense && !t.IsBusiness && t.Category is not { IsBetting: true }),
            Sum(t => t.Type == TransactionType.Savings),
            Sum(t => t.Type == TransactionType.Investment),
            Sum(t => t.Category is { IsFamily: true }),
            Sum(t => t.Envelope is { Slug: "career-business" } || t.Category is { Slug: "software" or "career-business" }),
            Sum(t => t.Category is { IsBetting: true }),
            Sum(t => t.IsTransfer));
    }

    private async Task<MoneyDto> LiquidCashAsync(Owner owner, CancellationToken ct)
    {
        var accounts = await db.Accounts
            .Where(a => a.OwnerId == owner.Id && a.IsActive &&
                (a.Role == AccountRole.Clearing || a.Role == AccountRole.DailySpending ||
                 a.Role == AccountRole.StrategicBuffer || a.Role == AccountRole.CashOnHand ||
                 a.Role == AccountRole.BusinessCard || a.AllowsDailySpending))
            .ToListAsync(ct);

        var liquidMetrics = await LoadAccountMetricsBatchAsync(accounts, ct);
        long confirmed = 0;
        var missing = new List<string>();
        foreach (var account in accounts)
        {
            var effective = liquidMetrics[account.Id].EffectiveBalance;
            if (effective.Minor is null)
            {
                missing.Add(account.Name);
                continue;
            }

            if (effective.ProvenanceLabel == "confirmed" && account.Currency == owner.BaseCurrency)
            {
                confirmed += effective.Minor.Value;
            }
            else
            {
                missing.Add($"{account.Name} ({effective.ProvenanceLabel} {effective.AsOf:yyyy-MM-dd})");
            }
        }

        return (confirmed == 0 && missing.Count > 0) || accounts.Count == 0
            ? MoneyDto.Unknown("Confirm your liquid account balances. Last-known figures are not treated as liquid cash today.")
            : MoneyDto.Of(confirmed, owner.BaseCurrency, Provenance.Confirmed);
    }

    private async Task<MoneyDto> InvestmentsMoneyAsync(Owner owner, CancellationToken ct)
    {
        var rows = await db.Holdings.Where(h => h.OwnerId == owner.Id && h.IncludeInNetWorth && !h.IsExpectedReceivable && h.Currency == owner.BaseCurrency).ToListAsync(ct);
        var confirmed = rows.Where(h => h.Provenance == Provenance.Confirmed).Sum(h => h.AmountMinor);
        return confirmed == 0
            ? MoneyDto.Unknown("No confirmed investment balances yet. Last-known holdings are on the Investments screen.")
            : MoneyDto.Of(confirmed, owner.BaseCurrency, Provenance.Confirmed);
    }

    private async Task<MoneyDto> HoldingMoneyAsync(Guid ownerId, string slug, CancellationToken ct)
    {
        var holding = await db.Holdings.SingleOrDefaultAsync(h => h.OwnerId == ownerId && h.Slug == slug, ct);
        if (holding is null) return MoneyDto.Unknown($"No {slug} holding has been recorded.");
        return holding.Provenance == Provenance.Unknown
            ? MoneyDto.Unknown(holding.StatusNote, holding.Currency)
            : MoneyDto.Of(holding.AmountMinor, holding.Currency, holding.Provenance, holding.AsOf);
    }

    private async Task<(MoneyDto Amount, string Sentence)> EmergencyFundStatusAsync(Owner owner, CancellationToken ct)
    {
        var emAcc = await db.Accounts.FirstOrDefaultAsync(a => a.OwnerId == owner.Id && (a.Role == AccountRole.SavingsVault || a.Role == AccountRole.StrategicBuffer || a.Slug.Contains("emergency")), ct);
        var emGoal = await db.Goals.FirstOrDefaultAsync(g => g.OwnerId == owner.Id && (g.Kind == GoalKind.Emergency || g.Slug.Contains("emergency")), ct);
        var emHolding = await db.Holdings.FirstOrDefaultAsync(h => h.OwnerId == owner.Id && h.Slug.Contains("emergency"), ct);

        long? minor = null;
        if (emAcc != null)
        {
            var eff = await GetEffectiveAccountBalanceAsync(emAcc, ct);
            if (eff.Minor != null) minor = eff.Minor;
        }
        else if (emHolding != null && emHolding.Provenance != Provenance.Unknown)
        {
            minor = emHolding.AmountMinor;
        }

        if (minor != null)
        {
            var m = MoneyDto.Of(minor.Value, owner.BaseCurrency, Provenance.Confirmed);
            var s = emGoal != null
                ? $"Emergency fund is {m.Formatted} toward a {MoneyDto.Of(emGoal.TargetMinor, owner.BaseCurrency, Provenance.Plan).Formatted} target."
                : $"Emergency fund is {m.Formatted}.";
            return (m, s);
        }

        if (emGoal != null)
        {
            var target = MoneyDto.Of(emGoal.TargetMinor, owner.BaseCurrency, Provenance.Plan);
            return (MoneyDto.Unknown("Emergency balance unrecorded"), $"Emergency target is {target.Formatted}. Record your balance on Accounts.");
        }

        return (MoneyDto.Unknown("No emergency fund configured"), "Create an emergency account or goal to track your financial safety reserve.");
    }

    private async Task<(MoneyDto Amount, string Sentence, ExplainDto Explain)> HousingMoneyAsync(Owner owner, CancellationToken ct)
    {
        var housingAcc = await db.Accounts.FirstOrDefaultAsync(a => a.OwnerId == owner.Id && (a.Slug.Contains("housing") || a.Slug.Contains("home") || a.Slug.Contains("rent")), ct);
        var housingGoal = await db.Goals.FirstOrDefaultAsync(g => g.OwnerId == owner.Id && (g.Kind == GoalKind.Housing || g.Slug.Contains("housing") || g.Slug.Contains("home")), ct);

        long? balanceMinor = null;
        if (housingAcc != null)
        {
            var eff = await GetEffectiveAccountBalanceAsync(housingAcc, ct);
            if (eff.Minor != null) balanceMinor = eff.Minor;
        }

        if (housingGoal != null)
        {
            var target = MoneyDto.Of(housingGoal.TargetMinor, housingGoal.Currency, Provenance.Plan);
            var current = balanceMinor != null ? MoneyDto.Of(balanceMinor.Value, owner.BaseCurrency, Provenance.Confirmed) : MoneyDto.Unknown("Balance unrecorded");
            var sentence = balanceMinor != null
                ? $"Housing goal is {housingGoal.Name}: {current.Formatted} saved toward {target.Formatted} target."
                : $"Housing goal is {housingGoal.Name} with target {target.Formatted}. Update your account balance to track progress.";
            var explain = new ExplainDto("housing-gap", sentence,
                $"Progress toward {housingGoal.Name} milestone.",
                [new ExplainLineDto("Target", MoneyDto.Of(housingGoal.TargetMinor, housingGoal.Currency, Provenance.Plan), "Goal target")], current);
            return (current, sentence, explain);
        }

        if (housingAcc != null)
        {
            var current = balanceMinor != null ? MoneyDto.Of(balanceMinor.Value, owner.BaseCurrency, Provenance.Confirmed) : MoneyDto.Unknown("Balance unrecorded");
            var sentence = balanceMinor != null
                ? $"Housing reserve balance in {housingAcc.Name} is {current.Formatted}."
                : $"Housing reserve in {housingAcc.Name} has no recorded balance yet.";
            var explain = new ExplainDto("housing-gap", sentence, "Housing reserve account progress.", [], current);
            return (current, sentence, explain);
        }

        var unk = MoneyDto.Unknown("No housing reserve or goal configured.");
        var noSentence = "Define a housing or rent milestone goal under Goals to track progress.";
        var noExplain = new ExplainDto("housing-gap", noSentence, "No housing goal or dedicated account configured.", [], unk);
        return (unk, noSentence, noExplain);
    }

    private async Task<ExplainDto> SavingsRateExplainAsync(Owner owner, CancellationToken ct)
    {
        var (start, end) = MoneyMapping.MonthBounds(MoneyMapping.Today());
        var month = await MonthTotalsAsync(owner.Id, start, end, ct);
        var income = month.Income.Minor ?? 0;
        var saved = (month.Savings.Minor ?? 0) + (month.Investments.Minor ?? 0);
        if (income == 0)
        {
            return new ExplainDto("savings-rate",
                "Savings rate is UNKNOWN this month because no income has been recorded.",
                "Savings + investments ÷ income, using recorded transactions only.",
                [], MoneyDto.Unknown("Record income first."));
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

    private async Task<ExplainDto> BudgetExplainAsync(Owner owner, string categorySlug, CancellationToken ct)
    {
        var items = await BudgetAsync(ct);
        var item = items.FirstOrDefault(i => i.Category.Replace(" ", "-").Replace("/", "-").Equals(categorySlug, StringComparison.OrdinalIgnoreCase))
                   ?? items.FirstOrDefault(i => i.Category.Equals(categorySlug, StringComparison.OrdinalIgnoreCase));
        if (item is null)
        {
            throw new DomainException($"No budget line named '{categorySlug}'.");
        }

        return new ExplainDto("budget-" + categorySlug, item.Sentence, "Budget − actual = remaining. Status bands are the ones you configured.",
            [
                new ExplainLineDto("Budget", item.Budget, null),
                new ExplainLineDto("Actual", item.Actual, null),
                new ExplainLineDto("Remaining", item.Remaining, null)
            ],
            item.Remaining);
    }

    private async Task<MoneyDto> GoalCurrentAsync(Owner owner, Goal goal, CancellationToken ct)
    {
        if (goal.Kind == GoalKind.Retirement)
        {
            return MoneyDto.Unknown("Retirement progress is not a single balance. Use the Investments calculator after entering assumptions.");
        }

        if (goal.FundingAccountId is Guid accountId)
        {
            var acc = await db.Accounts.SingleOrDefaultAsync(a => a.Id == accountId, ct);
            if (acc is null) return MoneyDto.Unknown($"Enter the current balance for {goal.Name}.");
            return await GetEffectiveAccountBalanceAsync(acc, ct);
        }

        var holding = await db.Holdings.SingleOrDefaultAsync(h => h.OwnerId == owner.Id && h.Slug == goal.Slug, ct);
        return holding is null
            ? MoneyDto.Unknown($"No balance has been linked to {goal.Name}.")
            : MoneyDto.Of(holding.AmountMinor, holding.Currency, holding.Provenance, holding.AsOf);
    }

    private async Task<List<UnknownFactDto>> UnknownFactsAsync(Owner owner, CancellationToken ct)
    {
        var needed = new List<UnknownFactDto>();
        var activeAccounts = await db.Accounts.AsNoTracking().Where(a => a.OwnerId == owner.Id && a.IsActive).ToListAsync(ct);
        var unknownMetrics = await LoadAccountMetricsBatchAsync(activeAccounts, ct);
        foreach (var account in activeAccounts)
        {
            var eff = unknownMetrics[account.Id].EffectiveBalance;
            if (eff.Minor is null || eff.ProvenanceLabel != "confirmed")
            {
                needed.Add(new UnknownFactDto($"Enter a confirmed {account.Name} balance.", "/accounts"));
            }
        }

        if (!await db.ExchangeRates.AnyAsync(r => r.OwnerId == owner.Id, ct))
        {
            needed.Add(new UnknownFactDto("USD holdings stay in dollars until you enter an FX rate.", "/investments"));
        }

        var pension = await db.Pensions.FirstOrDefaultAsync(p => p.OwnerId == owner.Id, ct);
        if (pension?.CurrentBalanceMinor is null)
        {
            needed.Add(new UnknownFactDto("Retirement / pension balance is UNKNOWN.", "/investments"));
        }

        return needed;
    }

    private static TransactionDto ToDto(LedgerTransaction tx) =>
        new(tx.Id, tx.Date, tx.Type.ToString(), tx.AccountId, tx.Account?.Name ?? "",
            tx.CounterpartyAccountId,
            MoneyDto.Of(tx.AmountMinor, tx.Currency, Provenance.Confirmed, tx.Date),
            MoneyDto.Of(tx.FeeMinor, tx.Currency, Provenance.Confirmed, tx.Date),
            tx.Category?.Name ?? "", tx.Description, tx.Merchant, tx.IsBusiness, tx.IsTransfer, tx.IsVoided,
            tx.Category?.IsBetting ?? false);

    private static string Csv(string? value) =>
        "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";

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
        return result.ToArray();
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

    private static bool LooksLikeBettingAdvice(string lower) =>
        (lower.Contains("bet") || lower.Contains("wager") || lower.Contains("odds"))
        && (lower.Contains("should") || lower.Contains("advice") || lower.Contains("tip") || lower.Contains("pick"));

    private static LedgerFact Fact(string label, MoneyDto money) =>
        new(label, money.Formatted, money.ProvenanceLabel, money.Minor);

    private static List<ExplainLineDto> Evidence(IReadOnlyList<LedgerFact> facts) =>
        facts
            .Where(f => f.Minor is not null)
            .Select(f => new ExplainLineDto(f.Label, MoneyDto.Of(f.Minor!.Value, Currency.Ngn, Provenance.Confirmed), f.Provenance))
            .ToList();

    private static byte[] MinimalXlsx(string sheetName, string csv)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, true))
        {
            WriteZip(zip, "[Content_Types].xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
                  <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
                  <Default Extension="xml" ContentType="application/xml"/>
                  <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
                  <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
                </Types>
                """);
            WriteZip(zip, "_rels/.rels", """
                <?xml version="1.0" encoding="UTF-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
                </Relationships>
                """);
            WriteZip(zip, "xl/_rels/workbook.xml.rels", """
                <?xml version="1.0" encoding="UTF-8"?>
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
                </Relationships>
                """);
            WriteZip(zip, "xl/workbook.xml", $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <sheets><sheet name="{sheetName}" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """);
            var rows = new StringBuilder();
            var r = 1;
            foreach (var line in csv.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                rows.Append($"<row r=\"{r}\">");
                var c = 0;
                foreach (var cell in SplitCsv(line.Trim()))
                {
                    var col = (char)('A' + c);
                    rows.Append($"<c r=\"{col}{r}\" t=\"inlineStr\"><is><t>{System.Security.SecurityElement.Escape(cell)}</t></is></c>");
                    c++;
                }

                rows.Append("</row>");
                r++;
            }

            WriteZip(zip, "xl/worksheets/sheet1.xml", $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>{rows}</sheetData></worksheet>
                """);
        }

        return stream.ToArray();
    }

    private static void WriteZip(ZipArchive zip, string name, string content)
    {
        using var writer = new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(content);
    }
}
