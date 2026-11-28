using HnHMapperServer.Infrastructure.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace HnHMapperServer.Tests;

/// <summary>
/// A private in-memory SQLite database for one test fixture, replacing EF's InMemory provider: the Native AOT API
/// runs precompiled queries that exist only for SQLite, so the suite is also run with them compiled in
/// (scripts/ef-aot-generate.ps1, then <c>dotnet test -p:HnHPrecompiledQueries=true</c>), and InMemory cannot execute
/// them. Foreign keys are off to keep the InMemory provider's leniency these fixtures were written against. The
/// database lives as long as its connection, which the returned options hold.
/// </summary>
internal static class SqliteInMemory
{
    public static DbContextOptions<ApplicationDbContext> CreateOptions()
    {
        var connection = new SqliteConnection("Data Source=:memory:;Foreign Keys=False");
        connection.Open();

        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .Options;

        using (var db = new ApplicationDbContext(options))
        {
            db.Database.EnsureCreated();
        }

        return options;
    }
}
