using HnHMapperServer.Core.Interfaces;
using HnHMapperServer.Infrastructure.Data;
using HnHMapperServer.Infrastructure.Repositories;
using HnHMapperServer.Api.BackgroundServices;
using HnHMapperServer.Api.Endpoints;
using HnHMapperServer.Api.Middleware;
using HnHMapperServer.Api.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Serilog;
using HnHMapperServer.Services.Interfaces;
using HnHMapperServer.Services.Services;
using SixLabors.ImageSharp;
using HnHMapperServer.Core.Models;
using HnHMapperServer.Infrastructure.Identity;
using System.Text.Json;
using System.Threading.RateLimiting;
using HnHMapperServer.Core.Constants;
using HnHMapperServer.Core.Enums;
using HnHMapperServer.ServiceDefaults.Logging;
using HnHMapperServer.Api.Json;

var builder = WebApplication.CreateBuilder(args);

// Configure Kestrel for long-lived SSE connections and global resource limits
builder.WebHost.ConfigureKestrel(serverOptions =>
{
    // Disable MinResponseDataRate globally to allow SSE and other streaming endpoints
    // SSE heartbeat sends only ~15 bytes every 15 seconds, which is below the default 240 bytes/second
    serverOptions.Limits.MinResponseDataRate = null;

    // Global connection limits to prevent server overload
    // Production: generous limits, rely on rate limiting for abuse prevention
    serverOptions.Limits.MaxConcurrentConnections = 10000;          // Total HTTP connections
    serverOptions.Limits.MaxConcurrentUpgradedConnections = 500;    // WebSocket/SSE connections

    // Allow large file uploads for .hmap import (up to 1GB)
    serverOptions.Limits.MaxRequestBodySize = 1024 * 1024 * 1024;  // 1GB
});

// Configure form options for large file uploads (.hmap files can be 500MB+)
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 1024 * 1024 * 1024; // 1GB
    options.ValueLengthLimit = int.MaxValue;
    options.MultipartHeadersLengthLimit = int.MaxValue;
});

// ImageSharp settings for tile generation.
// MaxDegreeOfParallelism caps the threads ONE ImageSharp operation (Resize, DrawImage, encode)
// uses for its row loop; it does not limit how many tiles are generated concurrently.
SixLabors.ImageSharp.Configuration.Default.MaxDegreeOfParallelism = 2;

// ImageSharp 3.x serves every buffer up to 1 MiB from ArrayPool<byte>.Shared, rounded up to a
// power of two, and only larger buffers from its own unmanaged pool - the pool that
// MaximumPoolSizeMegabytes caps. A 400x400 Rgba32 tile frame (640,000 B) is therefore a 1 MiB
// array on the managed large object heap, kept by the shared pool after use (up to 32 per size
// per CPU partition, trimmed slowly on gen2 GCs) and bounded by neither setting; a 100x100 base
// tile (40,000 B -> 64 KiB) stays on the small-object heap. AllocationLimitMegabytes caps a
// single allocation (one image buffer), a backstop against a pathological image - it is not a
// running total.
SixLabors.ImageSharp.Configuration.Default.MemoryAllocator =
    SixLabors.ImageSharp.Memory.MemoryAllocator.Create(new SixLabors.ImageSharp.Memory.MemoryAllocatorOptions
    {
        MaximumPoolSizeMegabytes = 32,
        AllocationLimitMegabytes = 256
    });

// Only PNG and WebP are ever decoded; refuse every other format detected from uploaded bytes (we stay on
// ImageSharp 3.1.x, whose TIFF advisories this keeps out of reach - see ImageFormatPolicy).
HnHMapperServer.Services.Services.ImageFormatPolicy.RestrictDecodingToPngAndWebp(SixLabors.ImageSharp.Configuration.Default);

// Configure Serilog. Serilog:MinimumLevel is the ONLY level gate for Console, File and OTLP
// (writeToProviders + ClearProviders make Logging:LogLevel inert) - see CLAUDE.md "Logging levels".
// ReadFromAppSettings reads the same Serilog section as ReadFrom.Configuration did, without the assembly
// scanning a Native AOT binary cannot do (ServiceDefaults/Logging/SerilogAppSettings). The Web still uses
// ReadFrom.Configuration.
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFromAppSettings(context.Configuration)
    .ReadFrom.Services(services)
    // LAST: FromLogContext + the root enricher that masks client tokens, invite codes and webhook tokens in
    // every property for all sinks (ServiceDefaults; a test checks this call stays last).
    .ApplyServiceDefaults(),
    writeToProviders: true);
builder.Logging.ClearProviders();

// Add Aspire service defaults (telemetry, health checks, service discovery)
builder.AddServiceDefaults();

