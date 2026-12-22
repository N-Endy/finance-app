using System.Text;
using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Infrastructure.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FinanceOS.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1")]
[ServiceFilter(typeof(DomainExceptionFilter))]
public sealed class InsightsAndWorkspaceController(
    ForecastInsightsService insights,
    HouseholdService household,
    AssistantService assistant,
    DataPortabilityService portability,
    AuthService auth) : ControllerBase
{
    [HttpGet("dashboard")]
    public Task<DashboardDto> Dashboard(CancellationToken ct) => insights.DashboardAsync(ct);

    [HttpGet("explain/{metric}")]
    public Task<ExplainDto> Explain(string metric, CancellationToken ct) => insights.ExplainAsync(metric, ct);

    [HttpGet("money-map")]
    public Task<IReadOnlyList<MoneyMapNodeDto>> Map(CancellationToken ct) => insights.MoneyMapAsync(ct);

    [HttpGet("spending-velocity")]
    public Task<SpendingVelocityDto> SpendingVelocity(CancellationToken ct) => insights.GetSpendingVelocityAsync(ct);

    [HttpGet("budget/velocity-radar")]
    public Task<BurnVelocityRadarDto> VelocityRadar(CancellationToken ct) => insights.GetBurnVelocityRadarAsync(ct);

    [HttpGet("forecast/cash-flow")]
    public Task<CashFlowForecastDto> CashFlowForecast(CancellationToken ct) => insights.GetCashFlowForecastAsync(ct);

    [HttpGet("actions")]
    public Task<IReadOnlyList<ActionDto>> Actions(CancellationToken ct) => insights.ActionsAsync(ct);

    [HttpPost("actions/{id:guid}/complete")]
    public async Task<IActionResult> Complete(Guid id, CancellationToken ct)
    {
        await insights.ResolveActionAsync(id, ActionState.Completed, ct);
        return Ok();
    }

    [HttpPost("actions/{id:guid}/skip")]
    public async Task<IActionResult> Skip(Guid id, CancellationToken ct)
    {
        await insights.ResolveActionAsync(id, ActionState.Skipped, ct);
        return Ok();
    }

    [HttpPost("actions/{id:guid}/snooze")]
    public async Task<IActionResult> Snooze(Guid id, CancellationToken ct)
    {
        await insights.ResolveActionAsync(id, ActionState.Snoozed, ct);
        return Ok();
    }

    [HttpGet("alerts")]
    public Task<IReadOnlyList<AlertDto>> Alerts(CancellationToken ct) => insights.AlertsAsync(ct);

    [HttpGet("reports/{name}")]
    public Task<ReportDto> Report(string name, [FromQuery] DateOnly from, [FromQuery] DateOnly to, CancellationToken ct) =>
        insights.ReportAsync(name, from, to, ct);

    [HttpGet("settings")]
    public Task<SettingsDto> Settings(CancellationToken ct) => insights.SettingsAsync(ct);

    [HttpPut("settings")]
    public async Task<IActionResult> UpdateSettings([FromBody] UpdateSettingsRequest request, CancellationToken ct)
    {
        await insights.UpdateSettingsAsync(request, ct);
        return Ok();
    }

    // AI Co-Pilot & Grounded Assistant
    [HttpPost("assistant")]
    [EnableRateLimiting("assistant")]
    public Task<AssistantResponseDto> Ask([FromBody] AssistantRequest request, CancellationToken ct) =>
        assistant.AskAsync(request.Message, ct);

    [HttpGet("budget/ai-recommendation")]
    public Task<AiPaydayAllocationPlanDto> RecommendPaydayAllocation(CancellationToken ct) =>
        assistant.RecommendPaydayAllocationsAsync(ct);

    [HttpPost("transactions/ai-parse")]
    public Task<NaturalLanguageParseResultDto> ParseNaturalLanguageEntry([FromBody] NaturalLanguageParseRequest request, CancellationToken ct) =>
        assistant.ParseNaturalLanguageEntryAsync(request, ct);

    // Household Collaboration
    [HttpGet("household")]
    public Task<HouseholdWorkspaceDto> GetHouseholdWorkspace(CancellationToken ct) => household.GetWorkspaceAsync(ct);

    [HttpPost("household/invite")]
    public Task<HouseholdInviteResultDto> CreateHouseholdInvite([FromBody] HouseholdInviteRequest request, CancellationToken ct) =>
        household.CreateInviteAsync(request.Role, ct);

    [HttpPost("household/join")]
    public Task<HouseholdJoinResultDto> JoinHousehold([FromBody] HouseholdJoinRequest request, CancellationToken ct) =>
        household.JoinAsync(request, ct);

    [HttpDelete("household/members/{userId:guid}")]
    public async Task<IActionResult> RemoveHouseholdMember(Guid userId, CancellationToken ct)
    {
        await household.RemoveMemberAsync(userId, ct);
        return Ok(new { success = true });
    }

    // Exports & Data Lifecycle
    [HttpGet("exports/{format}")]
    public async Task<IActionResult> Export(string format, CancellationToken ct)
    {
        var file = await portability.ExportAsync(format, ct);
        return File(file.Content, file.ContentType, file.FileName);
    }

    [HttpGet("data/export")]
    public async Task<IActionResult> ExportData(CancellationToken ct)
    {
        var json = await portability.ExportDataJsonAsync(ct);
        return File(Encoding.UTF8.GetBytes(json), "application/json", "financeos-export.json");
    }

    [HttpPost("data/reset-workspace")]
    public async Task<IActionResult> ResetWorkspace(CancellationToken ct)
    {
        await auth.ResetWorkspaceAsync(ct);
        return Ok(new { ok = true, message = "Workspace reset to fresh onboarding state." });
    }

    [HttpDelete("data")]
    public async Task<IActionResult> ClearFigures(CancellationToken ct)
    {
        await auth.ClearEnteredFiguresAsync(ct);
        return Ok();
    }

    [HttpDelete("data/account")]
    public async Task<IActionResult> DeleteAccount(CancellationToken ct)
    {
        await auth.DeleteAuthenticatedAccountAsync(ct);
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Ok();
    }
}
