using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Cove.Data;

/// <summary>Used only by <c>dotnet ef</c> to scaffold migrations. No connection is opened.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<CoveDbContext>
{
    public CoveDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<CoveDbContext>();
        options.UseCovePostgres("Host=design-time;Database=cove");
        return new CoveDbContext(options.Options, new SiteContext());
    }
}
