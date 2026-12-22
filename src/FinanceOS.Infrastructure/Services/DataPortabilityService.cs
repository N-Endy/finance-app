using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using FinanceOS.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceOS.Infrastructure.Services;

public sealed class DataPortabilityService(
    FinanceDbContext db,
    TenantAccessor tenant,
    AccountLedgerService ledger,
    WealthService wealth)
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    public async Task<(string FileName, string ContentType, byte[] Content)> ExportAsync(string format, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var txs = await db.Transactions.AsNoTracking()
            .Include(t => t.Account)
            .Include(t => t.Category)
            .Where(t => t.OwnerId == owner.Id)
            .OrderBy(t => t.Date)
            .ToListAsync(ct);

        if (format.Equals("json", StringComparison.OrdinalIgnoreCase))
        {
            var payload = new
            {
                owner.DisplayName,
                baseCurrency = owner.BaseCurrency.Value,
                exportedAt = DateTime.UtcNow,
                transactions = txs.Select(AccountLedgerService.ToDto),
                accounts = await ledger.AccountsAsync(ct),
                holdings = await wealth.HoldingsAsync(ct)
            };
            return ("financeos-export.json", "application/json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, JsonOpts)));
        }

        var csv = new StringBuilder();
        csv.AppendLine("Date,Account,Type,Category,Description,Amount,Fee,Currency,Transfer,Business,Voided,Notes");
        foreach (var tx in txs)
        {
            csv.AppendLine(string.Join(',',
                tx.Date.ToString("yyyy-MM-dd"),
                Csv(tx.Account?.Name),
                tx.Type,
                Csv(tx.Category?.Name),
                Csv(tx.Description),
                (tx.AmountMinor / 100m).ToString(CultureInfo.InvariantCulture),
                (tx.FeeMinor / 100m).ToString(CultureInfo.InvariantCulture),
                tx.Currency.Value,
                tx.IsTransfer,
                tx.IsBusiness,
                tx.IsVoided,
                Csv(tx.Notes)));
        }

        if (format.Equals("xlsx", StringComparison.OrdinalIgnoreCase))
        {
            return ("financeos-export.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                MinimalXlsx("Transactions", csv.ToString()));
        }

        return ("financeos-export.csv", "text/csv", Encoding.UTF8.GetBytes(csv.ToString()));
    }

    public async Task<string> ExportDataJsonAsync(CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var data = new
        {
            ExportedAtUtc = DateTime.UtcNow,
            Owner = new { owner.DisplayName, owner.Email, BaseCurrency = owner.BaseCurrency.Value, owner.CreatedAtUtc },
            Accounts = await db.Accounts.AsNoTracking().Where(a => a.OwnerId == owner.Id).ToListAsync(ct),
            Envelopes = await db.Envelopes.AsNoTracking().Where(e => e.OwnerId == owner.Id).ToListAsync(ct),
            Categories = await db.Categories.AsNoTracking().Where(c => c.OwnerId == owner.Id).ToListAsync(ct),
            IncomeSources = await db.IncomeSources.AsNoTracking().Where(i => i.OwnerId == owner.Id).ToListAsync(ct),
            AllocationPlans = await db.AllocationPlans.AsNoTracking().Include(p => p.Lines).Where(p => p.OwnerId == owner.Id).ToListAsync(ct),
            Transactions = await db.Transactions.AsNoTracking().Include(t => t.Postings).Where(t => t.OwnerId == owner.Id).ToListAsync(ct),
            Goals = await db.Goals.AsNoTracking().Where(g => g.OwnerId == owner.Id).ToListAsync(ct),
            Holdings = await db.Holdings.AsNoTracking().Where(h => h.OwnerId == owner.Id).ToListAsync(ct),
            FixedAssets = await db.FixedAssets.AsNoTracking().Where(f => f.OwnerId == owner.Id).ToListAsync(ct),
            Liabilities = await db.Liabilities.AsNoTracking().Where(l => l.OwnerId == owner.Id).ToListAsync(ct),
            CounterpartyLoans = await db.CounterpartyLoans.AsNoTracking().Where(l => l.OwnerId == owner.Id).ToListAsync(ct),
            Businesses = await db.Businesses.AsNoTracking().Where(b => b.OwnerId == owner.Id).ToListAsync(ct),
            Subscriptions = await db.Subscriptions.AsNoTracking().Where(s => s.OwnerId == owner.Id).ToListAsync(ct),
            ExchangeRates = await db.ExchangeRates.AsNoTracking().Where(r => r.OwnerId == owner.Id).ToListAsync(ct)
        };
        return JsonSerializer.Serialize(data, JsonOpts);
    }

    private static string Csv(string? value) => "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";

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
