namespace FinanceOS.Application.Abstractions;

/// <summary>
/// Holds the resolved tenant OwnerId for the current request scope.
/// For a joined household partner, TenantOwnerId resolves to the HouseholdWorkspace.PrimaryOwnerId
/// while AuthenticatedUserId remains the caller's own Owner.Id.
/// </summary>
public interface ITenantContext
{
    Guid? AuthenticatedUserId { get; }
    Guid? TenantOwnerId { get; }
    void SetContext(Guid authenticatedUserId, Guid tenantOwnerId);
    void Clear();
}
