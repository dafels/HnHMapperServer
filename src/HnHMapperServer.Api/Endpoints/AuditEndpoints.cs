using HnHMapperServer.Core.Constants;
using HnHMapperServer.Core.DTOs;
using HnHMapperServer.Infrastructure.Data;
using HnHMapperServer.Infrastructure.Identity;
using HnHMapperServer.Services.Interfaces;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;

namespace HnHMapperServer.Api.Endpoints;

/// <summary>
/// Audit log endpoints for viewing sensitive operation history.
/// Provides both superadmin (global) and tenant admin (scoped) views.
/// </summary>
public static class AuditEndpoints
{
    public static void MapAuditEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api");

        // Superadmin endpoint - view all audit logs across all tenants
        group.MapGet("/superadmin/audit-logs", GetAllAuditLogs)
            .RequireAuthorization("SuperadminOnly");

        // GET /api/tenants/{tenantId}/audit-logs is TenantAdminEndpoints.GetTenantAuditLogs. It was mapped here too,
        // which made every request to it a 500 (AmbiguousMatchException); Program.cs now logs such duplicates.
    }

    /// <summary>
    /// GET /api/superadmin/audit-logs
    /// Retrieves audit logs across all tenants with filtering.
    /// Only accessible to superadmins.
    /// </summary>
    private static async Task<IResult> GetAllAuditLogs(
        IAuditService auditService,
        ApplicationDbContext db,
        UserManager<ApplicationUser> userManager,
        string? tenantId = null,
        string? userId = null,
        string? action = null,
        string? entityType = null,
        DateTime? since = null,
        DateTime? until = null,
        int limit = 100)
    {
        // Query audit logs with filters
        var logs = await auditService.GetLogsAsync(new AuditQuery
        {
            TenantId = tenantId,
            UserId = userId,
            Action = action,
            EntityType = entityType,
            Since = since,
            Until = until,
            Limit = limit
        });

        // Enrich with username and tenant name
        var enrichedLogs = new List<AuditLogDto>();

        foreach (var log in logs)
        {
            var dto = new AuditLogDto
            {
                Timestamp = log.Timestamp,
                UserId = log.UserId,
                TenantId = log.TenantId,
                Action = log.Action,
                EntityType = log.EntityType,
                EntityId = log.EntityId,
                OldValue = log.OldValue,
                NewValue = log.NewValue,
                IpAddress = log.IpAddress,
                UserAgent = log.UserAgent
            };

            // Resolve username (may be null if user deleted)
            if (log.UserId != null)
            {
                var user = await userManager.FindByIdAsync(log.UserId);
                dto.Username = user?.UserName;
            }

            // Resolve tenant name (may be null if tenant deleted)
            if (log.TenantId != null)
            {
                var tenant = await db.Tenants
                    .IgnoreQueryFilters()
                    .FirstOrDefaultAsync(t => t.Id == log.TenantId);
                dto.TenantName = tenant?.Name;
            }

            enrichedLogs.Add(dto);
        }

        return Results.Ok(enrichedLogs);
    }
}
