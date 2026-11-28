using HnHMapperServer.Core.DTOs;
using HnHMapperServer.Infrastructure.Data;
using HnHMapperServer.Services.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HnHMapperServer.Services.Services;

/// <summary>
/// Implementation of timer service.
/// Manages creation, retrieval, and lifecycle of timers (both marker and standalone).
/// </summary>
public class TimerService : ITimerService
{
    private readonly ApplicationDbContext _db;
    private readonly ILogger<TimerService> _logger;

    public TimerService(
        ApplicationDbContext db,
        ILogger<TimerService> logger)
    {
        _db = db;
        _logger = logger;
    }

    /// <summary>
    /// Create a new timer.
    /// </summary>
    public async Task<TimerDto> CreateAsync(CreateTimerDto dto, string userId, string tenantId)
    {
        var entity = new TimerEntity
        {
            TenantId = tenantId,
            UserId = userId,
            Type = dto.Type,
            MarkerId = dto.MarkerId,
            CustomMarkerId = dto.CustomMarkerId,
            Title = dto.Title,
            Description = dto.Description,
            ReadyAt = dto.ReadyAt,
            CreatedAt = DateTime.UtcNow,
            IsCompleted = false,
            NotificationSent = false,
            PreExpiryWarningSent = false
        };

        _db.Timers.Add(entity);
        await _db.SaveChangesAsync();

        _logger.LogInformation(
            "Created timer {Id} of type {Type} for tenant {TenantId}, ready at {ReadyAt}",
            entity.Id, entity.Type, entity.TenantId, entity.ReadyAt);

        return MapToDto(entity);
    }

    /// <summary>
    /// Get a timer by ID.
    /// </summary>
    public async Task<TimerDto?> GetByIdAsync(int id)
    {
        var entity = await FindForCurrentTenantAsync(id);
        return entity == null ? null : MapToDto(entity);
    }

    // Tenant isolation is explicit (no global query filter): a null tenant matches no rows.
    // Replaces DbSet.FindAsync, whose internal query cannot be precompiled for the Native AOT API.
    private Task<TimerEntity?> FindForCurrentTenantAsync(int id)
    {
        var tenantId = _db.CurrentTenantId;
        return _db.Timers.FirstOrDefaultAsync(t => t.TenantId == tenantId && t.Id == id);
    }

