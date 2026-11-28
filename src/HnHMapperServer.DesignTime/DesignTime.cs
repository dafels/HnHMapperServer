using HnHMapperServer.DesignTime.EfCorePatches;
using HnHMapperServer.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Query.Internal;
using Microsoft.Extensions.DependencyInjection;

namespace HnHMapperServer.DesignTime;

/// <summary>
/// The context the EF tools build when this project is the startup project. Only the model matters at design time;
/// the database file is never opened.
/// </summary>
public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite("Data Source=design-time.db")
            // Patched precompilation path (EfCorePatches); only used while the EF tools precompile queries.
            .ReplaceService<IQueryCompiler, PrecompilingQueryCompiler>()
            .Options);
}

/// <summary>
/// Replaces EF's query precompiler with the patched copy in <c>EfCorePatches</c> (see README.md).
/// The EF tools discover this class because it lives in the startup assembly.
/// </summary>
public sealed class DesignTimeServices : IDesignTimeServices
{
    public void ConfigureDesignTimeServices(IServiceCollection serviceCollection) =>
        // EF registers its own generator with TryAddSingleton after this runs, so ours wins.
        serviceCollection.AddSingleton<IPrecompiledQueryCodeGenerator, EfCorePatches.PrecompiledQueryCodeGenerator>();
}

public static class Program
{
    public static void Main() =>
        Console.WriteLine("Design-time project for the EF tools; see README.md. It is not meant to be run.");
}
