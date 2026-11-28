// Named types for the JSON payloads that used to be anonymous types - source-generated System.Text.Json (the
// Native AOT API has no reflection-based serialization) cannot describe anonymous types. Member names and order are
// those of the anonymous types they replace, so the JSON is unchanged. Generated once by a codemod, now ordinary
// source: edit freely, and register any type that is serialized in the assembly's JsonSerializerContext.

namespace HnHMapperServer.Api.Json;

internal sealed record AssignUserToTenantResponse(string message, string tenantId, string tenantName, string role, global::System.Collections.Generic.List<string> permissions);

internal sealed record AuditRejectedUploadResponse(string Reason, string? ThreatName, string? FileName, long FileSizeBytes, string? ScanEngine);

internal sealed record ChangePasswordResponse(string message);

internal sealed record CreateOwnTenantResponse(string? tenantId, string? tenantName);

internal sealed record CreateOwnTenantResponse2(string? error, bool notEligible);

internal sealed record CreateOwnTokenResponse(bool Success, string Token, string Url);

internal sealed record DeletePanelResponse(bool deleted);

internal sealed record DeleteTenantMapResponse(string message, int mapId, string mapName, int tilesDeleted, int customMarkersDeleted, int gridsDeleted, int filesDeleted, double megabytesFreed, global::System.Collections.Generic.List<string> warnings);

internal sealed record ExecuteQueryResponse(global::System.Collections.Generic.List<string> Columns, global::System.Collections.Generic.List<global::System.Collections.Generic.Dictionary<string, object?>> Rows, int RowCount, string Error);

internal sealed record FoodUploadResponse(string error);

internal sealed record ErrorDetailsResponse(string error, string details);

internal sealed record HmapSourceInUseResponse(string error, global::System.Collections.Generic.List<string> publicMapsUsing);

/// <summary>One overlay of GET /map/api/v1/overlays (Data = base64 of the 1250-byte bitpack).</summary>
internal sealed record OverlayResponseItem(int MapId, int X, int Y, string Type, string Data, global::System.DateTime UpdatedAt);

internal sealed record GenerateFromHmapSourcesResponse(string message, string publicMapId, string statusUrl);

internal sealed record GetAllCustomMarkersResponse(int page, int pageSize, int totalCount, int totalPages, global::System.Collections.Generic.List<global::HnHMapperServer.Core.DTOs.GlobalCustomMarkerDto> customMarkers);

internal sealed record GetAllMapsResponse(int page, int pageSize, int totalCount, int totalPages, global::System.Collections.Generic.List<global::HnHMapperServer.Core.DTOs.GlobalMapDto> maps);

internal sealed record GetAllMarkersResponse(int page, int pageSize, int totalCount, int totalPages, global::System.Collections.Generic.List<global::HnHMapperServer.Core.DTOs.GlobalMarkerDto> markers);

internal sealed record GetConfigResponse(string Title, string[] Permissions, string TenantRole, int? MainMapId, bool AllowGridUpdates, bool AllowNewMaps);

internal sealed record GetGridIdsItem(int x, int y, string gridId);

internal sealed record GetImportStatusResponse(bool isImporting, bool canImport, double cooldownSeconds);

internal sealed record GetMapsItem(int ID, GetMapsItem2 MapInfo, int Size);

internal sealed record GetMapsItem2(string Name, bool Hidden, int Priority, int Revision, bool IsMainMap, int? DefaultStartX, int? DefaultStartY);

internal sealed record GetOptionsResponse(bool enabled, bool eligible, string? reason);

internal sealed record GetOwnTokensItem(string Value, global::System.Collections.Generic.List<string> Permissions, string Url);

internal sealed record GetPendingUsersResponse(string UserId, string Username, global::System.DateTime RequestedAt, string? InvitationCode);

internal sealed record GetPublicImportPreviewResponse(string error, string message);

internal sealed record GetPublicMapGenerationStatusResponse(string PublicMapId, string Status, int Progress, int TileCount, global::System.DateTime? LastGeneratedAt, int? LastGenerationDurationSeconds, string? Error, bool IsCurrentlyRunning);

internal sealed record GetSchemaResponse(string Name, string Type, bool IsNullable, bool IsPrimaryKey);

internal sealed record GetSchemaResponse2(string TableName, global::System.Collections.Generic.List<object> Columns);

internal sealed record GetSchemaResponse3(global::System.Collections.Generic.List<object> Tables);

internal sealed record GetTablesResponse(string Name, int RowCount);

internal sealed record GetTenantCustomMarkersDataItem(int Id, int MapId, string GridId, int CoordX, int CoordY, int X, int Y, string Title, string? Description, string Icon, string CreatedBy, global::System.DateTime PlacedAt, global::System.DateTime UpdatedAt, bool Hidden);

internal sealed record GetTenantMapViewDataItem(int Id, string Name, int Map, GetTenantMapViewDataItem2 Position, string Image, bool Hidden, long MinReady, long MaxReady, bool Ready);

internal sealed record GetTenantMapViewDataItem2(int X, int Y);

internal sealed record GetTenantMapViewDataItem3(int ID, GetTenantMapViewDataItem4 MapInfo, int Size);

internal sealed record GetTenantMapViewDataItem4(string Name, bool Hidden, int Priority, int Revision, bool IsMainMap);

internal sealed record GetTenantMapViewDataItem5(string Title, string[] Permissions, int? MainMapId);

internal sealed record GetTenantMapViewDataResponse(global::System.Collections.Generic.List<GetTenantMapViewDataItem> Markers, global::System.Collections.Generic.List<GetTenantMapViewDataItem3> Maps, GetTenantMapViewDataItem5 Config);

internal sealed record GetTenantTokensResponse(string Token, string Username, global::System.Collections.Generic.List<string> Permissions, string Url);

