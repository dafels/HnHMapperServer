using HnHMapperServer.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace HnHMapperServer.Infrastructure.Data;

/// <summary>
/// Primary-key lookups for the entities the API code used to load with <c>DbSet.FindAsync</c>. FindAsync builds its
/// query at run time, which the Native AOT API cannot run ("Query wasn't precompiled"); these are the same lookup as a
/// static query (precompiled with the rest of Infrastructure). Same contract as FindAsync: an entity this context
/// already tracks is returned without a query, and a null key finds nothing. Not tenant-scoped (neither is the
/// table).
/// </summary>
public static class KeyLookupExtensions
{
    public static async Task<TenantEntity?> FindTenantAsync(this ApplicationDbContext db, string? id, CancellationToken cancellationToken = default)
    {
        if (id is null)
        {
            return null;
        }

        return db.Tenants.Local.FirstOrDefault(t => t.Id == id)
               ?? await db.Tenants.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
    }

    public static async Task<HmapSourceEntity?> FindHmapSourceAsync(this ApplicationDbContext db, int? id, CancellationToken cancellationToken = default)
    {
        if (id is not { } key)
        {
            return null;
        }

        return db.HmapSources.Local.FirstOrDefault(h => h.Id == key)
               ?? await db.HmapSources.FirstOrDefaultAsync(h => h.Id == key, cancellationToken);
    }
}
