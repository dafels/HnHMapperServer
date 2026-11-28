using System.Security.Claims;
using HnHMapperServer.Infrastructure.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace HnHMapperServer.Infrastructure.Identity;

// ASP.NET Identity's EF stores run their LINQ queries (and DbSet.FindAsync) from a Microsoft assembly, where they cannot
// be precompiled - the Native AOT API then fails with "Query wasn't precompiled and dynamic code isn't supported with
// NativeAOT" on the first sign-in or role check. These subclasses override every member of the stores that queries,
// with the same query written here, so the EF tools precompile it with the rest of Infrastructure. Behaviour matches
// the base classes (Identity 10.0); the changes are: method syntax instead of query comprehension, projections done
// in memory (Claim / UserLoginInfo constructors), and FindAsync replaced by "tracked entity, else query" - FindAsync
// also returns an added but not yet saved entity, which AddToRolesAsync relies on to spot duplicates.
// PrecompilableIdentityStoresTests cover each member. Passkey members are not overridden: the model has no passkey
// table (Identity schema version 1), so the base class rejects them before querying.

public sealed class PrecompilableUserStore(ApplicationDbContext context, IdentityErrorDescriber? describer = null)
    : UserStore<ApplicationUser, IdentityRole, ApplicationDbContext, string>(context, describer)
{
    public override Task<ApplicationUser?> FindByIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        var id = ConvertIdFromString(userId);
        var tracked = Context.Users.Local.FirstOrDefault(u => u.Id == id);
        return tracked != null
            ? Task.FromResult<ApplicationUser?>(tracked)
            : Context.Users.FirstOrDefaultAsync(u => u.Id == id, cancellationToken);
    }

    public override Task<ApplicationUser?> FindByNameAsync(string normalizedUserName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        return Context.Users.FirstOrDefaultAsync(u => u.NormalizedUserName == normalizedUserName, cancellationToken);
    }

    public override Task<ApplicationUser?> FindByEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        return Context.Users.SingleOrDefaultAsync(u => u.NormalizedEmail == normalizedEmail, cancellationToken);
    }

    protected override Task<IdentityRole?> FindRoleAsync(string normalizedRoleName, CancellationToken cancellationToken)
        => Context.Roles.SingleOrDefaultAsync(r => r.NormalizedName == normalizedRoleName, cancellationToken);

    protected override async Task<IdentityUserRole<string>?> FindUserRoleAsync(string userId, string roleId, CancellationToken cancellationToken)
        => Context.UserRoles.Local.FirstOrDefault(ur => ur.UserId == userId && ur.RoleId == roleId)
           ?? await Context.UserRoles.FirstOrDefaultAsync(ur => ur.UserId == userId && ur.RoleId == roleId, cancellationToken);

    protected override Task<ApplicationUser?> FindUserAsync(string userId, CancellationToken cancellationToken)
        => Context.Users.SingleOrDefaultAsync(u => u.Id == userId, cancellationToken);

    protected override Task<IdentityUserLogin<string>?> FindUserLoginAsync(
        string userId, string loginProvider, string providerKey, CancellationToken cancellationToken)
        => Context.UserLogins.SingleOrDefaultAsync(
            l => l.UserId == userId && l.LoginProvider == loginProvider && l.ProviderKey == providerKey, cancellationToken);

    protected override Task<IdentityUserLogin<string>?> FindUserLoginAsync(
        string loginProvider, string providerKey, CancellationToken cancellationToken)
        => Context.UserLogins.SingleOrDefaultAsync(
            l => l.LoginProvider == loginProvider && l.ProviderKey == providerKey, cancellationToken);

    public override async Task<IList<string>> GetRolesAsync(ApplicationUser user, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        var userId = user.Id;
        var names = await Context.UserRoles
            .Where(ur => ur.UserId == userId)
            .Join(Context.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => r.Name)
            .ToListAsync(cancellationToken);
        return names.Select(n => n!).ToList();
    }

    public override async Task<IList<Claim>> GetClaimsAsync(ApplicationUser user, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        var userId = user.Id;
        var rows = await Context.UserClaims.Where(uc => uc.UserId == userId).ToListAsync(cancellationToken);
        return rows.Select(c => c.ToClaim()).ToList();
    }

    public override async Task ReplaceClaimAsync(ApplicationUser user, Claim claim, Claim newClaim, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(claim);
        ArgumentNullException.ThrowIfNull(newClaim);

        var userId = user.Id;
        var value = claim.Value;
        var type = claim.Type;
        var matchedClaims = await Context.UserClaims
            .Where(uc => uc.UserId == userId && uc.ClaimValue == value && uc.ClaimType == type)
            .ToListAsync(cancellationToken);
        foreach (var matchedClaim in matchedClaims)
        {
            matchedClaim.ClaimValue = newClaim.Value;
            matchedClaim.ClaimType = newClaim.Type;
        }
    }

    public override async Task RemoveClaimsAsync(ApplicationUser user, IEnumerable<Claim> claims, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(claims);

        var userId = user.Id;
        foreach (var claim in claims)
        {
            var value = claim.Value;
            var type = claim.Type;
            var matchedClaims = await Context.UserClaims
                .Where(uc => uc.UserId == userId && uc.ClaimValue == value && uc.ClaimType == type)
                .ToListAsync(cancellationToken);
            foreach (var c in matchedClaims)
            {
                Context.UserClaims.Remove(c);
            }
        }
    }

    public override async Task<IList<UserLoginInfo>> GetLoginsAsync(ApplicationUser user, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(user);
        var userId = user.Id;
        var rows = await Context.UserLogins.Where(l => l.UserId == userId).ToListAsync(cancellationToken);
        return rows.Select(l => new UserLoginInfo(l.LoginProvider, l.ProviderKey, l.ProviderDisplayName)).ToList();
    }

    public override async Task<IList<ApplicationUser>> GetUsersForClaimAsync(Claim claim, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(claim);

        var value = claim.Value;
        var type = claim.Type;
        return await Context.UserClaims
            .Where(uc => uc.ClaimValue == value && uc.ClaimType == type)
            .Join(Context.Users, uc => uc.UserId, u => u.Id, (uc, u) => u)
            .ToListAsync(cancellationToken);
    }

    public override async Task<IList<ApplicationUser>> GetUsersInRoleAsync(string normalizedRoleName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrEmpty(normalizedRoleName);

        var role = await FindRoleAsync(normalizedRoleName, cancellationToken);
        if (role == null)
        {
            return new List<ApplicationUser>();
        }

        var roleId = role.Id;
        return await Context.UserRoles
            .Where(ur => ur.RoleId == roleId)
            .Join(Context.Users, ur => ur.UserId, u => u.Id, (ur, u) => u)
            .ToListAsync(cancellationToken);
    }

    protected override async Task<IdentityUserToken<string>?> FindTokenAsync(
        ApplicationUser user, string loginProvider, string name, CancellationToken cancellationToken)
    {
        var userId = user.Id;
        return Context.UserTokens.Local.FirstOrDefault(t => t.UserId == userId && t.LoginProvider == loginProvider && t.Name == name)
               ?? await Context.UserTokens.FirstOrDefaultAsync(
                   t => t.UserId == userId && t.LoginProvider == loginProvider && t.Name == name, cancellationToken);
    }
}

