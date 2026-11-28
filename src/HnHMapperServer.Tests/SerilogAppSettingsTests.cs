using HnHMapperServer.ServiceDefaults.Logging;
using Microsoft.Extensions.Configuration;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace HnHMapperServer.Tests;

/// <summary>
/// SerilogAppSettings replaces ReadFrom.Configuration in the API (a Native AOT binary cannot scan assemblies for
/// sinks). It must keep Serilog:MinimumLevel as the level gate - including env-var overrides and reloads - and
/// must refuse any setting it does not implement instead of dropping it.
/// </summary>
public class SerilogAppSettingsTests
{
    private sealed class CollectingSink : ILogEventSink
    {
        public List<LogEvent> Events { get; } = [];
        public void Emit(LogEvent logEvent) => Events.Add(logEvent);
    }

    private static IConfigurationRoot InMemory(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    private static (Logger Logger, CollectingSink Sink) Build(IConfiguration configuration)
    {
        var sink = new CollectingSink();
        var logger = new LoggerConfiguration()
            .ReadFromAppSettings(configuration)
            .WriteTo.Sink(sink)
            .CreateLogger();
        return (logger, sink);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Production")]
    [InlineData("Development")]
    public void ApiAppSettings_AreFullyUnderstood(string? environment)
    {
        // The API's real files, merged the way the host merges them: an unknown key or sink would throw here
        // (and at API start) rather than be ignored.
        var builder = new ConfigurationBuilder()
            .SetBasePath(Path.Combine(AppContext.BaseDirectory, "config", "Api"))
            .AddJsonFile("appsettings.json", optional: false);
        if (environment != null)
            builder.AddJsonFile($"appsettings.{environment}.json", optional: false);

        var configuration = new LoggerConfiguration().ReadFromAppSettings(builder.Build());

        Assert.NotNull(configuration);
    }

    [Fact]
    public void MinimumLevel_DefaultAndOverrides_GateEvents()
    {
        var (logger, sink) = Build(InMemory(
            ("Serilog:MinimumLevel:Default", "Information"),
            ("Serilog:MinimumLevel:Override:Microsoft.AspNetCore", "Warning"),
            ("Serilog:MinimumLevel:Override:Microsoft.AspNetCore.Routing", "Debug")));
        using (logger)
        {
            logger.Debug("default debug");
            logger.Information("default information");
            logger.ForContext(Constants.SourceContextPropertyName, "Microsoft.AspNetCore.Hosting").Information("aspnet information");
            logger.ForContext(Constants.SourceContextPropertyName, "Microsoft.AspNetCore.Hosting").Warning("aspnet warning");
            logger.ForContext(Constants.SourceContextPropertyName, "Microsoft.AspNetCore.Routing.EndpointMiddleware").Debug("routing debug");
        }

        Assert.Equal(
            ["default information", "aspnet warning", "routing debug"],
            sink.Events.Select(e => e.MessageTemplate.Text));
    }

    [Fact]
    public void MinimumLevel_AsPlainValue_IsTheDefault()
    {
        var (logger, sink) = Build(InMemory(("Serilog:MinimumLevel", "Warning")));
        using (logger)
        {
            logger.Information("information");
            logger.Warning("warning");
        }

        Assert.Equal(["warning"], sink.Events.Select(e => e.MessageTemplate.Text));
    }

    [Fact]
    public void MinimumLevel_EnvironmentVariableStyleOverride_Applies()
    {
        // Serilog__MinimumLevel__Override__<Category>=Debug on the container is the documented incident switch
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Serilog:MinimumLevel:Default"] = "Information",
                ["Serilog:MinimumLevel:Override:Microsoft.AspNetCore"] = "Warning",
            })
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Serilog:MinimumLevel:Override:HnHMapperServer.Services"] = "Debug",
            })
            .Build();

        var (logger, sink) = Build(configuration);
        using (logger)
        {
            logger.ForContext(Constants.SourceContextPropertyName, "HnHMapperServer.Services.GridService").Debug("service debug");
            logger.ForContext(Constants.SourceContextPropertyName, "HnHMapperServer.Api.Program").Debug("api debug");
        }

        Assert.Equal(["service debug"], sink.Events.Select(e => e.MessageTemplate.Text));
    }

    [Fact]
    public void MinimumLevel_FollowsAConfigurationReload()
    {
        var configuration = InMemory(
            ("Serilog:MinimumLevel:Default", "Information"),
            ("Serilog:MinimumLevel:Override:Noisy", "Warning"));
        var (logger, sink) = Build(configuration);
        using (logger)
        {
            var noisy = logger.ForContext(Constants.SourceContextPropertyName, "Noisy.Component");
            noisy.Information("before reload");

            configuration["Serilog:MinimumLevel:Override:Noisy"] = "Information";
            configuration["Serilog:MinimumLevel:Default"] = "not-a-level"; // ignored, the old level stays
            configuration.Reload();

            noisy.Information("after reload");
            logger.Debug("default debug");
            logger.Information("default information");
        }

        Assert.Equal(["after reload", "default information"], sink.Events.Select(e => e.MessageTemplate.Text));
    }

    [Fact]
    public void NoSerilogSection_KeepsSerilogDefaults()
    {
        var (logger, sink) = Build(InMemory(("GridStorage", "map")));
        using (logger)
        {
            logger.Debug("debug");
            logger.Information("information");
        }

        Assert.Equal(["information"], sink.Events.Select(e => e.MessageTemplate.Text));
    }

    [Fact]
    public void FileSink_WritesWithTheConfiguredTemplate()
    {
        var directory = Path.Combine(Path.GetTempPath(), "hnh-serilog-" + Guid.NewGuid().ToString("N"));
        try
        {
            var configuration = InMemory(
                ("Serilog:Using:0", "Serilog.Sinks.File"),
                ("Serilog:WriteTo:0:Name", "File"),
                ("Serilog:WriteTo:0:Args:path", Path.Combine(directory, "api-.log")),
                ("Serilog:WriteTo:0:Args:rollingInterval", "Day"),
                ("Serilog:WriteTo:0:Args:retainedFileCountLimit", "7"),
                ("Serilog:WriteTo:0:Args:outputTemplate", "{Level:u3}|{SourceContext}|{Message:lj}{NewLine}"),
                ("Serilog:Enrich:0", "FromLogContext"));

            using (var logger = new LoggerConfiguration().ReadFromAppSettings(configuration).CreateLogger())
            {
                logger.ForContext(Constants.SourceContextPropertyName, "Some.Category").Information("hello {Name}", "file");
            }

            var file = Assert.Single(Directory.GetFiles(directory));
            // rollingInterval Day puts the date between "api-" and ".log"
            Assert.Matches(@"api-\d{8}\.log$", file);
            Assert.Equal("INF|Some.Category|hello file", File.ReadAllText(file).TrimEnd());
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    // a sink that is not wired in code
    [InlineData("Serilog:WriteTo:0:Name", "Seq")]
    // an argument the reader does not pass on
    [InlineData("Serilog:WriteTo:0:Args:restrictedToMinimumLevel", "Warning")]
    // sections ReadFrom.Configuration understood and this reader does not
    [InlineData("Serilog:Filter:0:Name", "ByExcluding")]
    [InlineData("Serilog:Properties:Application", "Api")]
    [InlineData("Serilog:MinimumLevel:ControlledBy", "$switch")]
    [InlineData("Serilog:Enrich:0", "WithMachineName")]
    public void UnsupportedSettings_Throw_InsteadOfBeingDropped(string key, string value)
    {
        var values = new List<(string, string?)> { (key, value) };
        if (key.StartsWith("Serilog:WriteTo:0:Args", StringComparison.Ordinal))
            values.Add(("Serilog:WriteTo:0:Name", "Console"));

        var exception = Assert.Throws<InvalidOperationException>(
            () => new LoggerConfiguration().ReadFromAppSettings(InMemory([.. values])));

        Assert.Contains("SerilogAppSettings", exception.Message);
    }

    [Theory]
    [InlineData("Serilog:MinimumLevel:Default", "Loud")]
    [InlineData("Serilog:MinimumLevel:Override:Microsoft", "Loud")]
    public void InvalidLevel_ThrowsAtStartup(string key, string value)
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => new LoggerConfiguration().ReadFromAppSettings(InMemory((key, value))));

        Assert.Contains(key, exception.Message);
    }
}