// Add services to the container
var configuredGridStorage = builder.Configuration["GridStorage"]; // raw from config/env
var gridStorage = configuredGridStorage;
if (string.IsNullOrWhiteSpace(gridStorage))
{
    // Default to shared solution-level path so Web and API use identical storage
    gridStorage = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "map"));
}
else if (!Path.IsPathRooted(gridStorage))
{
    // Resolve relative GridStorage consistently to solution-level path
    gridStorage = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", gridStorage));
}
// Publish the resolved path: every service reads configuration["GridStorage"], and a relative value
// would otherwise resolve against the working directory instead of the folder the database is in.
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["GridStorage"] = gridStorage });
// SQLite connection with WAL mode for better concurrency during imports
// - Cache=Shared: Shared cache for better connection reuse
// - Pooling=True: Connection pooling for performance
var dbPath = Path.Combine(gridStorage, "grids.db");
var connectionString = $"Data Source={dbPath};Mode=ReadWriteCreate;Cache=Shared;Pooling=True";

builder.Services.AddDbContext<ApplicationDbContext>((sp, options) =>
{
    var env = sp.GetRequiredService<IHostEnvironment>();
    if (env.IsDevelopment())
    {
        options.EnableDetailedErrors();
        options.EnableSensitiveDataLogging();
    }
    options.UseSqlite(connectionString, sqliteOptions =>
    {
        sqliteOptions.CommandTimeout(60); // 60 second timeout for long import operations
    });

    options.ConfigureWarnings(warnings =>
    {
        // Disable EF Core command logging completely
        warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted);

        // Migrate() checks for model changes without a migration by building the design-time model, which a Native
        // AOT binary cannot do ("Design-time DbContext operations are not supported"). The JIT build (development,
        // tests, CI) keeps the check.
        if (!System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported)
        {
            warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning);
        }
    });
});

// Enable WAL mode and set busy timeout on startup for better concurrency
builder.Services.AddHostedService<HnHMapperServer.Api.BackgroundServices.SqliteWalInitializerService>();

// Register repositories (non-auth repositories only)
builder.Services.AddScoped<IGridRepository, GridRepository>();
builder.Services.AddScoped<IMarkerRepository, MarkerRepository>();
builder.Services.AddScoped<ITileRepository, TileRepository>();
builder.Services.AddScoped<IMapRepository, MapRepository>();
builder.Services.AddScoped<IConfigRepository, ConfigRepository>();
builder.Services.AddScoped<ICustomMarkerRepository, CustomMarkerRepository>();
builder.Services.AddScoped<IRoadRepository, RoadRepository>();
builder.Services.AddScoped<IPingRepository, PingRepository>();
builder.Services.AddScoped<ITenantRepository, TenantRepository>();
builder.Services.AddScoped<ITenantInvitationRepository, TenantInvitationRepository>();
builder.Services.AddScoped<IOverlayDataRepository, OverlayDataRepository>();
builder.Services.AddScoped<IOverlayOffsetRepository, OverlayOffsetRepository>();

// Register services
// UpdateNotificationService must be registered before CharacterService (dependency)
builder.Services.AddSingleton<IUpdateNotificationService, UpdateNotificationService>();
builder.Services.AddSingleton<ICharacterService, CharacterService>();
builder.Services.AddSingleton<HnHMapperServer.Api.Services.MapRevisionCache>();
builder.Services.AddSingleton<IBuildInfoProvider, BuildInfoProvider>();
builder.Services.AddSingleton<IPendingMarkerService, PendingMarkerService>();  // In-memory queue for markers before grids exist
builder.Services.AddSingleton<ITenantActivityService, TenantActivityService>();  // Tenant activity tracking with in-memory cache
builder.Services.AddScoped<ITileService, TileService>();
builder.Services.AddScoped<IGridService, GridService>();
builder.Services.AddSingleton<MergeRejectionCache>();  // GridService's merge preflight verdicts (per process)
builder.Services.AddScoped<IMarkerService, MarkerService>();
builder.Services.AddScoped<ICustomMarkerService, CustomMarkerService>();
builder.Services.AddScoped<IRoadService, RoadService>();
builder.Services.AddScoped<IPingService, PingService>();
builder.Services.AddScoped<ITenantService, TenantService>();
builder.Services.AddScoped<IInvitationService, InvitationService>();
builder.Services.AddScoped<ITenantMembershipService, TenantMembershipService>();
builder.Services.AddScoped<ITenantProvisioningService, TenantProvisioningService>();
builder.Services.AddScoped<IAccountOverviewService, AccountOverviewService>();
builder.Services.AddSingleton<AuthSettingsCache>();
builder.Services.AddSingleton(new AuthSettingsStoreOptions { DecryptSecrets = false });   // the API never needs the provider secrets
builder.Services.AddScoped<IAuthSettingsStore, AuthSettingsStore>();
builder.Services.AddScoped<ITokenService, TokenService>();
// TenantContextMiddleware's /client token check (typed rejection reasons) and the per-process
// dedup of its Warnings: first sighting per (tenant, token), then a summary per interval.
builder.Services.AddScoped<ClientTokenValidator>();
builder.Services.AddSingleton(new ClientTokenRejectionTracker(
    builder.Configuration.GetSection("ClientTokenRejections").Get<ClientTokenRejectionOptions>() ?? new ClientTokenRejectionOptions(),
    TimeProvider.System));
