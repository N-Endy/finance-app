using FinanceOS.Application.Abstractions;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using FinanceOS.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceOS.Infrastructure.Services;

public sealed class TenantAccessor(
    FinanceDbContext db,
    ITenantContext tenantContext,
    ICurrentUser? currentUser = null)
{
    public async Task<Owner?> GetAuthenticatedOwnerAsync(CancellationToken ct)
    {
        if (currentUser?.UserId is { } uid)
        {
            return await db.Owners.SingleOrDefaultAsync(o => o.Id == uid, ct);
        }

        return null;
    }

    public async Task<Owner> RequireAuthenticatedOwnerAsync(CancellationToken ct)
    {
        var user = await GetAuthenticatedOwnerAsync(ct)
                   ?? throw new DomainException("Sign in required.");
        EnsureContext(user, user.Id);
        return user;
    }

    public async Task<Owner> RequireTenantOwnerAsync(CancellationToken ct)
    {
        var user = await GetAuthenticatedOwnerAsync(ct)
                   ?? throw new DomainException("Sign in required.");

        if (user.ActiveWorkspaceId is { } wsId)
        {
            var ws = await db.HouseholdWorkspaces.AsNoTracking().SingleOrDefaultAsync(w => w.Id == wsId, ct);
            if (ws is not null && ws.PrimaryOwnerId != user.Id)
            {
                var primary = await db.Owners.SingleOrDefaultAsync(o => o.Id == ws.PrimaryOwnerId, ct);
                if (primary is not null)
                {
                    EnsureContext(user, primary.Id);
                    return primary;
                }
            }
        }

        EnsureContext(user, user.Id);
        return user;
    }

    public void SetTenant(Guid authUserId, Guid tenantOwnerId) =>
        tenantContext.SetContext(authUserId, tenantOwnerId);

    public Task AuditAsync(Guid ownerId, string action, string entity, Guid? entityId, string details, CancellationToken ct)
    {
        var actor = currentUser?.DisplayName ?? "owner";
        db.AuditLogs.Add(new AuditLog
        {
            OwnerId = ownerId,
            Actor = actor,
            Action = action,
            Entity = entity,
            EntityId = entityId,
            Details = details
        });
        return Task.CompletedTask;
    }

    private void EnsureContext(Owner user, Guid tenantId)
    {
        if (tenantContext.TenantOwnerId != tenantId || tenantContext.AuthenticatedUserId != user.Id)
        {
            tenantContext.SetContext(user.Id, tenantId);
        }
    }
}
