using HnHMapperServer.Infrastructure.Identity;
using HnHMapperServer.Services.Interfaces;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using HnHMapperServer.Api.Json;

namespace HnHMapperServer.Api.Endpoints;

/// <summary>
/// Self-service tenant creation: any signed-in player can create a map (tenant) and becomes its TenantAdmin.
/// Quota, per-user cap and the kill switch live in configuration (TenantSelfService:*); the body carries only
/// an optional display name. IP rate-limited (3/hour) on top of the cap.
/// </summary>
public static class TenantSelfServiceEndpoints
{
    public static void MapTenantSelfServiceEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/tenants/self", CreateOwnTenant)
            .RequireAuthorization()
            .RequireRateLimiting("TenantCreate")
            .DisableAntiforgery();

        app.MapGet("/api/tenants/self/options", GetOptions)
            .RequireAuthorization();
    }

    public sealed class CreateOwnTenantRequest
    {
        public string? Name { get; set; }
    }

    private static async Task<IResult> CreateOwnTenant(
        [FromBody] CreateOwnTenantRequest? request,
        HttpContext context,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] ITenantProvisioningService provisioning,
        ILogger<Program> logger)
    {
        var user = await userManager.GetUserAsync(context.User);
        if (user == null)
            return Results.Unauthorized();

        var result = await provisioning.CreateOwnedTenantAsync(user.Id, request?.Name);

        return result.Outcome switch
        {
            TenantProvisionOutcome.Created => Results.Created($"/api/tenants/{result.TenantId}", new CreateOwnTenantResponse(
                tenantId: result.TenantId,
                tenantName: result.TenantName
            )),
            TenantProvisionOutcome.Disabled => Results.Json(new FoodUploadResponse( error: result.Error ), ApiJson.WebTypeInfo<global::HnHMapperServer.Api.Json.FoodUploadResponse>(), statusCode: StatusCodes.Status403Forbidden),
            TenantProvisionOutcome.NotEligible => Results.Json(new CreateOwnTenantResponse2( error: result.Error, notEligible: true ), ApiJson.WebTypeInfo<global::HnHMapperServer.Api.Json.CreateOwnTenantResponse2>(), statusCode: StatusCodes.Status403Forbidden),
            TenantProvisionOutcome.CapReached => Results.Conflict(new FoodUploadResponse( error: result.Error )),
            TenantProvisionOutcome.InvalidName => Results.BadRequest(new FoodUploadResponse( error: result.Error )),
            _ => Results.BadRequest(new FoodUploadResponse( error: result.Error ?? "Could not create the map." ))
        };
    }

    /// <summary>Lets the "create a map" card show the right state: switched off, not eligible (password-only account), or ready.</summary>
    private static async Task<IResult> GetOptions(
        HttpContext context,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] ITenantProvisioningService provisioning)
    {
        var user = await userManager.GetUserAsync(context.User);
        if (user == null)
            return Results.Unauthorized();

        var options = await provisioning.GetOptionsAsync(user.Id);
        return Results.Ok(new GetOptionsResponse( enabled: options.Enabled, eligible: options.Eligible, reason: options.Reason ));
    }
}