builder.Services.AddScoped<TokenMigrationService>();
builder.Services.AddScoped<TenantNameService>();
builder.Services.AddScoped<IMapNameService, MapNameService>();
builder.Services.AddScoped<ITenantContextAccessor, TenantContextAccessor>();
builder.Services.AddScoped<IStorageQuotaService, StorageQuotaService>();
builder.Services.AddScoped<ITenantFilePathService, TenantFilePathService>();
builder.Services.AddScoped<ITenantDataPurgeService, TenantDataPurgeService>();  // Superadmin: wipe tenant content, keep users
builder.Services.AddScoped<IMapRegionWipeService, MapRegionWipeService>();  // Superadmin: surgical region wipe inside one map
builder.Services.AddScoped<IMapIntegrityService, MapIntegrityService>();  // Superadmin: cross-tenant contested-cell scan
builder.Services.AddScoped<IMapDeletionService, MapDeletionService>();  // Map delete teardown shared by tenant-admin and superadmin
builder.Services.AddScoped<IAuditService, AuditService>();  // Phase 6: Audit logging service
builder.Services.AddScoped<INotificationService, NotificationService>();  // Notification system
builder.Services.AddScoped<ICookbookNotificationService, CookbookNotificationService>();  // "New foods" digest coalescing
builder.Services.AddScoped<ITimerService, TimerService>();  // Timer system
builder.Services.AddScoped<ITimerWarningService, TimerWarningService>();  // Timer warning tracking
builder.Services.AddScoped<IHmapImportService, HmapImportService>();  // .hmap file import service
builder.Services.AddScoped<IPublicMapTenantImportService, PublicMapTenantImportService>();  // public/public → tenant map import
builder.Services.AddSingleton<ImportLockService>();  // Import lock and cooldown management

// Large tile service for 400x400 WebP tiles (private maps)
builder.Services.AddScoped<ILargeTileService, LargeTileService>();
builder.Services.AddScoped<WebpDirtyCellBackstop>();  // Durable WebP regeneration backstop (DirtyWebpCells consumer)

// Public maps services (global, not tenant-scoped)
builder.Services.AddScoped<IPublicMapService, PublicMapService>();
builder.Services.AddSingleton<IAlignmentSolver, AlignmentSolver>();  // pure, order-independent source aligner
builder.Services.AddScoped<IPublicMapAnalysisService, PublicMapAnalysisService>();  // pre-merge analysis/preview
builder.Services.AddSingleton<IPublicMapGenerationService, PublicMapGenerationService>();
builder.Services.AddScoped<IHmapSourceService, HmapSourceService>();  // HMap source library service

// Cookbook food catalog + per-user food panels (tenant-scoped)
builder.Services.AddScoped<IFoodCatalogService, FoodCatalogService>();
builder.Services.AddScoped<ICookbookValueBackfill, CookbookValueBackfill>();
builder.Services.AddScoped<IFoodPanelService, FoodPanelService>();

// Register memory cache for preview URL signing service
builder.Services.AddMemoryCache();

// Register HttpClient factory for Discord webhook service
builder.Services.AddHttpClient();

// Add HttpClient for Web service cache invalidation
var webBaseUrl = builder.Configuration["WebBaseUrl"];
if (string.IsNullOrWhiteSpace(webBaseUrl))
{
    // Default to Aspire service discovery in development, Docker Compose in production
    webBaseUrl = builder.Environment.IsDevelopment() ? "https://web" : "http://web:8080";
}
builder.Services.AddHttpClient("Web", client =>
{
    client.BaseAddress = new Uri(webBaseUrl);
    client.Timeout = TimeSpan.FromSeconds(10); // Quick timeout for internal calls
});

// Register Discord webhook service
builder.Services.AddScoped<IDiscordWebhookService, DiscordWebhookService>();

// Register map preview service for Discord notifications
builder.Services.AddScoped<IMapPreviewService, MapPreviewService>();

// Register preview URL signing service for secure preview access (depends on IMemoryCache)
builder.Services.AddScoped<IPreviewUrlSigningService, PreviewUrlSigningService>();

// Register TileCacheService (singleton to cache tiles in memory and prevent blocking SSE connections)
builder.Services.AddSingleton<TileCacheService>();

// Zoom tile queue: background pre-generation of WebP tiles after upload
builder.Services.AddSingleton<ZoomTileQueueService>();
builder.Services.AddSingleton<ZoomTileBatchRegenerator>(); // plans each batch as distinct tiles, rebuilt once each

