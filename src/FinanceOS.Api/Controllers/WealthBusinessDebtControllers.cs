using FinanceOS.Application.Contracts;
using FinanceOS.Domain.Entities;
using FinanceOS.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FinanceOS.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
[ServiceFilter(typeof(DomainExceptionFilter))]
public sealed class WealthController(WealthService wealth) : ControllerBase
{
    [HttpGet("goals")]
    public Task<IReadOnlyList<GoalDto>> Goals(CancellationToken ct) => wealth.GoalsAsync(ct);

    [HttpPost("goals")]
    public Task<GoalDto> CreateGoal([FromBody] CreateGoalRequest request, CancellationToken ct) =>
        wealth.CreateGoalAsync(request, ct);

    [HttpPut("goals/{id:guid}")]
    public async Task<IActionResult> UpdateGoal(Guid id, [FromBody] UpdateGoalRequest request, CancellationToken ct)
    {
        await wealth.UpdateGoalAsync(id, request, ct);
        return Ok();
    }

    [HttpDelete("goals/{id:guid}")]
    public async Task<IActionResult> DeleteGoal(Guid id, CancellationToken ct)
    {
        await wealth.DeleteGoalAsync(id, ct);
        return NoContent();
    }

    [HttpGet("holdings")]
    public Task<IReadOnlyList<HoldingDto>> Holdings(CancellationToken ct) => wealth.HoldingsAsync(ct);

    [HttpPost("holdings")]
    public Task<HoldingDto> CreateHolding([FromBody] CreateHoldingRequest request, CancellationToken ct) =>
        wealth.CreateHoldingAsync(request, ct);

    [HttpPost("holdings/{id:guid}")]
    public async Task<IActionResult> UpdateHolding(Guid id, [FromBody] HoldingUpdateRequest request, CancellationToken ct)
    {
        await wealth.UpdateHoldingAsync(id, request.Amount, request.Provenance, request.AsOf, ct);
        return Ok();
    }

    [HttpPut("holdings/{slugOrId}/valuation")]
    public Task<HoldingDto> UpdateHoldingValuation(string slugOrId, [FromBody] HoldingValuationUpdateRequest request, CancellationToken ct) =>
        wealth.UpdateHoldingValuationAsync(slugOrId, request, ct);

    [HttpDelete("holdings/{id:guid}")]
    public async Task<IActionResult> DeleteHolding(Guid id, CancellationToken ct)
    {
        await wealth.DeleteHoldingAsync(id, ct);
        return NoContent();
    }

    [HttpGet("fixed-assets")]
    public Task<IReadOnlyList<FixedAssetDto>> FixedAssets(CancellationToken ct) => wealth.FixedAssetsAsync(ct);

    [HttpPost("fixed-assets")]
    public Task<FixedAssetDto> CreateFixedAsset([FromBody] FixedAssetWriteRequest request, CancellationToken ct) =>
        wealth.CreateFixedAssetAsync(request, ct);

    [HttpPut("fixed-assets/{id:guid}")]
    public async Task<IActionResult> UpdateFixedAsset(Guid id, [FromBody] FixedAssetWriteRequest request, CancellationToken ct)
    {
        await wealth.UpdateFixedAssetAsync(id, request, ct);
        return Ok();
    }

    [HttpDelete("fixed-assets/{id:guid}")]
    public async Task<IActionResult> DeleteFixedAsset(Guid id, CancellationToken ct)
    {
        await wealth.DeleteFixedAssetAsync(id, ct);
        return NoContent();
    }

    [HttpGet("exchange-rates")]
    public Task<IReadOnlyList<ExchangeRateDto>> Rates(CancellationToken ct) => wealth.ExchangeRatesAsync(ct);

    [HttpPost("exchange-rates")]
    public async Task<IActionResult> AddRate([FromBody] ExchangeRateWriteRequest request, CancellationToken ct)
    {
        await wealth.AddExchangeRateAsync(request.From, request.To, request.Rate, request.AsOf, request.Source, ct);
        return Ok();
    }

    [HttpPost("exchange-rates/sync")]
    public Task<IReadOnlyList<ExchangeRateDto>> SyncRates([FromBody] SyncRatesRequest? request, CancellationToken ct) =>
        wealth.SyncRatesAsync(request, ct);

    [HttpGet("pension")]
    public Task<PensionDto> Pension(CancellationToken ct) => wealth.PensionAsync(ct);

    [HttpPut("pension")]
    public async Task<IActionResult> UpdatePension([FromBody] PensionWriteRequest request, CancellationToken ct)
    {
        await wealth.UpdatePensionAsync(request.Balance, request.Employee, request.Employer, request.RetirementAge, ct);
        return Ok();
    }

    [HttpGet("retirement")]
    public Task<RetirementDto> Retirement(CancellationToken ct) => wealth.RetirementAsync(ct);

    [HttpPut("retirement")]
    public async Task<IActionResult> UpdateRetirement([FromBody] RetirementAssumption request, CancellationToken ct)
    {
        await wealth.UpdateRetirementAsync(request, ct);
        return Ok();
    }
}

