using System.Security.Claims;
using HnHMapperServer.Infrastructure.Data;
using HnHMapperServer.Infrastructure.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;

namespace HnHMapperServer.Tests;

/// <summary>
/// PrecompilableUserStore / PrecompilableRoleStore re-implement every querying member of Identity's EF stores so the
/// Native AOT API can precompile them. Driven through the real UserManager/RoleManager on SQLite, so these also run
/// the precompiled queries when the suite is built with HnHPrecompiledQueries=true.
/// </summary>
public class PrecompilableIdentityStoresTests : IDisposable
{
    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _users;
    private readonly RoleManager<IdentityRole> _roles;

    public PrecompilableIdentityStoresTests()
    {
        _db = new ApplicationDbContext(SqliteInMemory.CreateOptions());
        var normalizer = new UpperInvariantLookupNormalizer();
        _users = new UserManager<ApplicationUser>(
            new PrecompilableUserStore(_db),
            Options.Create(new IdentityOptions
            {
                Password = { RequireDigit = false, RequireLowercase = false, RequireUppercase = false, RequireNonAlphanumeric = false, RequiredLength = 6 }
            }),
            new PasswordHasher<ApplicationUser>(),
            [new UserValidator<ApplicationUser>()],
            [new PasswordValidator<ApplicationUser>()],
            normalizer,
            new IdentityErrorDescriber(),
            services: null!,
            Mock.Of<ILogger<UserManager<ApplicationUser>>>());
        _roles = new RoleManager<IdentityRole>(
            new PrecompilableRoleStore(_db),
            [new RoleValidator<IdentityRole>()],
            normalizer,
            new IdentityErrorDescriber(),
            Mock.Of<ILogger<RoleManager<IdentityRole>>>());
    }

    public void Dispose() => _db.Dispose();

    private async Task<ApplicationUser> CreateUserAsync(string name, string? email = null)
    {
        var user = new ApplicationUser { UserName = name, Email = email };
        var result = await _users.CreateAsync(user, "password1");
        Assert.True(result.Succeeded, string.Join(", ", result.Errors.Select(e => e.Description)));
        return user;
    }

    [Fact]
    public async Task FindsUsersByIdNameAndEmail()
    {
        var alice = await CreateUserAsync("alice", "alice@example.test");
        await CreateUserAsync("bob", "bob@example.test");
        _db.ChangeTracker.Clear();

        Assert.Equal("alice", (await _users.FindByIdAsync(alice.Id))?.UserName);
        Assert.Equal("alice", (await _users.FindByNameAsync("ALICE"))?.UserName);
        Assert.Equal("alice", (await _users.FindByEmailAsync("Alice@Example.Test"))?.UserName);
        Assert.Null(await _users.FindByIdAsync("no-such-id"));
        Assert.Null(await _users.FindByNameAsync("carol"));
        Assert.True(await _users.CheckPasswordAsync((await _users.FindByNameAsync("alice"))!, "password1"));
    }

    [Fact]
    public async Task FindById_ReturnsTheTrackedInstance()
    {
        var alice = await CreateUserAsync("alice");
        Assert.Same(alice, await _users.FindByIdAsync(alice.Id));
    }

    [Fact]
    public async Task Roles_AddListCheckRemove_AndUsersInRole()
    {
        foreach (var role in new[] { "Admin", "Map", "Upload" })
            Assert.True((await _roles.CreateAsync(new IdentityRole(role))).Succeeded);
        var alice = await CreateUserAsync("alice");
        var bob = await CreateUserAsync("bob");

        // AddToRolesAsync checks each role with IsInRoleAsync before saving: the not-yet-saved rows must count
        Assert.True((await _users.AddToRolesAsync(alice, ["Admin", "Map"])).Succeeded);
        Assert.False((await _users.AddToRolesAsync(alice, ["Map"])).Succeeded); // already a member
        Assert.True((await _users.AddToRoleAsync(bob, "Map")).Succeeded);
        _db.ChangeTracker.Clear();

        alice = (await _users.FindByNameAsync("ALICE"))!;
        Assert.Equal(["Admin", "Map"], (await _users.GetRolesAsync(alice)).Order());
        Assert.True(await _users.IsInRoleAsync(alice, "Admin"));
        Assert.False(await _users.IsInRoleAsync(alice, "Upload"));
        Assert.False(await _users.IsInRoleAsync(alice, "NoSuchRole"));
        Assert.Equal(["alice", "bob"], (await _users.GetUsersInRoleAsync("Map")).Select(u => u.UserName).Order());
        Assert.Empty(await _users.GetUsersInRoleAsync("NoSuchRole"));

        Assert.True((await _users.RemoveFromRoleAsync(alice, "Admin")).Succeeded);
        _db.ChangeTracker.Clear();
        Assert.Equal(["Map"], await _users.GetRolesAsync((await _users.FindByNameAsync("ALICE"))!));

        Assert.True(await _roles.RoleExistsAsync("Upload"));
        Assert.False(await _roles.RoleExistsAsync("Nope"));
        var upload = await _roles.FindByNameAsync("UPLOAD");
        Assert.NotNull(upload);
        Assert.Equal("Upload", (await _roles.FindByIdAsync(upload!.Id))?.Name);
    }