// Register IconCatalogService with container-friendly path resolution
// Priority:
// 1) IconCatalog:WwwrootPath (explicit override via env/config)
// 2) API container local path: /app/wwwroot (copied in Dockerfile)
// 3) Dev fallback: ../HnHMapperServer.Web/wwwroot
var iconCatalogOverride = builder.Configuration["IconCatalog:WwwrootPath"];
var iconPathCandidates = new[]
{
    iconCatalogOverride,
    Path.Combine(builder.Environment.ContentRootPath, "wwwroot"),
    Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "HnHMapperServer.Web", "wwwroot"))
};

var selectedIconWwwroot = iconPathCandidates.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && Directory.Exists(p!))
                         ?? iconPathCandidates[^1]!;

builder.Services.AddSingleton<IIconCatalogService>(sp =>
    new IconCatalogService(selectedIconWwwroot, sp.GetRequiredService<ILogger<IconCatalogService>>()));

// Register background services
builder.Services.AddHostedService<CharacterCleanupService>();
builder.Services.AddHostedService<MarkerReadinessService>();
//builder.Services.AddHostedService<MapCleanupService>();
builder.Services.AddHostedService<InvitationExpirationService>();
builder.Services.AddHostedService<TenantStorageVerificationService>(); // Phase 4: Storage quota verification
builder.Services.AddHostedService<PingCleanupService>(); // Ping cleanup service
builder.Services.AddHostedService<ZoomTileRebuildService>(); // Zoom tile rebuild service (safety net for missed tiles)
builder.Services.AddHostedService<ZoomTileProcessorService>(); // Fast zoom tile pre-generation from upload queue
builder.Services.AddHostedService<TimerCheckService>(); // Timer monitoring and notification service
builder.Services.AddHostedService<NotificationCleanupService>(); // Expired notification cleanup (30-min interval)
builder.Services.AddHostedService<PreviewCleanupService>(); // Map preview cleanup service (7 day retention)
builder.Services.AddHostedService<HmapTempCleanupService>(); // HMAP temp file cleanup service (7 day retention)
builder.Services.AddHostedService<OrphanedMarkerCleanupService>(); // Orphaned marker cleanup service
builder.Services.AddHostedService<TenantActivityFlushService>(); // Tenant activity flush service (2-min interval)
builder.Services.AddHostedService<PublicMapGenerationBackgroundService>(); // Public map tile generation
builder.Services.AddHostedService<LargeTileGenerationService>(); // Private map 400x400 WebP tile generation (pre-generates missing tiles every 30s)
builder.Services.AddHostedService<MapIntegrityCheckService>();
builder.Services.AddHostedService<CookbookValueBackfillService>(); // One-time repair of canonical food values (wiki -> game-client data); no-op once applied // Daily cross-tenant integrity scan; logs WARNING when issues found

// Configure shared data protection for cookie sharing with Web
var dataProtectionPath = Path.Combine(
    gridStorage,
    "DataProtection-Keys");

Directory.CreateDirectory(dataProtectionPath);

builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionPath))
    .SetApplicationName("HnHMapper");

// Add ASP.NET Core Identity with roles and EF stores
builder.Services
    .AddIdentity<ApplicationUser, IdentityRole>(options =>
    {
        options.User.RequireUniqueEmail = false;
        // Password policy: 6+ characters minimum
        options.Password.RequireDigit = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireNonAlphanumeric = false; // No special character required
        options.Password.RequireUppercase = false;
        options.Password.RequiredLength = 6;
    })
    .AddEntityFrameworkStores<ApplicationDbContext>()
    // Same stores with their queries in our code, so they are precompiled for the Native AOT build.
    .AddUserStore<PrecompilableUserStore>()
    .AddRoleStore<PrecompilableRoleStore>()
    .AddDefaultTokenProviders()
    .AddClaimsPrincipalFactory<HnHMapperServer.Infrastructure.Identity.TenantClaimsPrincipalFactory>();

// Configure security stamp validation interval for fast role/permission updates
builder.Services.Configure<SecurityStampValidatorOptions>(options =>
{
    options.ValidationInterval = TimeSpan.FromSeconds(10);
});

// Configure Identity's ApplicationCookie to match Web's cookie settings
builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.Name = "HnH.Auth";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.Cookie.Path = "/";
    options.ExpireTimeSpan = TimeSpan.FromDays(14);
    options.SlidingExpiration = true;
    options.LoginPath = "/api/auth/login";
    options.LogoutPath = "/api/auth/logout";
    options.AccessDeniedPath = "/api/auth/login";
    options.Events.OnRedirectToLogin = context =>
    {
        if (context.Request.Path.StartsWithSegments("/api") ||
            context.Request.Path.StartsWithSegments("/admin") ||
            context.Request.Path.StartsWithSegments("/map/api") ||
            context.Request.Path.StartsWithSegments("/map/updates"))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }
        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        if (context.Request.Path.StartsWithSegments("/api") ||
            context.Request.Path.StartsWithSegments("/admin") ||
            context.Request.Path.StartsWithSegments("/map/api") ||
            context.Request.Path.StartsWithSegments("/map/updates"))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return Task.CompletedTask;
            }
            context.Response.Redirect(context.RedirectUri);
            return Task.CompletedTask;
        };
    });

