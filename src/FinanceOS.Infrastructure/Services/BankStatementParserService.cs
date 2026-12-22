using System.Globalization;
using System.Text.RegularExpressions;
using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using FinanceOS.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceOS.Infrastructure.Services;

public interface IBankStatementParserService
{
    Task<StatementParseResultDto> ParseStatementAsync(
        Guid ownerId,
        CurrencyCode baseCurrency,
        StatementParseRequest request,
        CancellationToken ct);
}

public sealed class BankStatementParserService(FinanceDbContext db) : IBankStatementParserService
{
    private sealed record HistoricalTx(DateOnly Date, long AmountMinor, string Description, string? Merchant, Guid AccountId, Guid? CategoryId);

    public async Task<StatementParseResultDto> ParseStatementAsync(
        Guid ownerId,
        CurrencyCode baseCurrency,
        StatementParseRequest request,
        CancellationToken ct)
    {
        var accounts = await db.Accounts.Where(a => a.OwnerId == ownerId && a.IsActive).ToListAsync(ct);
        var categories = await db.Categories.Where(c => c.OwnerId == ownerId).ToListAsync(ct);

        var existingTxs = await db.Transactions
            .Where(t => t.OwnerId == ownerId && !t.IsVoided)
            .OrderByDescending(t => t.Date)
            .Take(1500)
            .Select(t => new HistoricalTx(t.Date, t.AmountMinor, t.Description, t.Merchant, t.AccountId, t.CategoryId))
            .ToListAsync(ct);

        var content = request.Content?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(content))
        {
            throw new DomainException("Statement content cannot be empty.");
        }

