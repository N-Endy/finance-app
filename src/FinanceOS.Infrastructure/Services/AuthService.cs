using FinanceOS.Application.Contracts;
using FinanceOS.Domain;
using FinanceOS.Domain.Entities;
using FinanceOS.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace FinanceOS.Infrastructure.Services;

public sealed class AuthService(
    FinanceDbContext db,
    IPasswordHasher<Owner> passwords,
    TenantAccessor tenant,
    AccountMetricsHelper metrics)
{
    public async Task<AuthStatusDto> StatusAsync(bool authenticated, CancellationToken ct)
    {
        var user = authenticated ? await tenant.GetAuthenticatedOwnerAsync(ct) : null;
        var anyOwner = await db.Owners.AnyAsync(ct);

        string baseCurrency = "USD";
        if (user is not null)
        {
            var effective = await tenant.RequireTenantOwnerAsync(ct);
            baseCurrency = effective.BaseCurrency.Value;
        }

        return new AuthStatusDto(
            !anyOwner,
            authenticated && user is not null,
            user?.DisplayName,
            user?.Email,
            baseCurrency,
            user?.OnboardingCompleted ?? false);
    }

    public Task<Owner> SetupAsync(SetupRequest request, CancellationToken ct) =>
        CreateUserAsync(request.DisplayName, request.Email, request.Password, request.BaseCurrency, request.Archetype, "setup", ct);

    public Task<Owner> RegisterAsync(RegisterRequest request, CancellationToken ct) =>
        CreateUserAsync(request.DisplayName, request.Email, request.Password, request.BaseCurrency, request.Archetype, "register", ct);

    public async Task<Owner> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrWhiteSpace(request.Password))
        {
            throw new DomainException("Email or password is wrong.");
        }

        var email = request.Email.Trim().ToLowerInvariant();
        var owner = await db.Owners.SingleOrDefaultAsync(x => x.Email == email, ct)
                    ?? throw new DomainException("Email or password is wrong.");

        var result = passwords.VerifyHashedPassword(owner, owner.PasswordHash, request.Password);
        if (result == PasswordVerificationResult.Failed)
        {
            throw new DomainException("Email or password is wrong.");
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
        {
            owner.PasswordHash = passwords.HashPassword(owner, request.Password);
            await db.SaveChangesAsync(ct);
        }

        return owner;
    }

    public async Task ChangePasswordAsync(ChangePasswordRequest request, CancellationToken ct)
    {
        var user = await tenant.RequireAuthenticatedOwnerAsync(ct);
        var verify = passwords.VerifyHashedPassword(user, user.PasswordHash, request.CurrentPassword ?? "");
        if (verify == PasswordVerificationResult.Failed)
        {
            throw new DomainException("Current password is incorrect.");
        }

        if (string.IsNullOrWhiteSpace(request.NewPassword) || request.NewPassword.Length < 10)
        {
            throw new DomainException("Choose a new password of at least 10 characters.");
        }

        user.PasswordHash = passwords.HashPassword(user, request.NewPassword);
        await tenant.AuditAsync(user.Id, "change-password", "Owner", user.Id, "Password updated.", ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task<Owner> ApplyOnboardingAsync(ApplyOnboardingRequest request, CancellationToken ct)
    {
        var owner = await tenant.RequireTenantOwnerAsync(ct);
        var ccy = TemplateEngine.ParseCurrency(request.BaseCurrency, owner.BaseCurrency);
        await TemplateEngine.ApplyTemplateAsync(db, owner, request.TemplateKey, ccy, request.InitialBalance, request.PrimaryAccountName, ct);
        await tenant.AuditAsync(owner.Id, "onboarding", "Owner", owner.Id, $"Applied onboarding template {request.TemplateKey} ({ccy}).", ct);
        await db.SaveChangesAsync(ct);
        return owner;
    }

    public async Task ResetWorkspaceAsync(CancellationToken ct)
    {
        var user = await tenant.RequireAuthenticatedOwnerAsync(ct);
        var effective = await tenant.RequireTenantOwnerAsync(ct);
        if (effective.Id != user.Id)
        {
            throw new DomainException("Only the primary workspace owner can reset the workspace. Leave the household first to reset your personal workspace.");
        }

        await metrics.ClearOwnerDataAsync(effective.Id, ct);
        effective.Archetype = null;
        effective.OnboardingCompleted = false;
        await tenant.AuditAsync(effective.Id, "reset-workspace", "Owner", effective.Id, "Cleared workspace and reset onboarding.", ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task ClearEnteredFiguresAsync(CancellationToken ct)
    {
        var user = await tenant.RequireAuthenticatedOwnerAsync(ct);
        var effective = await tenant.RequireTenantOwnerAsync(ct);
        if (effective.Id != user.Id)
        {
            throw new DomainException("Only the primary workspace owner can clear ledger data.");
        }

        var archetype = string.IsNullOrWhiteSpace(effective.Archetype) ? "blank" : effective.Archetype;
        await metrics.ClearOwnerDataAsync(effective.Id, ct);
        await TemplateEngine.ApplyTemplateAsync(db, effective, archetype, effective.BaseCurrency, 0, null, ct);
        await tenant.AuditAsync(effective.Id, "clear-figures", "Owner", effective.Id, $"Cleared figures and reinitialized '{archetype}' structure.", ct);
        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteAuthenticatedAccountAsync(CancellationToken ct)
    {
        // Strictly delete ONLY the authenticated caller's own account and personal data, never a partner's workspace.
        var caller = await tenant.RequireAuthenticatedOwnerAsync(ct);

        await metrics.ClearOwnerDataAsync(caller.Id, ct);

        var auditLogs = await db.AuditLogs.Where(a => a.OwnerId == caller.Id).ToListAsync(ct);
        if (auditLogs.Count > 0) db.AuditLogs.RemoveRange(auditLogs);

        var ownedWorkspaces = await db.HouseholdWorkspaces.Include(w => w.Members)
            .Where(w => w.PrimaryOwnerId == caller.Id)
            .ToListAsync(ct);

        foreach (var ws in ownedWorkspaces)
        {
            var memberUserIds = ws.Members.Select(m => m.UserId).ToList();
            if (memberUserIds.Count > 0)
            {
                var partners = await db.Owners.Where(o => memberUserIds.Contains(o.Id)).ToListAsync(ct);
                foreach (var partner in partners)
                {
                    if (partner.ActiveWorkspaceId == ws.Id) partner.ActiveWorkspaceId = null;
                }
            }
            db.HouseholdMembers.RemoveRange(ws.Members);
        }
        if (ownedWorkspaces.Count > 0) db.HouseholdWorkspaces.RemoveRange(ownedWorkspaces);

        var externalMemberships = await db.HouseholdMembers.Where(m => m.UserId == caller.Id).ToListAsync(ct);
        if (externalMemberships.Count > 0) db.HouseholdMembers.RemoveRange(externalMemberships);

        db.Owners.Remove(caller);
        await db.SaveChangesAsync(ct);
    }

    private async Task<Owner> CreateUserAsync(
        string displayName,
        string emailRaw,
        string password,
        string? baseCurrencyRaw,
        string? archetype,
        string auditAction,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(emailRaw))
        {
            throw new DomainException("Email is required.");
        }

        var email = emailRaw.Trim().ToLowerInvariant();
        if (await db.Owners.AnyAsync(o => o.Email == email, ct))
        {
            throw new DomainException("An account with this email already exists.");
        }

        if (string.IsNullOrWhiteSpace(password) || password.Length < 10)
        {
            throw new DomainException("Choose a password of at least 10 characters.");
        }

        var ccy = TemplateEngine.ParseCurrency(baseCurrencyRaw, CurrencyCode.Usd);
        var hasArchetype = !string.IsNullOrWhiteSpace(archetype);

        var owner = new Owner
        {
            DisplayName = string.IsNullOrWhiteSpace(displayName) ? "User" : displayName.Trim(),
            Email = email,
            BaseCurrency = ccy,
            Archetype = archetype,
            OnboardingCompleted = hasArchetype
        };

        owner.PasswordHash = passwords.HashPassword(owner, password);
        db.Owners.Add(owner);
        await db.SaveChangesAsync(ct);

        tenant.SetTenant(owner.Id, owner.Id);

        if (hasArchetype)
        {
            await TemplateEngine.ApplyTemplateAsync(db, owner, archetype!, ccy, 0, null, ct);
        }

        await tenant.AuditAsync(owner.Id, auditAction, "Owner", owner.Id, $"Account created with base currency {owner.BaseCurrency}.", ct);
        await db.SaveChangesAsync(ct);
        return owner;
    }
}
