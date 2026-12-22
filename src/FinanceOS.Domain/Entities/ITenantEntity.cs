namespace FinanceOS.Domain.Entities;

public interface ITenantEntity
{
    Guid OwnerId { get; set; }
}