[ApiController]
[Authorize]
[Route("api/v1")]
[ServiceFilter(typeof(DomainExceptionFilter))]
public sealed class BusinessAndDebtController(
    BusinessTaxService business,
    DebtService debt) : ControllerBase
{
    [HttpGet("businesses")]
    public Task<IReadOnlyList<BusinessDto>> Businesses(CancellationToken ct) => business.BusinessesAsync(ct);

    [HttpGet("business")]
    public async Task<ActionResult<BusinessDto>> PrimaryBusiness(CancellationToken ct)
    {
        var biz = await business.PrimaryBusinessAsync(ct);
        if (biz is null) return NoContent();
        return Ok(biz);
    }

    [HttpGet("businesses/{slug}")]
    public async Task<ActionResult<BusinessDto>> BusinessBySlug(string slug, CancellationToken ct)
    {
        var biz = await business.BusinessBySlugAsync(slug, ct);
        if (biz is null) return NotFound(new { error = $"Business '{slug}' was not found." });
        return Ok(biz);
    }

    [HttpPost("businesses")]
    public Task<BusinessDto> CreateBusiness([FromBody] BusinessWriteRequest request, CancellationToken ct) =>
        business.CreateBusinessAsync(request, ct);

    [HttpDelete("businesses/{slug}")]
    public async Task<IActionResult> DeleteBusiness(string slug, CancellationToken ct)
    {
        await business.DeleteBusinessAsync(slug, ct);
        return NoContent();
    }

    [HttpPut("businesses/{slug}/split")]
    public async Task<IActionResult> SplitBusiness(string slug, [FromBody] SplitRequest request, CancellationToken ct)
    {
        await business.UpdateBusinessSplitAsync(slug, request.ReinvestPercent, request.PersonalPercent, ct);
        return Ok();
    }

    [HttpPost("businesses/{slug}/transactions")]
    public Task<BusinessDto> LogBusinessTransaction(string slug, [FromBody] BusinessTransactionRequest request, CancellationToken ct) =>
        business.LogBusinessTransactionAsync(slug, request, ct);

    [HttpPut("businesses/{slug}/baseline-line")]
    public Task<BusinessDto> UpdateBusinessBaselineLine(string slug, [FromBody] BusinessBaselineLineRequest request, CancellationToken ct) =>
        business.UpdateBusinessBaselineLineAsync(slug, request, ct);

    [HttpPut("businesses/{slug}/baseline")]
    public Task<BusinessDto> UpdateBusinessBaseline(string slug, [FromBody] List<BusinessBaselineLineRequest> request, CancellationToken ct) =>
        business.UpdateBusinessBaselineAsync(slug, request, ct);

    [HttpGet("business/tax-reserve")]
    public Task<TaxReserveStatusDto> GetTaxReserveStatus(CancellationToken ct) =>
        business.GetTaxReserveStatusAsync(ct);

    [HttpPut("business/tax-reserve")]
    public Task<TaxReserveStatusDto> UpdateTaxSettings([FromBody] UpdateTaxSettingsRequest request, CancellationToken ct) =>
        business.UpdateTaxSettingsAsync(request, ct);

    // Debt & Receivables
    [HttpGet("liabilities")]
    public Task<IReadOnlyList<LiabilityDto>> Liabilities(CancellationToken ct) => debt.LiabilitiesAsync(ct);

    [HttpPost("liabilities")]
    public Task<LiabilityDto> CreateLiability([FromBody] LiabilityWriteRequest request, CancellationToken ct) =>
        debt.CreateLiabilityAsync(request, ct);

    [HttpPut("liabilities/{id:guid}")]
    public async Task<IActionResult> UpdateLiability(Guid id, [FromBody] LiabilityBalanceUpdateRequest request, CancellationToken ct)
    {
        await debt.UpdateLiabilityAsync(id, request.Balance, ct);
        return Ok();
    }

    [HttpDelete("liabilities/{id:guid}")]
    public async Task<IActionResult> DeleteLiability(Guid id, CancellationToken ct)
    {
        await debt.DeleteLiabilityAsync(id, ct);
        return NoContent();
    }

    [HttpGet("counterparty-loans")]
    public Task<IReadOnlyList<CounterpartyLoanDto>> CounterpartyLoans(CancellationToken ct) => debt.CounterpartyLoansAsync(ct);

    [HttpPost("counterparty-loans")]
    public Task<CounterpartyLoanDto> CreateCounterpartyLoan([FromBody] CounterpartyLoanWriteRequest request, CancellationToken ct) =>
        debt.CreateCounterpartyLoanAsync(request, ct);

    [HttpPut("counterparty-loans/{id:guid}")]
    public async Task<IActionResult> UpdateCounterpartyLoan(Guid id, [FromBody] CounterpartyLoanUpdateRequest request, CancellationToken ct)
    {
        await debt.UpdateCounterpartyLoanAsync(id, request.BalanceRemaining, request.Status, ct);
        return Ok();
    }

    [HttpGet("debt/payoff-simulation")]
    public Task<DebtPayoffSimulationDto> SimulateDebtPayoff([FromQuery] decimal extraMonthly = 0, CancellationToken ct = default) =>
        debt.SimulateDebtPayoffAsync(extraMonthly, ct);
}

public sealed record HoldingUpdateRequest(decimal Amount, string Provenance, DateOnly AsOf);
public sealed record ExchangeRateWriteRequest(string From, string To, decimal Rate, DateOnly AsOf, string Source);
public sealed record PensionWriteRequest(decimal? Balance, decimal? Employee, decimal? Employer, int? RetirementAge);
public sealed record SplitRequest(int ReinvestPercent, int PersonalPercent);
public sealed record LiabilityBalanceUpdateRequest(decimal Balance);
public sealed record CounterpartyLoanUpdateRequest(decimal BalanceRemaining, string Status);
