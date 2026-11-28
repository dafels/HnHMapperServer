using HnHMapperServer.Core.Interfaces;
using HnHMapperServer.Core.Models;
using HnHMapperServer.Infrastructure.Data;
using HnHMapperServer.Infrastructure.Repositories;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Moq;

namespace HnHMapperServer.Tests;

/// <summary>
/// Tenant isolation without EF global query filters. The filters were removed for the Native AOT API (EF Core's compiled
/// model cannot carry them), so every query of a tenant-scoped table names its tenant explicitly. These tests seed two
/// tenants that share grid ids, marker keys, creators and config keys - the cases where a missing predicate leaks - and
/// check every repository read and delete from one tenant's side. A query that forgets its TenantId predicate fails
/// here. Real SQLite (Pooling=False): the predicates must hold in the SQL, not only in memory.
/// </summary>
public class TenantIsolationTests : IDisposable
{
    private const string A = "tenant-a";
    private const string B = "tenant-b";
    private const int MapA = 11;
    private const int MapB = 22;
    private const string SharedUser = "shared-user";

    private readonly string _dbPath;
    private readonly DefaultHttpContext _http = new();
    private readonly ApplicationDbContext _db;
    private string _tenant = A;

    private readonly GridRepository _grids;
    private readonly MapRepository _maps;
    private readonly MarkerRepository _markers;
    private readonly TileRepository _tiles;
    private readonly ConfigRepository _config;
    private readonly CustomMarkerRepository _customMarkers;
    private readonly PingRepository _pings;
    private readonly RoadRepository _roads;
    private readonly OverlayDataRepository _overlays;

    private readonly Dictionary<string, int> _customMarkerIds = new();
    private readonly Dictionary<string, int> _roadIds = new();
    private readonly Dictionary<string, int> _markerIds = new();

