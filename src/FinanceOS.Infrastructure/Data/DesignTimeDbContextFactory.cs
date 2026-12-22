using FinanceOS.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace FinanceOS.Infrastructure.Data;

public sealed class SqliteDesignTimeDbContextFactory : IDesignTimeDbContextFactory<FinanceDbContext>
{
    public FinanceDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<FinanceDbContext>();
        var conn = Environment.GetEnvironmentVariable("FINANCEOS_CONNECTION")
                   ?? Environment.GetEnvironmentVariable("DATABASE_URL")
                   ?? "Data Source=financeos.db";

        if (conn.Contains("Host=", StringComparison.OrdinalIgnoreCase) ||
            conn.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) ||
            conn.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            options.UseNpgsql(conn);
        }
        else
        {
            options.UseSqlite(conn);
        }

        return new FinanceDbContext(options.Options);
    }
}