internal sealed record GetUnassignedUsersItem(string userId, string? username, string? discordName, global::System.DateTime? registeredAt);

internal sealed record GetUnreadCountResponse(int count);

internal sealed record GetUserTenantsResponse(string tenantId, string tenantName, string role, global::System.Collections.Generic.List<string> permissions, double storageUsageMB, int storageQuotaMB, bool isActive, global::System.DateTime joinedAt, string joinSource);

internal sealed record GridUploadResponse(string error, string detail);

internal sealed record HandleContributionResponse(string originalFileName, string uploadTimestamp, string clientIp, long fileSizeBytes, string publicMapSlug, string contributionId);

internal sealed record HandleContributionResponse2(bool success, string contributionId, string message);

internal sealed record ImportHmapFileResponse(string? error, double cooldownSeconds);

internal sealed record ImportHmapFileResponse2(bool success, string error, bool cleanedUp);

internal sealed record ImportHmapFileResponse3(bool success, int mapsCreated, int gridsImported, int gridsSkipped, int tilesRendered, global::System.Collections.Generic.List<int> affectedMapIds, double duration);

internal sealed record ImportPublicMapResponse(bool success, string? errorCode, string? error);

internal sealed record ImportPublicMapResponse2(string? publicMapId, int targetMapId, bool createdNewMap, int tilesAdded, int tilesSkipped, int markersAdded, int markersSkipped, long bytesAdded, double durationSeconds);

internal sealed record ImportPublicMapResponse3(bool success, int targetMapId, bool createdNewMap, int tilesAdded, int tilesSkipped, int markersAdded, int markersSkipped, long bytesAdded, double duration);

internal sealed record InvalidateWebMapTileCacheResponse(string tenantId, int mapId);

internal sealed record ListActivePublicMapsItem(string Id, string Name, string Url, int? MinX, int? MaxX, int? MinY, int? MaxY, bool HasBounds);

internal sealed record LoginResponse(string tenantId, string tenantName, string role, global::System.Collections.Generic.List<string> permissions);

internal sealed record LoginResponse2(string userId, string? username, global::System.Collections.Generic.List<object> tenants, bool hasNoTenant);

internal sealed record MarkAsReadResponse(bool success);

internal sealed record MeResponse(bool authenticated);

internal sealed record MeResponse2(bool authenticated, string username, string[] roles, string[] auths);

internal sealed record ProcessBatchItem(string tenantId, int mapId, int baseX, int baseY);

internal sealed record ProcessExpiredTimerResponse(int? markerId, int? customMarkerId);

internal sealed record ProgramResponse(string error, string message, double? retryAfter);

internal sealed record PurgeOrphanedMapDataResponse(int TileRowsDeleted, int DirectoriesDeleted, long DirectoryBytesFreed, int GridFilesDeleted, long GridFileBytesFreed);

internal sealed record PurgeTenantDataResponse(int Maps, int Grids, int Tiles, int Markers, int CustomMarkers, int Roads, int Pings, int Overlays, int Timers, int Notifications, int PublicMapSources, int FilesDeleted, long BytesFreed);

internal sealed record RebuildAllDriftedWebpTilesResponse(int MapsRebuilt, int FilesDeleted, double MegabytesFreed, global::System.Collections.Generic.List<string> SkippedMissingSources, int SkippedEmptyFilesOnly);

internal sealed record RebuildWebpTilesResponse(int FilesDeleted, double MegabytesFreed);

internal sealed record RegisterResponse(string userId, string username, bool joined, bool awaitingAssignment, string message);

internal sealed record RegisterResponse2(string userId, string username, bool joined, bool awaitingAssignment, string? inviteError, string message);

internal sealed record RegisterResponse3(string userId, string username, bool joined, string? tenantId, string? tenantName, global::System.Collections.Generic.List<string> permissions, string message);

internal sealed record RepairMissingTileSourcesResponse(int MissingRows, int RowsRepointed, int GridsRearmed, int AmbiguousSkipped, int CellsHeldForRestore, int Unrecoverable, global::System.Collections.Generic.List<string> RestoreKeys, global::System.Collections.Generic.List<string> UnkeyedRows);

internal sealed record SelectTenantResponse(string selectedTenant, string role, global::System.Collections.Generic.List<string> permissions);

internal sealed record SendProgressEventResponse(string phase, int current, int total, string itemName, int phaseNumber, int totalPhases, double overallPercent, double elapsedSeconds, double itemsPerSecond);

internal sealed record SetMainMapResponse(string message, int? mainMapId);

internal sealed record UpdateConfigResponse(string key, string value);

internal sealed record UpdateStorageQuotaResponse(int storageQuotaMB);

internal sealed record UpdateStorageQuotaResponse2(string message, int oldQuota, int newQuota);

internal sealed record UpdateTenantStatusResponse(bool isActive);

internal sealed record UpdateTenantStatusResponse2(string message, string tenantId, bool isActive);

internal sealed record WatchGridUpdatesItem(string Name, bool Hidden, int Priority, int Revision, int? DefaultStartX, int? DefaultStartY);

internal sealed record WatchGridUpdatesResponse(int MapId, int Revision);

internal sealed record WatchGridUpdatesResponse2(int ID, WatchGridUpdatesItem MapInfo, int Size);

internal sealed record WatchGridUpdatesResponse3(int Id);

internal sealed record WatchGridUpdatesResponse4(global::System.Collections.Generic.List<global::HnHMapperServer.Core.Models.Character> Updates, global::System.Collections.Generic.List<int> Deletions);

internal sealed record WipeMapRegionResponse(int X1, int Y1, int X2, int Y2, int Grids, int Markers, int Timers, int Zoom0Tiles, int Overlays, int FilesDeleted, long BytesFreed);