    public TenantIsolationTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"hnh-isolation-test-{Guid.NewGuid():N}.db");
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite($"Data Source={_dbPath};Pooling=False")
            .Options;
        _db = new ApplicationDbContext(options, new HttpContextAccessor { HttpContext = _http });
        _db.Database.EnsureCreated();

        var tenantContext = new Mock<ITenantContextAccessor>();
        tenantContext.Setup(t => t.GetCurrentTenantId()).Returns(() => _tenant);
        tenantContext.Setup(t => t.GetRequiredTenantId()).Returns(() => _tenant);
        var tc = tenantContext.Object;

        _grids = new GridRepository(_db, tc);
        _maps = new MapRepository(_db, tc);
        _markers = new MarkerRepository(_db, tc);
        _tiles = new TileRepository(_db, tc);
        _config = new ConfigRepository(_db, tc);
        _customMarkers = new CustomMarkerRepository(_db, tc);
        _pings = new PingRepository(_db, tc);
        _roads = new RoadRepository(_db, tc);
        _overlays = new OverlayDataRepository(_db, tc);

        foreach (var id in new[] { A, B })
        {
            _db.Tenants.Add(new TenantEntity
            {
                Id = id, Name = id, StorageQuotaMB = 1024, CreatedAt = DateTime.UtcNow, IsActive = true
            });
        }
        _db.SaveChanges();

        Seed(A, MapA, 0).GetAwaiter().GetResult();
        Seed(B, MapB, 1000).GetAwaiter().GetResult();
        Use(A);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { File.Delete(_dbPath); } catch (IOException) { }
    }

    private void Use(string tenant)
    {
        _tenant = tenant;
        _http.Items["TenantId"] = tenant;
        _db.ChangeTracker.Clear();
    }

    /// <summary>The same ids/keys in both tenants; only the map, coordinates and payloads differ.</summary>
    private async Task Seed(string tenant, int mapId, int offset)
    {
        Use(tenant);
        await _maps.SaveMapAsync(new MapInfo { Id = mapId, Name = $"map-{tenant}", CreatedAt = DateTime.UtcNow, TenantId = tenant });
        await _grids.SaveGridAsync(new GridData { Id = "shared-grid", Map = mapId, Coord = new Coord(offset, offset), TenantId = tenant });
        await _grids.SaveGridAsync(new GridData { Id = $"only-{tenant}", Map = mapId, Coord = new Coord(offset + 1, offset), TenantId = tenant });
        await _markers.SaveMarkerAsync(new Marker
        {
            Name = $"marker-{tenant}", GridId = "shared-grid", TenantId = tenant, Position = new Position(5, 5),
            Image = "gfx/terobjs/mm/custom"
        }, "shared-grid_5_5");
        _markerIds[tenant] = (await _db.Markers.AsNoTracking().SingleAsync(m => m.TenantId == tenant && m.Key == "shared-grid_5_5")).Id;
        await _tiles.SaveTileAsync(new TileData
        {
            MapId = mapId, Coord = new Coord(offset, offset), Zoom = 0, File = $"tenants/{tenant}/grids/shared-grid.png",
            Cache = 1, TenantId = tenant, FileSizeBytes = 10
        });
        await _config.SetValueAsync("title", $"title-{tenant}");

        var custom = await _customMarkers.CreateAsync(new CustomMarker
        {
            MapId = mapId, GridId = "shared-grid", CoordX = offset, CoordY = offset, X = 1, Y = 1, Title = $"cm-{tenant}",
            Icon = "gfx/terobjs/mm/custom", CreatedBy = SharedUser, PlacedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        });
        _customMarkerIds[tenant] = custom.Id;
        await _pings.CreateAsync(new Ping
        {
            MapId = mapId, CoordX = offset, CoordY = offset, X = 1, Y = 1, CreatedBy = SharedUser,
            CreatedAt = DateTime.UtcNow, ExpiresAt = DateTime.UtcNow.AddMinutes(5)
        });
        var road = await _roads.CreateAsync(new Road
        {
            MapId = mapId, Name = $"road-{tenant}", Waypoints = "[]", CreatedBy = SharedUser,
            CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
        });
        _roadIds[tenant] = road.Id;
        await _overlays.UpsertBatchAsync(new[]
        {
            new OverlayData
            {
                MapId = mapId, Coord = new Coord(offset, offset), OverlayType = "ClaimFloor", Data = new byte[1250],
                TenantId = tenant, UpdatedAt = DateTime.UtcNow
            }
        });
    }

    [Fact]
    public void Model_HasNoGlobalQueryFilters()
    {
        // The compiled model the native API runs on cannot contain query filters (EF refuses to generate it), and
        // with the explicit predicates a filter would only hide bugs in the JIT build. Re-adding one breaks the
        // Docker build; this fails first.
        var withFilters = _db.Model.GetEntityTypes()
            .Where(e => e.GetDeclaredQueryFilters().Count > 0)
            .Select(e => e.ClrType.Name)
            .ToList();
        Assert.Empty(withFilters);
    }

    [Fact]
    public async Task Grids_AreScopedToTheTenant()
    {
        var shared = await _grids.GetGridAsync("shared-grid");
        Assert.NotNull(shared);
        Assert.Equal(MapA, shared!.Map); // (GridData.TenantId is not filled on read; the map tells the rows apart)

        Assert.Null(await _grids.GetGridAsync($"only-{B}"));
        Assert.All(await _grids.GetAllGridsAsync(), g => Assert.Equal(MapA, g.Map));
        Assert.Empty(await _grids.GetGridsByMapAsync(MapB));
        Assert.Empty(await _grids.GetGridsByMapInAreaAsync(MapB, -5000, -5000, 5000, 5000));
        Assert.Equal(new HashSet<string> { "shared-grid", $"only-{A}" },
            await _grids.GetExistingGridIdsAsync(new[] { "shared-grid", $"only-{A}", $"only-{B}" }));

        await _grids.DeleteGridAsync("shared-grid");
        Use(B);
        Assert.NotNull(await _grids.GetGridAsync("shared-grid"));
    }

    [Fact]
    public async Task Maps_AreScopedToTheTenant()
    {
        Assert.Equal(new[] { MapA }, (await _maps.GetAllMapsAsync()).Select(m => m.Id).ToArray());
        Assert.Null(await _maps.GetMapAsync(MapB));
        Assert.NotNull(await _maps.GetMapAsync(MapA));
    }

    [Fact]
    public async Task Markers_AreScopedToTheTenant()
    {
        var all = await _markers.GetAllMarkersAsync();
        Assert.Equal(new[] { $"marker-{A}" }, all.Select(m => m.Name).ToArray());
        Assert.Equal($"marker-{A}", (await _markers.GetMarkerByKeyAsync("shared-grid_5_5"))?.Name);
        Assert.Null(await _markers.GetMarkerAsync(_markerIds[B]));

        var (frontend, _) = await _markers.GetFrontendMarkersAsync();
        Assert.Equal(new[] { $"marker-{A}" }, frontend.Select(m => m.Name).ToArray());

        await _markers.DeleteMarkerAsync("shared-grid_5_5");
        Use(B);
        Assert.Equal($"marker-{B}", (await _markers.GetMarkerByKeyAsync("shared-grid_5_5"))?.Name);
    }

    [Fact]
    public async Task Tiles_AreScopedToTheTenant()
    {
        Assert.NotNull(await _tiles.GetTileAsync(MapA, new Coord(0, 0), 0));
        Assert.Null(await _tiles.GetTileAsync(MapB, new Coord(1000, 1000), 0));
        Assert.Equal(new[] { MapA }, (await _tiles.GetTileCountsByMapAsync()).Keys.ToArray());

        await _tiles.DeleteTilesByMapAsync(MapB);
        Use(B);
        Assert.NotNull(await _tiles.GetTileAsync(MapB, new Coord(1000, 1000), 0));
    }

    [Fact]
    public async Task Config_IsScopedToTheTenant()
    {
        Assert.Equal($"title-{A}", await _config.GetValueAsync("title"));
        Assert.Equal($"title-{A}", (await _config.GetConfigAsync()).Title);

        await _config.DeleteValueAsync("title");
        Use(B);
        Assert.Equal($"title-{B}", await _config.GetValueAsync("title"));
    }

    [Fact]
    public async Task CustomMarkers_AreScopedToTheTenant()
    {
        Assert.Empty(await _customMarkers.GetByMapIdAsync(MapB));
        Assert.Null(await _customMarkers.GetByIdAsync(_customMarkerIds[B]));
        Assert.False(await _customMarkers.ExistsAsync(_customMarkerIds[B]));
        Assert.Equal(new[] { $"cm-{A}" }, (await _customMarkers.GetByCreatorAsync(SharedUser)).Select(m => m.Title).ToArray());

        await _customMarkers.DeleteAsync(_customMarkerIds[B]); // another tenant's id: a no-op
        Use(B);
        Assert.True(await _customMarkers.ExistsAsync(_customMarkerIds[B]));
    }

    [Fact]
    public async Task Pings_AreScopedToTheTenant()
    {
        var active = await _pings.GetActiveForTenantAsync();
        Assert.Equal(new[] { MapA }, active.Select(p => p.MapId).ToArray());
        Assert.Equal(1, await _pings.GetActiveCountByUserAsync(SharedUser));
    }

    [Fact]
    public async Task Roads_AreScopedToTheTenant()
    {
        Assert.Empty(await _roads.GetByMapIdAsync(MapB));
        Assert.Null(await _roads.GetByIdAsync(_roadIds[B]));
        Assert.False(await _roads.ExistsAsync(_roadIds[B]));
        Assert.Equal(new[] { $"road-{A}" }, (await _roads.GetByCreatorAsync(SharedUser)).Select(r => r.Name).ToArray());
    }

    [Fact]
    public async Task Overlays_AreScopedToTheTenant()
    {
        Assert.Empty(await _overlays.GetOverlaysForGridAsync(MapB, 1000, 1000));
        Assert.Empty(await _overlays.GetOverlaysForGridsAsync(MapB, new[] { (1000, 1000) }));
        Assert.Empty(await _overlays.GetOverlayTypesForMapAsync(MapB));
        Assert.Single(await _overlays.GetOverlaysForGridsAsync(MapA, new[] { (0, 0) }));

        await _overlays.DeleteByMapAsync(MapB);
        Use(B);
        Assert.Single(await _overlays.GetOverlaysForGridAsync(MapB, 1000, 1000));
    }
}
