using FinanceOS.Application.Abstractions;

namespace FinanceOS.Infrastructure.Services;

public sealed class TenantContext : ITenantContext
{
    public Guid? AuthenticatedUserId { get; private set; }
    public Guid? TenantOwnerId { get; private set; }

    public void SetContext(Guid authenticatedUserId, Guid tenantOwnerId)
    {
        AuthenticatedUserId = authenticatedUserId;
        TenantOwnerId = tenantOwnerId;
    }

    public void Clear()
    {
        AuthenticatedUserId = null;
        TenantOwnerId = null;
    }
}
