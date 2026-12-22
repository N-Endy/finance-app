using System.Security.Claims;
using FinanceOS.Application.Contracts;
using FinanceOS.Domain.Entities;
using FinanceOS.Infrastructure.Data;
using FinanceOS.Infrastructure.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FinanceOS.Api.Controllers;

[ApiController]
[Route("api/v1/auth")]
[ServiceFilter(typeof(DomainExceptionFilter))]
public sealed class AuthController(AuthService auth) : ControllerBase
{
    [HttpGet("me")]
    public async Task<ActionResult<AuthStatusDto>> Me(CancellationToken ct) =>
        Ok(await auth.StatusAsync(User.Identity?.IsAuthenticated == true, ct));

    [HttpPost("setup")]
    [EnableRateLimiting("login")]
    public async Task<ActionResult<AuthStatusDto>> Setup([FromBody] SetupRequest request, CancellationToken ct)
    {
        var owner = await auth.SetupAsync(request, ct);
        await SignIn(owner);
        return Ok(new AuthStatusDto(false, true, owner.DisplayName, owner.Email, owner.BaseCurrency.Value, owner.OnboardingCompleted));
    }

    [HttpPost("register")]
    [EnableRateLimiting("login")]
    public async Task<ActionResult<AuthStatusDto>> Register([FromBody] RegisterRequest request, CancellationToken ct)
    {
        var owner = await auth.RegisterAsync(request, ct);
        await SignIn(owner);
        return Ok(new AuthStatusDto(false, true, owner.DisplayName, owner.Email, owner.BaseCurrency.Value, owner.OnboardingCompleted));
    }

    [HttpPost("login")]
    [EnableRateLimiting("login")]
    public async Task<ActionResult<AuthStatusDto>> Login([FromBody] LoginRequest request, CancellationToken ct)
    {
        var owner = await auth.LoginAsync(request, ct);
        await SignIn(owner);
        return Ok(new AuthStatusDto(false, true, owner.DisplayName, owner.Email, owner.BaseCurrency.Value, owner.OnboardingCompleted));
    }

    [Authorize]
    [HttpPost("change-password")]
    [EnableRateLimiting("login")]
    public async Task<IActionResult> ChangePassword([FromBody] ChangePasswordRequest request, CancellationToken ct)
    {
        await auth.ChangePasswordAsync(request, ct);
        return Ok(new { ok = true, message = "Password updated successfully." });
    }

    [Authorize]
    [HttpPost("logout")]
    public async Task<IActionResult> Logout()
    {
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        return Ok();
    }

    private async Task SignIn(Owner owner)
    {
        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, owner.Id.ToString()),
            new Claim(ClaimTypes.Name, owner.DisplayName),
            new Claim(ClaimTypes.Email, owner.Email)
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        await HttpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    }
}

[ApiController]
[Authorize]
[Route("api/v1/onboarding")]
[ServiceFilter(typeof(DomainExceptionFilter))]
public sealed class OnboardingController(AuthService auth) : ControllerBase
{
    [HttpGet("templates")]
    [AllowAnonymous]
    public IActionResult Templates() => Ok(TemplateEngine.AvailableTemplates);

    [HttpPost("apply")]
    public async Task<ActionResult<AuthStatusDto>> Apply([FromBody] ApplyOnboardingRequest request, CancellationToken ct)
    {
        var owner = await auth.ApplyOnboardingAsync(request, ct);
        return Ok(new AuthStatusDto(false, true, owner.DisplayName, owner.Email, owner.BaseCurrency.Value, owner.OnboardingCompleted));
    }
}
