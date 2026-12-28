using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace OpenNexus.Modules.__MODULE__.Persistence;

public static class __MODULE__PersistenceExtensions
{
    public static IServiceCollection Add__MODULE__Persistence(this IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Postgres");
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("Configure ConnectionStrings:Postgres.");

        return services.AddDbContext<__MODULE__DbContext>(options => options.UseNpgsql(connectionString,
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", "__MODULEID__")));
    }
}