public sealed class PrecompilableRoleStore(ApplicationDbContext context, IdentityErrorDescriber? describer = null)
    : RoleStore<IdentityRole, ApplicationDbContext, string>(context, describer)
{
    public override Task<IdentityRole?> FindByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        var roleId = ConvertIdFromString(id);
        return Context.Roles.FirstOrDefaultAsync(r => r.Id == roleId, cancellationToken);
    }

    public override Task<IdentityRole?> FindByNameAsync(string normalizedName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ThrowIfDisposed();
        return Context.Roles.FirstOrDefaultAsync(r => r.NormalizedName == normalizedName, cancellationToken);
    }

    public override async Task<IList<Claim>> GetClaimsAsync(IdentityRole role, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(role);
        var roleId = role.Id;
        var rows = await Context.RoleClaims.Where(rc => rc.RoleId == roleId).ToListAsync(cancellationToken);
        return rows.Select(c => new Claim(c.ClaimType!, c.ClaimValue!)).ToList();
    }

    public override async Task RemoveClaimAsync(IdentityRole role, Claim claim, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(role);
        ArgumentNullException.ThrowIfNull(claim);
        var roleId = role.Id;
        var value = claim.Value;
        var type = claim.Type;
        var claims = await Context.RoleClaims
            .Where(rc => rc.RoleId == roleId && rc.ClaimValue == value && rc.ClaimType == type)
            .ToListAsync(cancellationToken);
        foreach (var c in claims)
        {
            Context.RoleClaims.Remove(c);
        }
    }
}
