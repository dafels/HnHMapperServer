using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace HnHMapperServer.ServiceDefaults.Logging;

/// <summary>
/// Reads the <c>Serilog</c> configuration section without reflection. <c>ReadFrom.Configuration</c>
/// (Serilog.Settings.Configuration) finds sinks by scanning assemblies and invoking their extension methods by
/// name, which a Native AOT binary cannot do: it dies at startup with "Cannot load assembly
/// 'Serilog.Sinks.Console'". This reader understands exactly the keys the services use and throws for anything
/// else, so a setting can never be dropped silently:
/// <list type="bullet">
/// <item><c>MinimumLevel</c> (a level, or <c>Default</c> + <c>Override:{category}</c>) - still the only level
/// gate, still overridable with <c>Serilog__MinimumLevel__Override__{category}</c>, and still re-read when the
/// configuration reloads (existing categories only, as before).</item>
/// <item><c>WriteTo</c>: <c>Console</c> (<c>outputTemplate</c>) and <c>File</c> (<c>path</c>,
/// <c>rollingInterval</c>, <c>retainedFileCountLimit</c>, <c>outputTemplate</c>).</item>
/// <item><c>Enrich</c>: <c>FromLogContext</c>. <c>Using</c> is accepted and ignored (nothing is looked up by name).</item>
/// </list>
/// </summary>
public static class SerilogAppSettings
{
    private const string Root = "Serilog";

    public static LoggerConfiguration ReadFromAppSettings(this LoggerConfiguration configuration, IConfiguration appConfiguration)
    {
        var serilog = appConfiguration.GetSection(Root);

        foreach (var child in serilog.GetChildren())
        {
            switch (child.Key)
            {
                case "Using":
                    break;
                case "MinimumLevel":
                    ApplyMinimumLevel(configuration, appConfiguration, child);
                    break;
                case "WriteTo":
                    foreach (var sink in child.GetChildren())
                        ApplySink(configuration, sink);
                    break;
                case "Enrich":
                    foreach (var enricher in child.GetChildren())
                        ApplyEnricher(configuration, enricher);
                    break;
                default:
                    throw Unsupported(child.Path);
            }
        }

        return configuration;
    }

    private static void ApplyMinimumLevel(LoggerConfiguration configuration, IConfiguration appConfiguration, IConfigurationSection section)
    {
        // "MinimumLevel": "Information"  or  "MinimumLevel": { "Default": ..., "Override": { category: level } }
        var switches = new Dictionary<string, LoggingLevelSwitch>(StringComparer.Ordinal);

        foreach (var child in section.GetChildren())
        {
            if (child.Key is not ("Default" or "Override"))
                throw Unsupported(child.Path);
        }

        var defaultPath = section.Value != null ? section.Path : ConfigurationPath.Combine(section.Path, "Default");
        if (appConfiguration[defaultPath] is { } defaultLevel)
        {
            var levelSwitch = new LoggingLevelSwitch(ParseLevel(defaultPath, defaultLevel));
            switches[defaultPath] = levelSwitch;
            configuration.MinimumLevel.ControlledBy(levelSwitch);
        }

        foreach (var overrideSection in section.GetSection("Override").GetChildren())
        {
            if (overrideSection.Value is not { } level)
                throw Unsupported(overrideSection.Path);
            var levelSwitch = new LoggingLevelSwitch(ParseLevel(overrideSection.Path, level));
            switches[overrideSection.Path] = levelSwitch;
            configuration.MinimumLevel.Override(overrideSection.Key, levelSwitch);
        }

        // Same reach as Serilog.Settings.Configuration: an edited appsettings file changes the level of the
        // categories known at startup. A bad value in a reload is ignored rather than taking the process down.
        ChangeToken.OnChange(appConfiguration.GetReloadToken, () =>
        {
            foreach (var (path, levelSwitch) in switches)
            {
                if (Enum.TryParse<LogEventLevel>(appConfiguration[path], ignoreCase: true, out var level))
                    levelSwitch.MinimumLevel = level;
            }
        });
    }

    private static void ApplySink(LoggerConfiguration configuration, IConfigurationSection sink)
    {
        // { "Name": "Console", "Args": { ... } }  or the shorthand  "Console"
        var name = sink.Value ?? sink["Name"];
        var args = sink.GetSection("Args");

        foreach (var child in sink.GetChildren())
        {
            if (child.Key is not ("Name" or "Args"))
                throw Unsupported(child.Path);
        }

        switch (name)
        {
            case "Console":
            {
                RequireOnly(args, "outputTemplate");
                if (args["outputTemplate"] is { } template)
                    configuration.WriteTo.Console(outputTemplate: template);
                else
                    configuration.WriteTo.Console();
                break;
            }
            case "File":
            {
                RequireOnly(args, "path", "rollingInterval", "retainedFileCountLimit", "outputTemplate");
                var path = args["path"] ?? throw new InvalidOperationException($"{args.Path}:path is required for the File sink.");
                var rollingInterval = args["rollingInterval"] is { } interval
                    ? Enum.TryParse<RollingInterval>(interval, ignoreCase: true, out var parsed)
                        ? parsed
                        : throw new InvalidOperationException($"{args.Path}:rollingInterval = '{interval}' is not a Serilog RollingInterval.")
                    : RollingInterval.Infinite;
                // 31 is the File sink's own default
                var retained = args["retainedFileCountLimit"] is { } limit
                    ? int.TryParse(limit, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count)
                        ? count
                        : throw new InvalidOperationException($"{args.Path}:retainedFileCountLimit = '{limit}' is not a number.")
                    : 31;

                if (args["outputTemplate"] is { } template)
                    configuration.WriteTo.File(path, rollingInterval: rollingInterval, retainedFileCountLimit: retained, outputTemplate: template);
                else
                    configuration.WriteTo.File(path, rollingInterval: rollingInterval, retainedFileCountLimit: retained);
                break;
            }
            default:
                throw new InvalidOperationException(
                    $"{sink.Path}: sink '{name}' is not supported by SerilogAppSettings (Console and File are). " +
                    "Add it there; sinks are no longer discovered by name.");
        }
    }

    private static void ApplyEnricher(LoggerConfiguration configuration, IConfigurationSection enricher)
    {
        if (enricher.Value != "FromLogContext")
            throw Unsupported(enricher.Path);
        configuration.Enrich.FromLogContext();
    }

    private static void RequireOnly(IConfigurationSection args, params string[] allowed)
    {
        foreach (var child in args.GetChildren())
        {
            if (!allowed.Contains(child.Key, StringComparer.Ordinal))
                throw Unsupported(child.Path);
        }
    }

    private static LogEventLevel ParseLevel(string path, string value) =>
        Enum.TryParse<LogEventLevel>(value, ignoreCase: true, out var level)
            ? level
            : throw new InvalidOperationException($"{path} = '{value}' is not a Serilog level.");

    private static InvalidOperationException Unsupported(string path) => new(
        $"{path} is not supported by SerilogAppSettings, the reflection-free reader of the Serilog section. " +
        "Extend it rather than dropping the setting.");
}