    [Fact]
    public async Task UserClaims_AddGetReplaceRemove_AndUsersForClaim()
    {
        var alice = await CreateUserAsync("alice");
        var bob = await CreateUserAsync("bob");
        await _users.AddClaimsAsync(alice, [new Claim("perm", "map"), new Claim("perm", "upload")]);
        await _users.AddClaimAsync(bob, new Claim("perm", "map"));
        _db.ChangeTracker.Clear();

        alice = (await _users.FindByNameAsync("ALICE"))!;
        Assert.Equal(["map", "upload"], (await _users.GetClaimsAsync(alice)).Select(c => c.Value).Order());
        Assert.Equal(["alice", "bob"], (await _users.GetUsersForClaimAsync(new Claim("perm", "map"))).Select(u => u.UserName).Order());

        await _users.ReplaceClaimAsync(alice, new Claim("perm", "upload"), new Claim("perm", "writer"));
        await _users.RemoveClaimAsync(alice, new Claim("perm", "map"));
        _db.ChangeTracker.Clear();

        Assert.Equal(["writer"], (await _users.GetClaimsAsync((await _users.FindByNameAsync("ALICE"))!)).Select(c => c.Value));
        Assert.Equal(["bob"], (await _users.GetUsersForClaimAsync(new Claim("perm", "map"))).Select(u => u.UserName));
    }

    [Fact]
    public async Task RoleClaims_AddGetRemove()
    {
        var role = new IdentityRole("Admin");
        await _roles.CreateAsync(role);
        await _roles.AddClaimAsync(role, new Claim("perm", "all"));
        await _roles.AddClaimAsync(role, new Claim("perm", "some"));
        Assert.Equal(["all", "some"], (await _roles.GetClaimsAsync(role)).Select(c => c.Value).Order());

        await _roles.RemoveClaimAsync(role, new Claim("perm", "all"));
        Assert.Equal(["some"], (await _roles.GetClaimsAsync(role)).Select(c => c.Value));
    }

    [Fact]
    public async Task Logins_AddFindListRemove()
    {
        var alice = await CreateUserAsync("alice");
        Assert.True((await _users.AddLoginAsync(alice, new UserLoginInfo("Steam", "7656", "Steam"))).Succeeded);
        Assert.True((await _users.AddLoginAsync(alice, new UserLoginInfo("Discord", "1234", "Discord"))).Succeeded);
        _db.ChangeTracker.Clear();

        Assert.Equal("alice", (await _users.FindByLoginAsync("Steam", "7656"))?.UserName);
        Assert.Null(await _users.FindByLoginAsync("Steam", "other"));
        alice = (await _users.FindByNameAsync("ALICE"))!;
        Assert.Equal(["Discord", "Steam"], (await _users.GetLoginsAsync(alice)).Select(l => l.LoginProvider).Order());

        Assert.True((await _users.RemoveLoginAsync(alice, "Steam", "7656")).Succeeded);
        _db.ChangeTracker.Clear();
        Assert.Null(await _users.FindByLoginAsync("Steam", "7656"));
        Assert.Equal(["Discord"], (await _users.GetLoginsAsync((await _users.FindByNameAsync("ALICE"))!)).Select(l => l.LoginProvider));
    }

    [Fact]
    public async Task Tokens_SetGetReplaceRemove()
    {
        var alice = await CreateUserAsync("alice");
        await _users.SetAuthenticationTokenAsync(alice, "HnH", "refresh", "one");
        Assert.Equal("one", await _users.GetAuthenticationTokenAsync(alice, "HnH", "refresh"));

        // Overwriting before a reload finds the tracked (already saved) token rather than adding a duplicate
        await _users.SetAuthenticationTokenAsync(alice, "HnH", "refresh", "two");
        _db.ChangeTracker.Clear();
        alice = (await _users.FindByNameAsync("ALICE"))!;
        Assert.Equal("two", await _users.GetAuthenticationTokenAsync(alice, "HnH", "refresh"));

        await _users.RemoveAuthenticationTokenAsync(alice, "HnH", "refresh");
        _db.ChangeTracker.Clear();
        Assert.Null(await _users.GetAuthenticationTokenAsync((await _users.FindByNameAsync("ALICE"))!, "HnH", "refresh"));
    }
}