// Register authorization handlers for Phase 5 (multi-tenancy RBAC)
builder.Services.AddScoped<IAuthorizationHandler, SuperadminOnlyHandler>();
builder.Services.AddScoped<IAuthorizationHandler, TenantAdminHandler>();
builder.Services.AddScoped<IAuthorizationHandler, TenantPermissionHandler>();

builder.Services.AddAuthorization(options =>
{
    // Multi-tenancy authorization policies using type-safe constants and enums

    // Superadmin policy - global access to all tenants
    options.AddPolicy(AuthorizationConstants.Policies.SuperAdminOnly, policy =>
        policy.Requirements.Add(new SuperadminOnlyRequirement()));

    // Tenant admin policy - manage users within tenant
    options.AddPolicy(AuthorizationConstants.Policies.TenantAdmin, policy =>
        policy.Requirements.Add(new TenantAdminRequirement()));

    // Tenant permission policies - granular permissions per user (using Permission enum)
    options.AddPolicy(AuthorizationConstants.Policies.TenantMapAccess, policy =>
        policy.Requirements.Add(new TenantPermissionRequirement(Permission.Map)));

    options.AddPolicy(AuthorizationConstants.Policies.TenantMarkersAccess, policy =>
        policy.Requirements.Add(new TenantPermissionRequirement(Permission.Markers)));

    options.AddPolicy(AuthorizationConstants.Policies.TenantPointerAccess, policy =>
        policy.Requirements.Add(new TenantPermissionRequirement(Permission.Pointer)));

    options.AddPolicy(AuthorizationConstants.Policies.TenantUpload, policy =>
        policy.Requirements.Add(new TenantPermissionRequirement(Permission.Upload)));

    options.AddPolicy(AuthorizationConstants.Policies.TenantWriter, policy =>
        policy.Requirements.Add(new TenantPermissionRequirement(Permission.Writer)));
});

// Phase 7: Rate limiting configuration
builder.Services.AddRateLimiter(options =>
{
    // Per-tenant rate limit (100 requests per minute)
    options.AddPolicy("PerTenant", httpContext =>
    {
        var tenantId = httpContext.Items["TenantId"]?.ToString() ?? "anonymous";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: tenantId,
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5000,
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 10
            });
    });

    // Expensive operations: Tile uploads (20 per minute per tenant)
    options.AddPolicy("TileUpload", httpContext =>
    {
        var tenantId = httpContext.Items["TenantId"]?.ToString() ?? "anonymous";

        return RateLimitPartition.GetSlidingWindowLimiter(
            partitionKey: tenantId,
            factory: _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 100,               // 20 uploads per minute
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6           // 10-second segments
            });
    });

    // Token generation (prevent brute force): 10 tokens per hour
    options.AddPolicy("TokenGeneration", httpContext =>
    {
        var tenantId = httpContext.Items["TenantId"]?.ToString() ?? "anonymous";

        return RateLimitPartition.GetTokenBucketLimiter(
            partitionKey: tenantId,
            factory: _ => new TokenBucketRateLimiterOptions
            {
                TokenLimit = 10,
                ReplenishmentPeriod = TimeSpan.FromHours(1),
                TokensPerPeriod = 5,
                AutoReplenishment = true
            });
    });

    // Preview image access (prevent bulk harvesting): 60 per minute per IP
    options.AddPolicy("PreviewAccess", httpContext =>
    {
        var ipAddress = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: ipAddress,
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 60,                // 60 requests per minute
                Window = TimeSpan.FromMinutes(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 5
            });
    });

    // Self-service onboarding limits. All keyed by client IP: the limiter runs before authentication, and the
    // Web app forwards the browser's address in X-Forwarded-For (otherwise every web user would share the
    // web container's bucket).
    static string ClientIp(HttpContext httpContext)
    {
        var forwardedFor = httpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        return !string.IsNullOrEmpty(forwardedFor)
            ? forwardedFor.Split(',')[0].Trim()
            : httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }

    static RateLimitPartition<string> FixedWindow(string name, HttpContext httpContext, int permits, TimeSpan window) =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"{name}:{ClientIp(httpContext)}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permits,
                Window = window,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            });

    options.AddPolicy("Register", httpContext => FixedWindow("register", httpContext, 5, TimeSpan.FromHours(1)));
    options.AddPolicy("Login", httpContext => FixedWindow("login", httpContext, 20, TimeSpan.FromMinutes(1)));
    options.AddPolicy("TenantCreate", httpContext => FixedWindow("tenant-create", httpContext, 3, TimeSpan.FromHours(1)));
    options.AddPolicy("InviteRedeem", httpContext => FixedWindow("invite-redeem", httpContext, 10, TimeSpan.FromMinutes(1)));
    options.AddPolicy("InviteValidate", httpContext => FixedWindow("invite-validate", httpContext, 30, TimeSpan.FromMinutes(1)));

    // Anonymous .hmap contributions: 2 per hour per IP
    options.AddPolicy("HmapContribution", httpContext =>
    {
        // Check X-Forwarded-For header first (for reverse proxy scenarios)
        var forwardedFor = httpContext.Request.Headers["X-Forwarded-For"].FirstOrDefault();
        var ipAddress = !string.IsNullOrEmpty(forwardedFor)
            ? forwardedFor.Split(',')[0].Trim()
            : httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"contribute:{ipAddress}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 2,
                Window = TimeSpan.FromHours(1),
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 0
            });
    });

    // Global concurrency limit (1000 concurrent requests)
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
    {
        return RateLimitPartition.GetConcurrencyLimiter(
            partitionKey: "global",
            factory: _ => new ConcurrencyLimiterOptions
            {
                PermitLimit = 2000,             // 1000 concurrent requests
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                QueueLimit = 1000
            });
    });

    // Custom rejection response
    options.OnRejected = async (context, token) =>
    {
        // One Warning per rejection: the request log no longer records 4xx, so this is the only log of a 429.
        // Policy + route template only - never Request.Path (/client/{token} carries the secret) or the IP.
        // When the global limiter rejected, the endpoint's policy is still named; the
        // aspnetcore.rate_limiting.requests metric's result tag (global_limiter / endpoint_limiter) tells them apart.
        var endpoint = context.HttpContext.GetEndpoint();
        var policy = endpoint?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName ?? "(global)";
        var route = (endpoint as RouteEndpoint)?.RoutePattern.RawText ?? "(unmatched)";
        context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger("HnHMapperServer.Api.RateLimiting")
            .LogWarning("Rate limit exceeded: policy {Policy}, {Method} {Route}",
                policy, context.HttpContext.Request.Method, route);

        context.HttpContext.Response.StatusCode = 429;

        // Try to get retry-after metadata
        var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfterValue)
            ? retryAfterValue.TotalSeconds
            : (double?)null;

        await context.HttpContext.Response.WriteAsJsonAsync(new ProgramResponse(
            error: "RateLimitExceeded",
            message: "Too many requests. Please try again later.",
            retryAfter: retryAfter
        ), ApiJson.WebTypeInfo<global::HnHMapperServer.Api.Json.ProgramResponse>(), cancellationToken: token);
    };
});