    // Background paths (TimerCheckService, no request): the id comes from a tenant-scoped query the caller just
    // ran on this context, so the lookup is by primary key and returns that tracked entity - what FindAsync did.
    private Task<TimerEntity?> FindTrackedOrByKeyAsync(int id)
        => _db.Timers.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Id == id);

    /// <summary>
    /// Get timers for a specific tenant.
    /// </summary>
    public async Task<List<TimerDto>> GetTenantTimersAsync(
        string tenantId,
        bool includeCompleted = false,
        int limit = 100)
    {
        var entities = await _db.Timers
            .Where(t => t.TenantId == tenantId)
            .Where(t => includeCompleted || !t.IsCompleted)
            .OrderBy(t => t.ReadyAt)
            .Take(limit)
            .ToListAsync();

        return entities.Select(MapToDto).ToList();
    }

    /// <summary>
    /// Get timers for a specific user.
    /// </summary>
    public async Task<List<TimerDto>> GetUserTimersAsync(
        string userId,
        bool includeCompleted = false,
        int limit = 100)
    {
        var tenantId = _db.CurrentTenantId;
        var entities = await _db.Timers
            .Where(t => t.TenantId == tenantId && t.UserId == userId)
            .Where(t => includeCompleted || !t.IsCompleted)
            .OrderBy(t => t.ReadyAt)
            .Take(limit)
            .ToListAsync();

        return entities.Select(MapToDto).ToList();
    }

    /// <summary>
    /// Get timers for a specific marker.
    /// </summary>
    public async Task<List<TimerDto>> GetMarkerTimersAsync(int markerId)
    {
        var tenantId = _db.CurrentTenantId;
        var entities = await _db.Timers
            .Where(t => t.TenantId == tenantId && t.MarkerId == markerId && !t.IsCompleted)
            .OrderBy(t => t.ReadyAt)
            .ToListAsync();

        return entities.Select(MapToDto).ToList();
    }

    /// <summary>
    /// Get timers for a specific custom marker.
    /// </summary>
    public async Task<List<TimerDto>> GetCustomMarkerTimersAsync(int customMarkerId)
    {
        var tenantId = _db.CurrentTenantId;
        var entities = await _db.Timers
            .Where(t => t.TenantId == tenantId && t.CustomMarkerId == customMarkerId && !t.IsCompleted)
            .OrderBy(t => t.ReadyAt)
            .ToListAsync();

        return entities.Select(MapToDto).ToList();
    }

    /// <summary>
    /// Query timers with filtering.
    /// </summary>
    public async Task<List<TimerDto>> QueryAsync(TimerQuery query)
    {
        var tenantId = _db.CurrentTenantId;
        var filterTenantId = query.TenantId;
        var userId = query.UserId;
        var type = query.Type;
        var markerId = query.MarkerId;
        var customMarkerId = query.CustomMarkerId;
        // Nullable flags as HasValue + value: the query precompiler does not lift bool to bool? like C# does.
        var hasIsCompleted = query.IsCompleted.HasValue;
        var isCompleted = query.IsCompleted.GetValueOrDefault();
        var hasIsReady = query.IsReady.HasValue;
        var isReady = query.IsReady.GetValueOrDefault();
        var now = DateTime.UtcNow;
        var offset = query.Offset;
        var limit = query.Limit;

        // One static query (optional filters as "argument == null || ..."), so it can be precompiled.
        var entities = await _db.Timers
            .Where(t => t.TenantId == tenantId)
            .Where(t => filterTenantId == null || t.TenantId == filterTenantId)
            .Where(t => userId == null || t.UserId == userId)
            .Where(t => type == null || t.Type == type)
            .Where(t => markerId == null || t.MarkerId == markerId)
            .Where(t => customMarkerId == null || t.CustomMarkerId == customMarkerId)
            .Where(t => !hasIsCompleted || t.IsCompleted == isCompleted)
            .Where(t => !hasIsReady || (isReady ? t.ReadyAt <= now : t.ReadyAt > now))
            .OrderBy(t => t.ReadyAt)
            .Skip(offset)
            .Take(limit)
            .ToListAsync();

        return entities.Select(MapToDto).ToList();
    }

    /// <summary>
    /// Update a timer.
    /// </summary>
    public async Task<TimerDto?> UpdateAsync(int id, UpdateTimerDto dto, string userId)
    {
        var entity = await FindForCurrentTenantAsync(id);
        if (entity == null)
            return null;

        // Authorization check: user can only update their own timers
        if (entity.UserId != userId)
            return null;

        // Update fields if provided
        if (dto.Title != null)
            entity.Title = dto.Title;

        if (dto.Description != null)
            entity.Description = dto.Description;

        if (dto.ReadyAt != null)
        {
            entity.ReadyAt = dto.ReadyAt.Value;
            // Reset notification flags if time changed
            entity.NotificationSent = false;
            entity.PreExpiryWarningSent = false;
        }

        await _db.SaveChangesAsync();

        _logger.LogInformation(
            "Updated timer {Id} for user {UserId}",
            id, userId);

        return MapToDto(entity);
    }

    /// <summary>
    /// Delete a timer.
    /// </summary>
    public async Task<bool> DeleteAsync(int id, string userId)
    {
        var entity = await FindForCurrentTenantAsync(id);
        if (entity == null)
            return false;

        // Authorization check
        if (entity.UserId != userId)
            return false;

        _db.Timers.Remove(entity);
        await _db.SaveChangesAsync();

        _logger.LogInformation(
            "Deleted timer {Id} for user {UserId}",
            id, userId);

        return true;
    }

    /// <summary>
    /// Complete a timer manually.
    /// </summary>
    public async Task<bool> CompleteAsync(int id, string userId)
    {
        var entity = await FindForCurrentTenantAsync(id);
        if (entity == null)
            return false;

        // Authorization check
        if (entity.UserId != userId)
            return false;

        entity.IsCompleted = true;

        // Add to history
        var history = new TimerHistoryEntity
        {
            TimerId = entity.Id,
            TenantId = entity.TenantId,
            CompletedAt = DateTime.UtcNow,
            Duration = (int)(DateTime.UtcNow - entity.CreatedAt).TotalMinutes,
            Type = entity.Type,
            MarkerId = entity.MarkerId,
            CustomMarkerId = entity.CustomMarkerId,
            Title = entity.Title
        };

        _db.TimerHistory.Add(history);
        await _db.SaveChangesAsync();

        _logger.LogInformation(
            "Completed timer {Id} for user {UserId}",
            id, userId);

        return true;
    }

    /// <summary>
    /// Get timers that need processing (for background service).
    /// </summary>
    public async Task<List<TimerEntity>> GetTimersNeedingProcessingAsync(string tenantId)
    {
        var now = DateTime.UtcNow;

        // Get timers that are:
        // - Not completed
        // - Either expired or nearing expiry (within pre-warning time)
        var cutoff = now.AddMinutes(5); // Include timers within 5 minutes of expiry
        var timers = await _db.Timers
            .IgnoreQueryFilters() // Background service (no HttpContext): explicit tenant
            .Where(t => t.TenantId == tenantId && !t.IsCompleted)
            .Where(t => t.ReadyAt <= cutoff)
            .ToListAsync();

        return timers;
    }

    /// <summary>
    /// Mark a timer as having sent its notification.
    /// </summary>
    public async Task MarkNotificationSentAsync(int id)
    {
        var entity = await FindTrackedOrByKeyAsync(id);
        if (entity != null)
        {
            entity.NotificationSent = true;
            entity.IsCompleted = true;

            // Add to history
            var history = new TimerHistoryEntity
            {
                TimerId = entity.Id,
                TenantId = entity.TenantId,
                CompletedAt = DateTime.UtcNow,
                Duration = (int)(DateTime.UtcNow - entity.CreatedAt).TotalMinutes,
                Type = entity.Type,
                MarkerId = entity.MarkerId,
                CustomMarkerId = entity.CustomMarkerId,
                Title = entity.Title
            };

            _db.TimerHistory.Add(history);
            await _db.SaveChangesAsync();
        }
    }

    /// <summary>
    /// Mark a timer as having sent its pre-expiry warning.
    /// </summary>
    public async Task MarkPreExpiryWarningSentAsync(int id)
    {
        var entity = await FindTrackedOrByKeyAsync(id);
        if (entity != null)
        {
            entity.PreExpiryWarningSent = true;
            await _db.SaveChangesAsync();
        }
    }

    /// <summary>
    /// Get timer history for a tenant.
    /// </summary>
    public async Task<List<TimerHistoryDto>> GetHistoryAsync(string tenantId, int limit = 100)
    {
        var entities = await _db.TimerHistory
            .Where(h => h.TenantId == tenantId)
            .OrderByDescending(h => h.CompletedAt)
            .Take(limit)
            .ToListAsync();

        return entities.Select(MapToHistoryDto).ToList();
    }

    /// <summary>
    /// Get timer history for a specific marker.
    /// </summary>
    public async Task<List<TimerHistoryDto>> GetMarkerHistoryAsync(int markerId)
    {
        var tenantId = _db.CurrentTenantId;
        var entities = await _db.TimerHistory
            .Where(h => h.TenantId == tenantId && h.MarkerId == markerId)
            .OrderByDescending(h => h.CompletedAt)
            .ToListAsync();

        return entities.Select(MapToHistoryDto).ToList();
    }

    /// <summary>
    /// Map TimerEntity to TimerDto.
    /// </summary>
    private static TimerDto MapToDto(TimerEntity entity)
    {
        var now = DateTime.UtcNow;
        var timeRemaining = (entity.ReadyAt - now).TotalSeconds;

        return new TimerDto
        {
            Id = entity.Id,
            TenantId = entity.TenantId,
            UserId = entity.UserId,
            Type = entity.Type,
            MarkerId = entity.MarkerId,
            CustomMarkerId = entity.CustomMarkerId,
            Title = entity.Title,
            Description = entity.Description,
            ReadyAt = entity.ReadyAt,
            CreatedAt = entity.CreatedAt,
            IsCompleted = entity.IsCompleted,
            NotificationSent = entity.NotificationSent,
            TimeRemainingSeconds = (long)timeRemaining,
            IsReady = timeRemaining <= 0
        };
    }

    /// <summary>
    /// Map TimerEntity to TimerEventDto (for SSE).
    /// </summary>
    public static TimerEventDto MapToEventDto(TimerEntity entity)
    {
        return new TimerEventDto
        {
            Id = entity.Id,
            TenantId = entity.TenantId,
            UserId = entity.UserId,
            Type = entity.Type,
            MarkerId = entity.MarkerId,
            CustomMarkerId = entity.CustomMarkerId,
            Title = entity.Title,
            ReadyAt = entity.ReadyAt,
            CreatedAt = entity.CreatedAt,
            IsCompleted = entity.IsCompleted
        };
    }

    /// <summary>
    /// Map TimerHistoryEntity to TimerHistoryDto.
    /// </summary>
    private static TimerHistoryDto MapToHistoryDto(TimerHistoryEntity entity)
    {
        return new TimerHistoryDto
        {
            Id = entity.Id,
            TimerId = entity.TimerId,
            TenantId = entity.TenantId,
            CompletedAt = entity.CompletedAt,
            Duration = entity.Duration,
            Type = entity.Type,
            MarkerId = entity.MarkerId,
            CustomMarkerId = entity.CustomMarkerId,
            Title = entity.Title
        };
    }
}
