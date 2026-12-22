using System.Security.Cryptography;
using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using FinanceOS.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace FinanceOS.Infrastructure.Services;

public sealed class HouseholdService(
    FinanceDbContext db,
    TenantAccessor tenant)
{
    public async Task<HouseholdWorkspaceDto> GetWorkspaceAsync(CancellationToken ct)
    {
        var user = await tenant.RequireAuthenticatedOwnerAsync(ct);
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
                var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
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
                db.HouseholdMembers.Add(new HouseholdMember
                {
                    WorkspaceId = newWsId,
                    UserId = user.Id,
                    Role = "Owner",
                    JoinedAtUtc = DateTime.UtcNow
                });
                user.ActiveWorkspaceId = ws.Id;
                await db.SaveChangesAsync(ct);
                ws = await db.HouseholdWorkspaces.Include(w => w.Members).SingleAsync(w => w.Id == newWsId, ct);
            }
            else
            {
                user.ActiveWorkspaceId = ws.Id;
                await db.SaveChangesAsync(ct);
            }
        }

        var memberUserIds = ws.Members.Select(m => m.UserId).Distinct().ToList();
        var memberUsers = await db.Owners.AsNoTracking().Where(o => memberUserIds.Contains(o.Id)).ToDictionaryAsync(o => o.Id, ct);

        var memberDtos = ws.Members.Select(m =>
        {
            var u = memberUsers.GetValueOrDefault(m.UserId);
            return new HouseholdMemberDto(m.UserId, u?.DisplayName ?? "Member", u?.Email ?? "", m.Role, m.JoinedAtUtc);
        }).ToList();

        var primary = await db.Owners.AsNoTracking().SingleOrDefaultAsync(o => o.Id == ws.PrimaryOwnerId, ct) ?? user;
        var myRole = ws.PrimaryOwnerId == user.Id ? "Owner" : (ws.Members.FirstOrDefault(m => m.UserId == user.Id)?.Role ?? "Member");

        return new HouseholdWorkspaceDto(
            ws.Id, ws.Name, primary.BaseCurrency.Value, myRole, memberDtos,
            myRole == "Owner" ? ws.InviteToken : null);
    }

    public async Task<HouseholdInviteResultDto> CreateInviteAsync(string? role, CancellationToken ct)
    {
        var user = await tenant.RequireAuthenticatedOwnerAsync(ct);
        var wsDto = await GetWorkspaceAsync(ct);
        var ws = await db.HouseholdWorkspaces.SingleAsync(w => w.Id == wsDto.Id, ct);

        if (ws.PrimaryOwnerId != user.Id)
        {
            throw new DomainException("Only the household owner can generate invite links.");
        }

        ws.InviteToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        ws.InviteExpiresAtUtc = DateTime.UtcNow.AddDays(7);
        await db.SaveChangesAsync(ct);

        return new HouseholdInviteResultDto(ws.InviteToken, $"/join?token={ws.InviteToken}", ws.InviteExpiresAtUtc.Value);
    }

    public async Task<HouseholdJoinResultDto> JoinAsync(HouseholdJoinRequest request, CancellationToken ct)
    {
        var user = await tenant.RequireAuthenticatedOwnerAsync(ct);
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
            db.HouseholdMembers.Add(new HouseholdMember
            {
                WorkspaceId = ws.Id,
                UserId = user.Id,
                Role = "Partner",
                JoinedAtUtc = DateTime.UtcNow
            });
        }

        user.ActiveWorkspaceId = ws.Id;
        await tenant.AuditAsync(ws.PrimaryOwnerId, "join", "HouseholdWorkspace", ws.Id, $"{user.DisplayName} ({user.Email}) joined the household.", ct);
        await db.SaveChangesAsync(ct);

        return new HouseholdJoinResultDto(true, $"Successfully joined {ws.Name}! Joint ledger transparency is now active.");
    }

    public async Task<bool> RemoveMemberAsync(Guid targetUserId, CancellationToken ct)
    {
        var user = await tenant.RequireAuthenticatedOwnerAsync(ct);
        if (user.ActiveWorkspaceId is not { } wsId)
        {
            throw new DomainException("You are not part of any household workspace.");
        }

        var ws = await db.HouseholdWorkspaces.Include(w => w.Members).SingleOrDefaultAsync(w => w.Id == wsId, ct)
                 ?? throw new DomainException("Household workspace not found.");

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
        if (targetOwner is not null) targetOwner.ActiveWorkspaceId = null;

        await tenant.AuditAsync(ws.PrimaryOwnerId, "leave", "HouseholdWorkspace", ws.Id, $"Member {targetUserId} left or was removed.", ct);
        await db.SaveChangesAsync(ct);
        return true;
    }
}