        var lines = content.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0)
        {
            throw new DomainException("No rows found in the provided statement.");
        }

        var format = DetectFormat(request.BankFormat, lines[0]);
        var headerIndex = 0;
        while (headerIndex < lines.Length && !IsHeaderLine(lines[headerIndex]))
        {
            headerIndex++;
        }
        if (headerIndex >= lines.Length) headerIndex = 0;

        var headerCols = SplitCsvLine(lines[headerIndex]);
        var colMap = MapColumns(headerCols);

        var defaultAccount = request.DefaultAccountId.HasValue
            ? accounts.FirstOrDefault(a => a.Id == request.DefaultAccountId.Value)
            : DetectAccountFromFormat(format, accounts);

        var currency = defaultAccount?.Currency ?? baseCurrency;

        var parsedItems = new List<ParsedTransactionDraftDto>();
        var duplicatesCount = 0;
        var transfersCount = 0;

        for (int i = headerIndex + 1; i < lines.Length; i++)
        {
            var cols = SplitCsvLine(lines[i]);
            if (cols.Length < 2) continue;

            var draft = ParseRow(cols, colMap, currency, defaultAccount, accounts, categories, existingTxs, i - headerIndex);
            if (draft is null) continue;

            var draftMinor = (long)Math.Round(draft.Amount * 100m, MidpointRounding.AwayFromZero);
            var isDuplicate = existingTxs.Any(e =>
                e.AccountId == draft.AccountId &&
                Math.Abs(e.Date.DayNumber - draft.Date.DayNumber) <= 1 &&
                Math.Abs(e.AmountMinor - draftMinor) <= 1);

            string? duplicateReason = null;
            if (isDuplicate)
            {
                duplicatesCount++;
                duplicateReason = $"Potential duplicate: an existing record of {draft.Amount:N2} {draft.Currency} was recorded near {draft.Date:yyyy-MM-dd}.";
            }

            if (draft.IsTransfer) transfersCount++;

            parsedItems.Add(draft with
            {
                IsDuplicate = isDuplicate,
                DuplicateReason = duplicateReason
            });
        }

        return new StatementParseResultDto(format, parsedItems.Count, duplicatesCount, transfersCount, parsedItems);
    }

    private static string DetectFormat(string? requestedFormat, string headerLine)
    {
        if (!string.IsNullOrWhiteSpace(requestedFormat) && requestedFormat.ToLowerInvariant() is
            "opay" or "stanbic" or "kuda" or "access" or "chase" or "revolut" or "wise" or "monzo" or "generic")
        {
            return requestedFormat.ToLowerInvariant();
        }

        var lower = headerLine.ToLowerInvariant();
        if (lower.Contains("started date") && lower.Contains("completed date")) return "revolut";
        if (lower.Contains("transferwise") || lower.Contains("running balance") && lower.Contains("payer")) return "wise";
        if (lower.Contains("posting date") && lower.Contains("details")) return "chase";
        if (lower.Contains("order no") || lower.Contains("transaction time")) return "opay";
        if (lower.Contains("value date") && lower.Contains("credit") && lower.Contains("debit")) return "stanbic";
        if (lower.Contains("money in") || lower.Contains("money out")) return "kuda";
        if (lower.Contains("trans date")) return "access";

        return "generic";
    }

    private static FinancialAccount? DetectAccountFromFormat(string format, List<FinancialAccount> accounts)
    {
        if (format == "generic") return accounts.FirstOrDefault();
        return accounts.FirstOrDefault(a =>
            a.Slug.Contains(format, StringComparison.OrdinalIgnoreCase) ||
            a.Name.Contains(format, StringComparison.OrdinalIgnoreCase) ||
            a.Institution.Contains(format, StringComparison.OrdinalIgnoreCase))
            ?? accounts.FirstOrDefault();
    }

    private static bool IsHeaderLine(string line)
    {
        var lower = line.ToLowerInvariant();
        return lower.Contains("date") || lower.Contains("time") || lower.Contains("amount")
            || lower.Contains("debit") || lower.Contains("narration") || lower.Contains("description");
    }

    private sealed record ColumnMap(
        int DateIndex,
        int DescriptionIndex,
        int? AmountIndex,
        int? DebitIndex,
        int? CreditIndex,
        int? TypeIndex,
        int? CurrencyIndex);

    private static ColumnMap MapColumns(string[] headers)
    {
        int dateIdx = -1, descIdx = -1, amtIdx = -1, debitIdx = -1, creditIdx = -1, typeIdx = -1, ccyIdx = -1;

        for (int i = 0; i < headers.Length; i++)
        {
            var h = headers[i].Trim().ToLowerInvariant();
            if (dateIdx == -1 && (h.Contains("date") || h.Contains("time"))) dateIdx = i;
            else if (descIdx == -1 && (h.Contains("desc") || h.Contains("narration") || h.Contains("remark") || h.Contains("detail") || h.Contains("particular") || h.Contains("memo") || h.Contains("merchant"))) descIdx = i;
            else if (debitIdx == -1 && (h == "debit" || h.Contains("money out") || h.Contains("paid out") || h.Contains("withdrawal"))) debitIdx = i;
            else if (creditIdx == -1 && (h == "credit" || h.Contains("money in") || h.Contains("paid in") || h.Contains("deposit"))) creditIdx = i;
            else if (amtIdx == -1 && h.Contains("amount")) amtIdx = i;
            else if (typeIdx == -1 && (h == "type" || h.Contains("trans type") || h.Contains("dr/cr"))) typeIdx = i;
            else if (ccyIdx == -1 && (h == "currency" || h == "ccy")) ccyIdx = i;
        }

        if (dateIdx == -1) dateIdx = 0;
        if (descIdx == -1) descIdx = headers.Length > 1 ? 1 : 0;
        if (amtIdx == -1 && debitIdx == -1 && creditIdx == -1 && headers.Length > 2) amtIdx = 2;

        return new ColumnMap(
            dateIdx,
            descIdx,
            amtIdx >= 0 ? amtIdx : null,
            debitIdx >= 0 ? debitIdx : null,
            creditIdx >= 0 ? creditIdx : null,
            typeIdx >= 0 ? typeIdx : null,
            ccyIdx >= 0 ? ccyIdx : null);
    }

    private static ParsedTransactionDraftDto? ParseRow(
        string[] cols,
        ColumnMap map,
        CurrencyCode defaultCurrency,
        FinancialAccount? defaultAccount,
        List<FinancialAccount> accounts,
        List<Category> categories,
        IReadOnlyList<HistoricalTx> history,
        int index)
    {
        if (cols.Length <= map.DateIndex) return null;
        if (!TryParseDate(cols[map.DateIndex].Trim(), out var date)) return null;

        var rawDesc = map.DescriptionIndex < cols.Length ? cols[map.DescriptionIndex].Trim() : string.Empty;
        var rawType = map.TypeIndex.HasValue && map.TypeIndex.Value < cols.Length ? cols[map.TypeIndex.Value].Trim() : string.Empty;

        var rowCcy = defaultCurrency;
        if (map.CurrencyIndex.HasValue && map.CurrencyIndex.Value < cols.Length &&
            CurrencyCode.TryParse(cols[map.CurrencyIndex.Value], out var parsedCcy))
        {
            rowCcy = parsedCcy;
        }

        decimal amount = 0;
        var isIncome = false;

        if (map.DebitIndex.HasValue && map.CreditIndex.HasValue)
        {
            var rawDebit = map.DebitIndex.Value < cols.Length ? CleanNumber(cols[map.DebitIndex.Value]) : "0";
            var rawCredit = map.CreditIndex.Value < cols.Length ? CleanNumber(cols[map.CreditIndex.Value]) : "0";

            decimal.TryParse(rawDebit, CultureInfo.InvariantCulture, out var debit);
            decimal.TryParse(rawCredit, CultureInfo.InvariantCulture, out var credit);

            if (credit > 0) { amount = credit; isIncome = true; }
            else if (debit > 0) { amount = debit; isIncome = false; }
            else return null;
        }
        else if (map.AmountIndex.HasValue && map.AmountIndex.Value < cols.Length)
        {
            var rawAmtText = cols[map.AmountIndex.Value];
            var cleanAmt = CleanNumber(rawAmtText);
            if (!decimal.TryParse(cleanAmt, CultureInfo.InvariantCulture, out amount)) return null;

            if (amount < 0)
            {
                amount = Math.Abs(amount);
                isIncome = false;
            }
            else if (rawType.Contains("credit", StringComparison.OrdinalIgnoreCase) ||
                     rawType.Contains("in", StringComparison.OrdinalIgnoreCase) ||
                     rawType.Contains("received", StringComparison.OrdinalIgnoreCase) ||
                     rawAmtText.Contains('+'))
            {
                isIncome = true;
            }
            else if (rawType.Contains("debit", StringComparison.OrdinalIgnoreCase) ||
                     rawType.Contains("out", StringComparison.OrdinalIgnoreCase) ||
                     rawType.Contains("paid", StringComparison.OrdinalIgnoreCase) ||
                     rawAmtText.Contains('-'))
            {
                isIncome = false;
            }
        }
        else
        {
            return null;
        }

        if (amount <= 0) return null;

        var (isTransfer, counterparty) = DetectTransfer(rawDesc, defaultAccount, accounts);
        var (category, needsReview) = isTransfer
            ? (null, false)
            : DetectCategory(rawDesc, isIncome, categories, history);

        var transactionType = isTransfer ? "Transfer" : (isIncome ? "Income" : "Expense");

        return new ParsedTransactionDraftDto(
            index,
            date,
            SanitizeDescription(rawDesc),
            amount,
            rowCcy.Value,
            transactionType,
            defaultAccount?.Id,
            defaultAccount?.Name,
            counterparty?.Id,
            counterparty?.Name,
            category?.Id,
            category?.Name,
            isTransfer,
            false,
            null,
            needsReview,
            rawDesc);
    }

    private static (bool IsTransfer, FinancialAccount? Counterparty) DetectTransfer(
        string narration,
        FinancialAccount? sourceAccount,
        List<FinancialAccount> accounts)
    {
        var upper = narration.ToUpperInvariant();
        var transferKeywords = new[] { "TRF TO", "TRF FROM", "TRANSFER TO", "TRANSFER FROM", "INTERNAL TRANSFER", "INTER-BANK", "NIP/", "ACH TRANSFER", "WIRE TO" };
        var hasTransferKeyword = transferKeywords.Any(k => upper.Contains(k));

        foreach (var acc in accounts)
        {
            if (sourceAccount != null && acc.Id == sourceAccount.Id) continue;

            var matchSlug = acc.Slug.Length >= 3 && upper.Contains(acc.Slug.ToUpperInvariant());
            var matchName = acc.Name.Length >= 3 && upper.Contains(acc.Name.ToUpperInvariant());
            var matchBank = acc.Institution.Length >= 3 && upper.Contains(acc.Institution.ToUpperInvariant());

            if (hasTransferKeyword && (matchSlug || matchName || matchBank))
            {
                return (true, acc);
            }
        }

        if (hasTransferKeyword && (upper.Contains("SELF") || upper.Contains("OWN ACCOUNT") || upper.Contains("SAVINGS VAULT")))
        {
            return (true, null);
        }

        return (false, null);
    }

    private static (Category? Category, bool NeedsReview) DetectCategory(
        string narration,
        bool isIncome,
        List<Category> categories,
        IReadOnlyList<HistoricalTx> history)
    {
        var upper = narration.ToUpperInvariant();

        if (isIncome)
        {
            var incomeCat = categories.FirstOrDefault(c =>
                c.Slug.Contains("income", StringComparison.OrdinalIgnoreCase) ||
                c.Name.Contains("Salary", StringComparison.OrdinalIgnoreCase) ||
                c.Name.Contains("Income", StringComparison.OrdinalIgnoreCase));
            return (incomeCat, incomeCat is null);
        }

        if (upper.Contains("UBER") || upper.Contains("LYFT") || upper.Contains("BOLT") || upper.Contains("SHELL") || upper.Contains("FUEL") || upper.Contains("TRANSIT"))
        {
            var cat = categories.FirstOrDefault(c => c.Slug.Contains("transport", StringComparison.OrdinalIgnoreCase) || c.Name.Contains("Transport", StringComparison.OrdinalIgnoreCase));
            if (cat != null) return (cat, false);
        }

        if (upper.Contains("TRADER JOE") || upper.Contains("WHOLE FOODS") || upper.Contains("WALMART") || upper.Contains("TESCO") || upper.Contains("ALDI") || upper.Contains("SUPERMARKET") || upper.Contains("GROCER"))
        {
            var cat = categories.FirstOrDefault(c => c.Slug.Contains("grocer", StringComparison.OrdinalIgnoreCase) || c.Slug.Contains("food", StringComparison.OrdinalIgnoreCase) || c.Name.Contains("Groceries", StringComparison.OrdinalIgnoreCase));
            if (cat != null) return (cat, false);
        }

        if (upper.Contains("STARBUCKS") || upper.Contains("RESTAURANT") || upper.Contains("CAFE") || upper.Contains("COFFEE") || upper.Contains("DINING") || upper.Contains("DOORDASH") || upper.Contains("UBEREATS"))
        {
            var cat = categories.FirstOrDefault(c => c.Slug.Contains("dining", StringComparison.OrdinalIgnoreCase) || c.Slug.Contains("wants", StringComparison.OrdinalIgnoreCase) || c.Slug.Contains("discretionary", StringComparison.OrdinalIgnoreCase));
            if (cat != null) return (cat, false);
        }

        if (upper.Contains("ELECTRIC") || upper.Contains("WATER") || upper.Contains("INTERNET") || upper.Contains("COMCAST") || upper.Contains("VERIZON") || upper.Contains("AIRTIME") || upper.Contains("UTILITY"))
        {
            var cat = categories.FirstOrDefault(c => c.Slug.Contains("utilit", StringComparison.OrdinalIgnoreCase) || c.Name.Contains("Utilities", StringComparison.OrdinalIgnoreCase));
            if (cat != null) return (cat, false);
        }

        if (history.Count > 0)
        {
            var matchedHistory = history.FirstOrDefault(h =>
                h.CategoryId.HasValue &&
                ((!string.IsNullOrWhiteSpace(h.Merchant) && h.Merchant.Length >= 3 && upper.Contains(h.Merchant.ToUpperInvariant())) ||
                 (!string.IsNullOrWhiteSpace(h.Description) && h.Description.Length >= 4 &&
                  (upper.Contains(h.Description.ToUpperInvariant()) || (upper.Length >= 4 && h.Description.ToUpperInvariant().Contains(upper))))));

            if (matchedHistory?.CategoryId != null)
            {
                var matchedCat = categories.FirstOrDefault(c => c.Id == matchedHistory.CategoryId.Value);
                if (matchedCat != null) return (matchedCat, false);
            }
        }

        return (null, true);
    }

    private static string SanitizeDescription(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Transaction";
        var cleaned = Regex.Replace(raw, @"\s+", " ").Trim();
        return cleaned.Length > 120 ? cleaned[..120] : cleaned;
    }

    private static string CleanNumber(string val) => Regex.Replace(val, @"[^\d.-]", "");

    private static bool TryParseDate(string raw, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;

        var cleaned = raw.Split(' ')[0];
        string[] formats = ["yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "dd-MM-yyyy", "MM/dd/yyyy", "M/d/yyyy", "yyyy/MM/dd", "d-MMM-yyyy", "dd-MMM-yyyy"];
        if (DateOnly.TryParseExact(cleaned, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
            return true;

        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            date = DateOnly.FromDateTime(dt);
            return true;
        }

        return false;
    }

    private static string[] SplitCsvLine(string line)
    {
        var list = new List<string>();
        var inQuotes = false;
        var cur = new System.Text.StringBuilder();

        for (int i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"') inQuotes = !inQuotes;
            else if (c == ',' && !inQuotes) { list.Add(cur.ToString().Trim()); cur.Clear(); }
            else cur.Append(c);
        }
        list.Add(cur.ToString().Trim());
        return [.. list];
    }
}