// Add output caching for tile images
// This provides fast in-memory caching of tile responses, reducing disk I/O
builder.Services.AddOutputCache(options =>
{
    // Default cache policy for tiles: 60 seconds in-memory cache
    options.AddBasePolicy(builder => builder.Expire(TimeSpan.FromSeconds(60)));
});

// Configure forwarded headers for reverse proxy support (Caddy/nginx)
// Allows proper HTTPS detection and client IP forwarding when behind a proxy
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Trust all proxies in container network (Caddy is our trusted proxy)
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

// Add CORS only if explicitly enabled (disabled by default for security)
// When Web and API share the same domain (via reverse proxy), CORS is not needed
// Only enable if you need browser-based cross-origin API calls
var enableCors = builder.Configuration.GetValue<bool>("EnableCors", false);
if (enableCors)
{
    var allowedOrigins = builder.Configuration.GetSection("CorsAllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
    builder.Services.AddCors(options =>
    {
        options.AddPolicy("AllowWebFrontend", policy =>
        {
            if (allowedOrigins.Length > 0)
            {
                // Production: restrict to specific origins
                policy.WithOrigins(allowedOrigins)
                      .AllowAnyMethod()
                      .AllowAnyHeader()
                      .AllowCredentials();
            }
            else
            {
                // Development fallback: allow any origin (insecure, use only in dev)
                policy.SetIsOriginAllowed(_ => true)
                      .AllowAnyMethod()
                      .AllowAnyHeader()
                      .AllowCredentials();
            }
        });
    });
}

// Configure JSON serialization for HTTP responses (SSE, API endpoints)
// Use camelCase to match JavaScript conventions - .NET JSInterop handles this automatically
// for Blazor components, but HTTP/SSE responses need explicit configuration
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    // Source-generated metadata for every request/response type (the Native AOT build has no reflection-based JSON).
    // First in the chain, so the JIT build serializes with the same metadata.
    options.SerializerOptions.TypeInfoResolverChain.Insert(0, HnHMapperServer.Api.Json.ApiJsonContext.Default);
});

// Enable response compression (Brotli + Gzip) for API responses
// Note: SSE endpoint (/map/updates) is excluded via NoCompressionForContentTypeAttribute
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.BrotliCompressionProvider>();
    options.Providers.Add<Microsoft.AspNetCore.ResponseCompression.GzipCompressionProvider>();

    // Exclude SSE content type from compression (breaks streaming)
    options.MimeTypes = Microsoft.AspNetCore.ResponseCompression.ResponseCompressionDefaults.MimeTypes
        .Where(mimeType => mimeType != "text/event-stream");
});

