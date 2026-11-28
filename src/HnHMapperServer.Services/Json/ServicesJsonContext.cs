using System.Text.Json.Serialization;

namespace HnHMapperServer.Services.Json;

/// <summary>
/// Source-generated System.Text.Json metadata for every type this assembly serializes or deserializes (the Native AOT
/// API has no reflection-based serialization). Started from a codemod's list of JSON call sites and endpoint
/// signatures; add a type here when you serialize a new one - an unregistered type fails with "JsonTypeInfo
/// metadata for type ... was not provided" in the tests and at run time.
/// </summary>
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(byte[]))]
[JsonSerializable(typeof(decimal))]
[JsonSerializable(typeof(double))]
[JsonSerializable(typeof(global::HnHMapperServer.Core.DTOs.CookbookExportDto))]
[JsonSerializable(typeof(global::HnHMapperServer.Core.DTOs.CookbookNotificationActionData))]
[JsonSerializable(typeof(global::HnHMapperServer.Core.DTOs.PublicMapAnalysisReportDto))]
[JsonSerializable(typeof(global::HnHMapperServer.Services.Json.SendNotificationResponse))]
[JsonSerializable(typeof(global::HnHMapperServer.Services.Json.SendNotificationResponse2))]
[JsonSerializable(typeof(global::HnHMapperServer.Services.Json.SendNotificationResponse3))]
[JsonSerializable(typeof(global::HnHMapperServer.Services.Json.TestWebhookItem))]
[JsonSerializable(typeof(global::HnHMapperServer.Services.Json.TestWebhookResponse))]
[JsonSerializable(typeof(global::HnHMapperServer.Services.Json.WriteStorageMetadataResponse))]
[JsonSerializable(typeof(global::System.Collections.Generic.Dictionary<string, global::HnHMapperServer.Services.Services.FoodCatalogService.WikiPage>))]
[JsonSerializable(typeof(global::System.Collections.Generic.Dictionary<string, global::System.Text.Json.JsonElement>))]
[JsonSerializable(typeof(global::System.Collections.Generic.Dictionary<string, object>))]
[JsonSerializable(typeof(global::System.Collections.Generic.List<global::HnHMapperServer.Core.DTOs.PublicMapMarkerDto>))]
[JsonSerializable(typeof(global::System.Collections.Generic.List<global::HnHMapperServer.Core.DTOs.RoadWaypointDto>))]
[JsonSerializable(typeof(global::System.Collections.Generic.List<global::HnHMapperServer.Services.Services.FoodCatalogService.SourceFoodRecord>))]
[JsonSerializable(typeof(global::System.Collections.Generic.List<object>))]
[JsonSerializable(typeof(global::System.DateTime))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(object[]))]
[JsonSerializable(typeof(string))]
// Values of the Discord embed dictionary (Dictionary<string, object>, serialized by run-time type).
[JsonSerializable(typeof(global::HnHMapperServer.Services.DTOs.DiscordEmbedField[]))]
internal sealed partial class ServicesJsonContext : JsonSerializerContext;
