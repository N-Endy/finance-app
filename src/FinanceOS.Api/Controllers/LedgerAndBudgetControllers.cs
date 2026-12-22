using FinanceOS.Application.Contracts;
using FinanceOS.Domain.Services;
using FinanceOS.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceOS.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
[ServiceFilter(typeof(DomainExceptionFilter))]
public sealed class LedgerController(
    AccountLedgerService ledger,
    BudgetPlanningService budget) : ControllerBase
{
    [HttpGet("accounts")]
    public Task<IReadOnlyList<AccountDto>> Accounts(CancellationToken ct) => ledger.AccountsAsync(ct);

    [HttpPost("accounts")]
    public Task<AccountDto> CreateAccount([FromBody] CreateAccountRequest request, CancellationToken ct) =>
        ledger.CreateAccountAsync(request, ct);

    [HttpPut("accounts/{id:guid}")]
    public Task<AccountDto> UpdateAccount(Guid id, [FromBody] UpdateAccountRequest request, CancellationToken ct) =>
        ledger.UpdateAccountAsync(id, request, ct);

    [HttpDelete("accounts/{id:guid}")]
    public async Task<IActionResult> DeleteAccount(Guid id, CancellationToken ct)
    {
        await ledger.DeleteAccountAsync(id, ct);
        return Ok();
    }

    [HttpGet("accounts/{id:guid}/reconciliation")]
    public Task<ReconciliationResult> Reconciliation(Guid id, CancellationToken ct) =>
        ledger.AccountReconciliationAsync(id, ct);

    [HttpPost("accounts/{id:guid}/snapshots")]
    public async Task<IActionResult> Snapshot(Guid id, [FromBody] SnapshotRequest request, CancellationToken ct)
    {
        await ledger.AddSnapshotAsync(id, request, ct);
        return Ok();
    }

    [HttpPost("accounts/{id:guid}/assignments")]
    public async Task<IActionResult> Assign(Guid id, [FromBody] AssignmentRequest request, CancellationToken ct)
    {
        await budget.AssignAsync(id, request, ct);
        return Ok();
    }

    [HttpGet("categories")]
    public Task<IReadOnlyList<CategoryDto>> Categories(CancellationToken ct) => ledger.CategoriesAsync(ct);

    [HttpGet("transactions")]
    public Task<IReadOnlyList<TransactionDto>> Transactions(
        [FromQuery] string? account, [FromQuery] string? category, [FromQuery] bool? business, [FromQuery] bool? betting,
        CancellationToken ct) =>
        ledger.TransactionsAsync(account, category, business, betting, ct);

    [HttpPost("transactions/preview")]
    public Task<PreviewDto> Preview([FromBody] QuickPreviewRequest request, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(request.Text)
            ? ledger.PreviewDetailedAsync(request.Detailed!, ct)
            : ledger.PreviewQuickAsync(request.Text, ct);

    [HttpPost("transactions")]
    public Task<TransactionDto> Create([FromBody] TransactionWriteRequest request, CancellationToken ct) =>
        ledger.CreateTransactionAsync(request, ct);

    [HttpPut("transactions/{id:guid}")]
    public Task<TransactionDto> Update(Guid id, [FromBody] TransactionWriteRequest request, CancellationToken ct) =>
        ledger.UpdateTransactionAsync(id, request, ct);

    [HttpPost("transactions/{id:guid}/void")]
    public async Task<IActionResult> Void(Guid id, CancellationToken ct)
    {
        await ledger.VoidTransactionAsync(id, ct);
        return Ok();
    }

    [HttpPost("statements/parse")]
    public Task<StatementParseResultDto> ParseStatement([FromBody] StatementParseRequest request, CancellationToken ct) =>
        ledger.ParseStatementAsync(request, ct);

    [HttpPost("statements/commit")]
    public async Task<ActionResult<object>> CommitStatement([FromBody] StatementCommitRequest request, CancellationToken ct) =>
        Ok(new { committed = await ledger.CommitStatementAsync(request, ct) });

    [HttpPost("imports/csv")]
    public async Task<ActionResult<object>> ImportCsv([FromBody] CsvImportRequest request, CancellationToken ct) =>
        Ok(new { imported = await ledger.ImportCsvAsync(request.Csv, ct) });

    [HttpPost("imports/xlsx")]
    public async Task<ActionResult<object>> ImportXlsx([FromBody] CsvImportRequest request, CancellationToken ct) =>
        Ok(new { imported = await ledger.ImportCsvAsync(request.Csv, ct) });
}

[ApiController]
[Authorize]
[Route("api/v1")]
[ServiceFilter(typeof(DomainExceptionFilter))]
public sealed class BudgetPlanningController(BudgetPlanningService budget) : ControllerBase
{
    [HttpGet("envelopes")]
    public Task<IReadOnlyList<EnvelopeDto>> Envelopes(CancellationToken ct) => budget.EnvelopesAsync(ct);

    [HttpPost("envelopes")]
    public Task<EnvelopeDto> CreateEnvelope([FromBody] CreateEnvelopeRequest request, CancellationToken ct) =>
        budget.CreateEnvelopeAsync(request, ct);

    [HttpPut("envelopes/{id:guid}")]
    public Task<EnvelopeDto> UpdateEnvelope(Guid id, [FromBody] UpdateEnvelopeRequest request, CancellationToken ct) =>
        budget.UpdateEnvelopeAsync(id, request, ct);

    [HttpDelete("envelopes/{id:guid}")]
    public async Task<IActionResult> DeleteEnvelope(Guid id, CancellationToken ct)
    {
        await budget.DeleteEnvelopeAsync(id, ct);
        return Ok();
    }

    [HttpGet("budget")]
    public Task<IReadOnlyList<BudgetItemDto>> Budget(CancellationToken ct) => budget.BudgetAsync(ct);

    [HttpPut("budget/{category}")]
    public async Task<IActionResult> UpdateBudget(string category, [FromBody] BudgetLineWriteRequest request, CancellationToken ct)
    {
        await budget.UpdateBudgetLineAsync(Uri.UnescapeDataString(category), request.Amount, ct);
        return Ok();
    }

    [HttpPost("budget/rebalance")]
    public async Task<IActionResult> RebalanceBudget([FromBody] EnvelopeRebalanceRequest request, CancellationToken ct)
    {
        await budget.RebalanceEnvelopesAsync(request, ct);
        return Ok();
    }

    [HttpGet("budget/unassigned")]
    public Task<UnassignedCashDto> Unassigned(CancellationToken ct) => budget.GetUnassignedCashAsync(ct);

    [HttpPost("budget/assign-batch")]
    public async Task<IActionResult> BatchAssign([FromBody] BatchEnvelopeAssignRequest request, CancellationToken ct)
    {
        await budget.BatchAssignAsync(request, ct);
        return Ok();
    }

    // Dynamic Income Sources & Allocation Plans
    [HttpGet("income-sources")]
    public Task<IReadOnlyList<IncomeSourceDto>> IncomeSources(CancellationToken ct) => budget.IncomeSourcesAsync(ct);

    [HttpPost("income-sources")]
    public Task<IncomeSourceDto> CreateIncomeSource([FromBody] IncomeSourceWriteRequest request, CancellationToken ct) =>
        budget.CreateIncomeSourceAsync(request, ct);

    [HttpPut("income-sources/{id:guid}")]
    public Task<IncomeSourceDto> UpdateIncomeSource(Guid id, [FromBody] IncomeSourceWriteRequest request, CancellationToken ct) =>
        budget.UpdateIncomeSourceAsync(id, request, ct);

    [HttpDelete("income-sources/{id:guid}")]
    public async Task<IActionResult> DeleteIncomeSource(Guid id, CancellationToken ct)
    {
        await budget.DeleteIncomeSourceAsync(id, ct);
        return NoContent();
    }

    [HttpGet("allocation-plans")]
    public Task<IReadOnlyList<AllocationPlanDto>> AllocationPlans(CancellationToken ct) => budget.AllocationPlansAsync(ct);

    [HttpPost("allocation-plans")]
    public Task<AllocationPlanDto> CreateAllocationPlan([FromBody] AllocationPlanWriteRequest request, CancellationToken ct) =>
        budget.UpsertAllocationPlanAsync(null, request, ct);

    [HttpPut("allocation-plans/{id:guid}")]
    public Task<AllocationPlanDto> UpdateAllocationPlan(Guid id, [FromBody] AllocationPlanWriteRequest request, CancellationToken ct) =>
        budget.UpsertAllocationPlanAsync(id, request, ct);

    [HttpGet("allocation-plans/{source}")]
    public Task<IReadOnlyList<AllocationLineDto>> Plan(string source, CancellationToken ct) =>
        budget.AllocationPlanBySourceAsync(source, ct);

    [HttpPost("income-receipts/{source}/preview")]
    public Task<IncomePreviewDto> IncomePreview(string source, [FromBody] DateRequest request, CancellationToken ct) =>
        budget.PreviewIncomeAsync(source, request.Date, ct);

    [HttpPost("income-receipts/{source}/confirm")]
    public async Task<IActionResult> IncomeConfirm(string source, [FromBody] DateRequest request, CancellationToken ct)
    {
        await budget.ConfirmIncomeAsync(source, request.Date, ct);
        return Ok();
    }

    [HttpPost("actual-charges")]
    public async Task<IActionResult> Charge([FromBody] ChargeRequest request, CancellationToken ct)
    {
        await budget.RecordActualChargeAsync(request.Key, request.Amount, request.AsOf, ct);
        return Ok();
    }

    // Subscriptions, Recurring, Family, Calendar, Rules
    [HttpGet("subscriptions")]
    public Task<IReadOnlyList<SubscriptionDto>> Subscriptions(CancellationToken ct) => budget.SubscriptionsAsync(ct);

    [HttpPost("subscriptions")]
    public Task<SubscriptionDto> CreateSubscription([FromBody] SubscriptionWriteRequest request, CancellationToken ct) =>
        budget.CreateSubscriptionAsync(request, ct);

    [HttpPut("subscriptions/{id:guid}")]
    public Task<SubscriptionDto> UpdateSubscription(Guid id, [FromBody] SubscriptionWriteRequest request, CancellationToken ct) =>
        budget.UpdateSubscriptionAsync(id, request, ct);

    [HttpDelete("subscriptions/{id:guid}")]
    public async Task<IActionResult> DeleteSubscription(Guid id, CancellationToken ct)
    {
        await budget.DeleteSubscriptionAsync(id, ct);
        return NoContent();
    }

    [HttpGet("recurring")]
    public Task<IReadOnlyList<RecurringItemDto>> Recurring(CancellationToken ct) => budget.RecurringAsync(ct);

    [HttpPost("recurring")]
    public Task<RecurringItemDto> CreateRecurring([FromBody] RecurringItemWriteRequest request, CancellationToken ct) =>
        budget.CreateRecurringAsync(request, ct);

    [HttpDelete("recurring/{id:guid}")]
    public async Task<IActionResult> DeleteRecurring(Guid id, CancellationToken ct)
    {
        await budget.DeleteRecurringAsync(id, ct);
        return NoContent();
    }

    [HttpGet("family-support")]
    public Task<IReadOnlyList<FamilySupportDto>> Family(CancellationToken ct) => budget.FamilyAsync(ct);

    [HttpPost("family-recipients")]
    public Task<FamilyLineDto> CreateFamilyRecipient([FromBody] FamilyRecipientWriteRequest request, CancellationToken ct) =>
        budget.CreateFamilyRecipientAsync(request, ct);

    [HttpPut("family-support/{id:guid}")]
    public async Task<IActionResult> UpdateFamilyLine(Guid id, [FromBody] FamilyLineWriteRequest request, CancellationToken ct)
    {
        await budget.UpdateFamilyRecipientAsync(id, request.Amount, request.Purpose, ct);
        return Ok();
    }

    [HttpDelete("family-recipients/{id:guid}")]
    public async Task<IActionResult> DeleteFamilyRecipient(Guid id, CancellationToken ct)
    {
        await budget.DeleteFamilyRecipientAsync(id, ct);
        return NoContent();
    }

    [HttpGet("calendar")]
    public Task<IReadOnlyList<CalendarItemDto>> Calendar([FromQuery] int year, [FromQuery] int month, CancellationToken ct) =>
        budget.CalendarAsync(year, month, ct);

    [HttpGet("rules")]
    public Task<IReadOnlyList<RuleDto>> Rules(CancellationToken ct) => budget.RulesAsync(ct);

    [HttpGet("violations")]
    public Task<IReadOnlyList<ViolationDto>> Violations(CancellationToken ct) => budget.ViolationsAsync(ct);
}

public sealed record QuickPreviewRequest(string? Text, TransactionWriteRequest? Detailed);
public sealed record DateRequest(DateOnly Date);
public sealed record ChargeRequest(string Key, decimal Amount, DateOnly AsOf);
public sealed record BudgetLineWriteRequest(decimal Amount);
public sealed record FamilyLineWriteRequest(decimal Amount, string Purpose);
public sealed record CsvImportRequest(string Csv);