var app = builder.Build();

// Ensure grid storage directory exists BEFORE database creation
Directory.CreateDirectory(gridStorage);
Directory.CreateDirectory(Path.Combine(gridStorage, "grids"));

// Diagnostic: log raw vs resolved storage and data protection path
app.Logger.LogInformation(
    "GridStorage (raw): {Raw} | GridStorage (resolved): {Resolved} | DataProtection: {DP}",
    configuredGridStorage ?? "(null)", gridStorage, dataProtectionPath);

// Apply EF Core migrations and seed database
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

    // MigrationsArePresent: EF discovers migrations by reflection. If the Native AOT trimmer ever drops them
    // (see NativeAot.rd.xml), Migrate() applies nothing and reports success - refuse to start instead.
    if (!db.Database.GetMigrations().Any())
    {
        throw new InvalidOperationException(
            "No EF Core migrations were found in HnHMapperServer.Infrastructure. In a Native AOT build this means " +
            "they were trimmed away - check NativeAot.rd.xml.");
    }

    db.Database.Migrate();

    // Seed Identity roles and optional bootstrap admin
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
    var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
    var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

    // Seed Identity roles (including "Users" for admin-lite user management and "SuperAdmin" for multi-tenancy)
    var roles = new[] { "Admin", "SuperAdmin", "Users", "Writer", "Pointer", "Map", "Markers", "Upload" };
    foreach (var role in roles)
    {
        if (!await roleManager.RoleExistsAsync(role))
        {
            var result = await roleManager.CreateAsync(new IdentityRole(role));
            if (!result.Succeeded)
            {
                logger.LogError("Failed creating role {Role}: {Errors}", role, string.Join(", ", result.Errors.Select(e => e.Description)));
            }
        }
    }

    // Ensure default tenant exists before bootstrapping admin
    const string defaultTenantId = "default-tenant-1";
    var defaultTenant = await db.FindTenantAsync(defaultTenantId);
    if (defaultTenant == null)
    {
        defaultTenant = new TenantEntity
        {
            Id = defaultTenantId,
            Name = defaultTenantId,
            StorageQuotaMB = 1024,
            CurrentStorageMB = 0,
            CreatedAt = DateTime.UtcNow,
            IsActive = true
        };
        db.Tenants.Add(defaultTenant);
        await db.SaveChangesAsync();
        logger.LogInformation("Created default tenant: {TenantId}", defaultTenantId);
    }

    var bootstrapEnabled = configuration.GetValue<bool>("BootstrapAdmin:Enabled");
    if (bootstrapEnabled)
    {
        var adminUser = configuration.GetValue<string>("BootstrapAdmin:Username") ?? "admin";
        var adminPass = configuration.GetValue<string>("BootstrapAdmin:Password") ?? "admin123!";

        var user = await userManager.FindByNameAsync(adminUser);
        if (user == null)
        {
            user = new ApplicationUser { UserName = adminUser };
            var create = await userManager.CreateAsync(user, adminPass);
            if (!create.Succeeded)
            {
                logger.LogError("Failed creating bootstrap admin: {Errors}", string.Join(", ", create.Errors.Select(e => e.Description)));
            }
            else
            {
                var addRoles = await userManager.AddToRolesAsync(user, roles);
                if (!addRoles.Succeeded)
                {
                    logger.LogError("Failed assigning roles to bootstrap admin: {Errors}", string.Join(", ", addRoles.Errors.Select(e => e.Description)));
                }
                else
                {
                    // Link admin user to default tenant with TenantAdmin role
                    var tenantUser = new TenantUserEntity
                    {
                        TenantId = defaultTenantId,
                        UserId = user.Id,
                        Role = TenantRole.TenantAdmin,
                        JoinedAt = DateTime.UtcNow,
                        PendingApproval = false,
                        JoinSource = HnHMapperServer.Core.Constants.MembershipJoinSources.Bootstrap
                    };
                    db.TenantUsers.Add(tenantUser);
                    await db.SaveChangesAsync();

                    // Give admin all permissions
                    var permissions = new[] { Permission.Map, Permission.Markers, Permission.Pointer, Permission.Upload, Permission.Writer };
                    foreach (var permission in permissions)
                    {
                        db.TenantPermissions.Add(new TenantPermissionEntity
                        {
                            TenantUserId = tenantUser.Id,
                            Permission = permission
                        });
                    }
                    await db.SaveChangesAsync();

                    logger.LogWarning("Bootstrap admin created and linked to default tenant. CHANGE PASSWORD IMMEDIATELY.");
                }
            }
        }
        else
        {
            // Ensure existing admin is linked to default tenant
            var existingTenantUser = await db.TenantUsers
                .FirstOrDefaultAsync(tu => tu.UserId == user.Id && tu.TenantId == defaultTenantId);

            if (existingTenantUser == null)
            {
                var tenantUser = new TenantUserEntity
                {
                    TenantId = defaultTenantId,
                    UserId = user.Id,
                    Role = TenantRole.TenantAdmin,
                    JoinedAt = DateTime.UtcNow,
                    PendingApproval = false,
                    JoinSource = HnHMapperServer.Core.Constants.MembershipJoinSources.Bootstrap
                };
                db.TenantUsers.Add(tenantUser);
                await db.SaveChangesAsync();

                // Give admin all permissions
                var permissions = new[] { Permission.Map, Permission.Markers, Permission.Pointer, Permission.Upload, Permission.Writer };
                foreach (var permission in permissions)
                {
                    db.TenantPermissions.Add(new TenantPermissionEntity
                    {
                        TenantUserId = tenantUser.Id,
                        Permission = permission
                    });
                }
                await db.SaveChangesAsync();

                logger.LogInformation("Linked existing admin user to default tenant.");
            }
        }
    }

    // Run token migration to update existing tokens to tenant-prefixed format
    var tokenMigration = scope.ServiceProvider.GetRequiredService<TokenMigrationService>();
    await tokenMigration.MigrateTokensAsync();
}

