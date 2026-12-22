using FinanceOS.Infrastructure.Services;
using Microsoft.AspNetCore.Http;

namespace FinanceOS.Api.Services;

/// <summary>
/// Resolves the authenticated user and active household tenant owner on every authenticated request,
/// populating ITenantContext before any controller or EF Core query executes.
/// </summary>
public sealed class TenantResolutionMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, TenantAccessor tenant)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var user = await tenant.GetAuthenticatedOwnerAsync(context.RequestAborted);
            if (user is not null)
            {
                await tenant.RequireTenantOwnerAsync(context.RequestAborted);
            }
        }

        await next(context);
    }
}
