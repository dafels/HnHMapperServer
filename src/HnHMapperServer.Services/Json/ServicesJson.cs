using System.Runtime.CompilerServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace HnHMapperServer.Services.Json;

/// <summary>
/// <see cref="JsonTypeInfo{T}"/> for this assembly's JSON calls. The metadata is source-generated (ServicesJsonContext):
/// the Native AOT API has no reflection-based serialization, and the JIT build uses the same metadata, so an
/// unregistered type fails in the tests too. A call that passed options keeps them (naming policy, converters,
/// indentation); a call that passed none gets System.Text.Json's defaults, as before.
/// </summary>
internal static class ServicesJson
{
    /// <summary>System.Text.Json's default settings plus the generated metadata.</summary>
    public static JsonSerializerOptions Default { get; } = new() { TypeInfoResolver = ServicesJsonContext.Default };

    /// <summary>
    /// The settings ASP.NET Core writes responses with when a call passes no options (Microsoft.AspNetCore.Http.Json.JsonOptions'
    /// defaults: JsonSerializerDefaults.Web - camelCase names, case-insensitive reads, numbers from strings - and the
    /// relaxed escaper, so "'" stays "'" and not \u0027) plus the generated metadata. For Results.Json and
    /// WriteAsJsonAsync calls that passed no options; the API's configured HTTP options add nothing to these.
    /// </summary>
    public static JsonSerializerOptions Web { get; } = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        TypeInfoResolver = ServicesJsonContext.Default,
    };

    /// <summary>
    /// The settings HttpClient's PostAsJsonAsync / ReadFromJsonAsync use when a call passes no options
    /// (JsonSerializerDefaults.Web with the default escaper) plus the generated metadata.
    /// </summary>
    public static JsonSerializerOptions Client { get; } = new(JsonSerializerDefaults.Web) { TypeInfoResolver = ServicesJsonContext.Default };

    private static readonly ConditionalWeakTable<JsonSerializerOptions, JsonSerializerOptions> WithMetadata = new();

    public static JsonTypeInfo<T> TypeInfo<T>() => (JsonTypeInfo<T>)Default.GetTypeInfo(typeof(T));

    public static JsonTypeInfo<T> WebTypeInfo<T>() => (JsonTypeInfo<T>)Web.GetTypeInfo(typeof(T));

    public static JsonTypeInfo<T> ClientTypeInfo<T>() => (JsonTypeInfo<T>)Client.GetTypeInfo(typeof(T));

    public static JsonTypeInfo<T> TypeInfo<T>(JsonSerializerOptions options) =>
        (JsonTypeInfo<T>)For(options).GetTypeInfo(typeof(T));

    private static JsonSerializerOptions For(JsonSerializerOptions options) =>
        ReferenceEquals(options.TypeInfoResolver, ServicesJsonContext.Default)
            ? options
            : WithMetadata.GetValue(options, static o => new JsonSerializerOptions(o) { TypeInfoResolver = ServicesJsonContext.Default });
}