// Configure the HTTP request pipeline

// Use forwarded headers early to ensure HTTPS scheme detection works
app.UseForwardedHeaders();

// Enable response compression (must be early in pipeline, before other middleware)
app.UseResponseCompression();

// Enable detailed exception page in Development
if (app.Environment.IsDevelopment())
{
    app.UseDeveloperExceptionPage();
}

// Request log = Serilog's default levels: exception or 5xx -> Error, everything else Information, which the
// RequestLoggingMiddleware=Warning override filters out. 4xx are client outcomes, counted per route template
// (no token) by the http.server.request.duration metric; code with an actionable 4xx logs the reason itself.
app.UseSerilogRequestLogging();

// Use CORS only if enabled (disabled by default for security)
if (app.Configuration.GetValue<bool>("EnableCors", false))
{
    app.UseCors("AllowWebFrontend");
}

// Enable rate limiting (must be before authentication)
// Protects endpoints from excessive concurrent requests
app.UseRateLimiter();

// Use ASP.NET Core authentication and authorization
app.UseAuthentication();

// Enable tenant context middleware (must be after authentication)
app.UseMiddleware<TenantContextMiddleware>();

app.UseAuthorization();

// Enable output caching for tile endpoints
app.UseOutputCache();

// Map endpoints
// Identity-based endpoints will replace legacy auth endpoints
// app.MapAuthEndpoints(); // legacy
app.MapIdentityEndpoints();
app.MapClientEndpoints();
app.MapMapEndpoints();
app.MapCustomMarkerEndpoints();
app.MapRoadEndpoints();
app.MapPingEndpoints();
app.MapNotificationEndpoints(); // Notification system endpoints
app.MapTimerEndpoints(); // Timer system endpoints
app.MapInvitationEndpoints();
app.MapTenantSelfServiceEndpoints();
app.MapSuperadminAccountEndpoints();
app.MapTenantAdminEndpoints(); // Phase 5: Tenant admin endpoints (RBAC)
app.MapMapAdminEndpoints(); // Map admin endpoints (tenant-scoped map management)
app.MapSuperadminEndpoints(); // Phase 5: Superadmin endpoints (global tenant management)
app.MapAuditEndpoints(); // Phase 6: Audit log viewer endpoints
app.MapDatabaseEndpoints();
app.MapPublicMapEndpoints(); // Public map viewing (no auth required)
app.MapPublicContributionEndpoints(); // Public .hmap contributions (anonymous, rate limited)
app.MapCookbookEndpoints(); // Cookbook food catalog (global) + superadmin import

// Public version endpoint - returns build information (no authentication required)
app.MapGet("/version", (IBuildInfoProvider buildInfo) => 
{
    return Results.Json(buildInfo.Get("api"), ApiJson.WebTypeInfo<global::HnHMapperServer.Core.Models.BuildInfo>());
}).AllowAnonymous();

// Handle stray Identity UI redirects that may appear in logs/tools
app.MapGet("/Account/Login", () => Results.Unauthorized()).DisableAntiforgery();

// Map Aspire default endpoints (health checks)
app.MapDefaultEndpoints();

// A route mapped twice for one method answers every request with a 500 (AmbiguousMatchException); ASP.NET Core does
// not refuse it at start-up, so say so here.
foreach (var duplicate in HnHMapperServer.Api.Diagnostics.DuplicateRouteDetector.Find(
             ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)))
{
    app.Logger.LogError(
        "Route {Method} {Route} is registered {Count} times ({Endpoints}); every request to it will fail with 500",
        duplicate.Method, duplicate.Route, duplicate.Endpoints.Count, string.Join(" | ", duplicate.Endpoints));
}

app.Logger.LogInformation("HnH Mapper API started. Use Aspire dashboard to view endpoints.");

try
{
    app.Run();
}
finally
{
    Log.CloseAndFlush();
}
