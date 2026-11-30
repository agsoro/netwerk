using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Netwerk.Core;
using Netwerk.Dashboard.Services;
using Netwerk.Drivers;
using Netwerk.Storage;

namespace Netwerk.Dashboard;

public static class DashboardServer
{
    public static string AppVersion =>
        typeof(DashboardServer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(DashboardServer).Assembly.GetName().Version?.ToString(3)
        ?? "0.1.0";

    public static WebApplication BuildApp(
        NetwerkConfig config,
        string configFilePath,
        string dataDirectory,
        Action<IServiceCollection>? configureExtraServices = null)
    {
        Directory.CreateDirectory(dataDirectory);
        var keysDir = Path.Combine(dataDirectory, "keys");
        Directory.CreateDirectory(keysDir);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(opts =>
        {
            opts.ListenAnyIP(config.Server.Port);
        });

        builder.Services.AddDataProtection()
            .PersistKeysToFileSystem(new DirectoryInfo(keysDir))
            .SetApplicationName("Netwerk");

        builder.Services.AddSingleton(config);
        builder.Services.AddSingleton(new ConfigPathHolder(configFilePath));
        builder.Services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        builder.Services.AddSingleton<DashboardAuth>();
        builder.Services.AddSingleton<SseHub>();
        builder.Services.AddSingleton<DeviceDriverFactory>();
        builder.Services.AddSingleton<HostDiagnosticRunner>();
        builder.Services.AddSingleton<NetworkScanService>();

        builder.Services.AddSingleton(sp =>
            new InventoryStore(Path.Combine(dataDirectory, "inventory.db"), sp.GetRequiredService<ISecretProtector>()));
        builder.Services.AddSingleton(_ => new AlarmStore(Path.Combine(dataDirectory, "alarms.db")));
        builder.Services.AddSingleton(_ => new ConfigBackupStore(Path.Combine(dataDirectory, "backups.db")));
        builder.Services.AddSingleton(_ => new TestStore(Path.Combine(dataDirectory, "tests.db")));
        builder.Services.AddSingleton(_ => new AuditLogStore(Path.Combine(dataDirectory, "audit.db")));
        builder.Services.AddSingleton(_ => new DashboardStore(Path.Combine(dataDirectory, "dashboards.json")));
        builder.Services.AddSingleton(_ => new TelemetryStore(config.InfluxDb));
        builder.Services.AddSingleton<DashboardDataService>();

        builder.Services.AddRazorPages()
            .AddApplicationPart(typeof(DashboardServer).Assembly);

        builder.Services.AddControllers()
            .AddApplicationPart(typeof(DashboardServer).Assembly)
            .AddJsonOptions(o =>
            {
                o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
                o.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
                o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
            });

        builder.Services.Configure<ForwardedHeadersOptions>(opts =>
        {
            opts.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            opts.KnownIPNetworks.Clear();
            opts.KnownProxies.Clear();
        });

        configureExtraServices?.Invoke(builder.Services);

        var app = builder.Build();
        ConfigurePipeline(app, config);
        return app;
    }

    public static void ConfigurePipeline(WebApplication app, NetwerkConfig config)
    {
        var basePath = config.Server.BasePath.TrimEnd('/');
        if (string.IsNullOrEmpty(basePath))
        {
            basePath = "/ntwk";
        }

        // Anti-spoofing middleware MUST run before ForwardedHeaders / routing
        var auth = app.Services.GetRequiredService<DashboardAuth>();
        app.Use(async (ctx, next) =>
        {
            if (!auth.IsTrustedProxy(ctx.Connection.RemoteIpAddress))
            {
                ctx.Request.Headers.Remove("Remote-User");
                ctx.Request.Headers.Remove("Remote-Name");
                ctx.Request.Headers.Remove("Remote-Email");
                ctx.Request.Headers.Remove("Remote-Groups");
            }

            await next();
        });

        app.UseForwardedHeaders();
        app.UseWebSockets();

        // Add X-Netwerk-Version header to all API calls
        var apiPrefix = $"{basePath}/api";
        app.Use(async (ctx, next) =>
        {
            if (ctx.Request.Path.StartsWithSegments(apiPrefix, StringComparison.OrdinalIgnoreCase))
            {
                ctx.Response.OnStarting(() =>
                {
                    ctx.Response.Headers["X-Netwerk-Version"] = AppVersion;
                    return Task.CompletedTask;
                });
            }

            await next();
        });

        var wwwRoot = FindDashboardWwwRoot();
        if (!string.IsNullOrEmpty(wwwRoot) && Directory.Exists(wwwRoot))
        {
            Log.Info("Server", $"Serving static dashboard assets from: {wwwRoot}");
            var provider = new FileExtensionContentTypeProvider();
            provider.Mappings[".woff2"] = "font/woff2";
            provider.Mappings[".woff"] = "font/woff";
            provider.Mappings[".ttf"] = "font/ttf";

            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(wwwRoot),
                RequestPath = basePath,
                ContentTypeProvider = provider
            });
        }
        else
        {
            Log.Warning("Server", "Dashboard static wwwroot directory was not found; SPA assets will fail to load.");
        }

        app.UseRouting();
        app.MapControllers();
        app.MapRazorPages();

        app.MapGet("/", () => Results.Redirect($"{basePath}/"));
    }

    public static string? FindDashboardWwwRoot()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "wwwroot"),
            Path.Combine(AppContext.BaseDirectory, "wwwroot", "_content", "Netwerk.Dashboard"),
            Path.Combine(Directory.GetCurrentDirectory(), "wwwroot"),
            Path.Combine(Directory.GetCurrentDirectory(), "src", "Netwerk.Dashboard", "wwwroot"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Netwerk.Dashboard", "wwwroot")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "Netwerk.Dashboard", "wwwroot"))
        };

        return candidates.FirstOrDefault(dir => File.Exists(Path.Combine(dir, "dist", "js", "app.bundle.js")))
            ?? candidates.FirstOrDefault(dir => Directory.Exists(Path.Combine(dir, "dist")))
            ?? candidates.FirstOrDefault(Directory.Exists);
    }
}

public sealed record ConfigPathHolder(string Path);
