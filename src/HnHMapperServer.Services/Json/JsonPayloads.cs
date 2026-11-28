// Named types for the JSON payloads that used to be anonymous types - source-generated System.Text.Json (the
// Native AOT API has no reflection-based serialization) cannot describe anonymous types. Member names and order are
// those of the anonymous types they replace, so the JSON is unchanged. Generated once by a codemod, now ordinary
// source: edit freely, and register any type that is serialized in the assembly's JsonSerializerContext.

namespace HnHMapperServer.Services.Json;

internal sealed record SendNotificationResponse(string url);

internal sealed record SendNotificationResponse2(string text);

internal sealed record SendNotificationResponse3(global::System.Collections.Generic.Dictionary<string, object>[] embeds);

internal sealed record TestWebhookItem(string title, string description, int color, SendNotificationResponse2 footer, string timestamp);

internal sealed record TestWebhookResponse(TestWebhookItem[] embeds);

internal sealed record WriteStorageMetadataResponse(string tenantId, string calculatedAt, long totalSizeBytes, double totalSizeMB, int fileCount);
