using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gadbad.Api;
using Gadbad.Demo;
using Gadbad.Faults;
using Gadbad.Proxy;
using Gadbad.Storage;
using Gadbad.Tape;
using Gadbad.Traffic;

namespace Gadbad;

/// <summary>Puts the program together: a dashboard, a proxy and a demo API, each on its own port.</summary>
public static class GadbadApp
{
    public static WebApplication Build(Options options)
    {
        var addresses = options.Addresses;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development,
            // The dashboard's files are beside the program, wherever it is started from.
            ContentRootPath = AppContext.BaseDirectory,
        });

        // Refusing other host names stops a website from reaching this server through a DNS trick.
        builder.Configuration["AllowedHosts"] = "localhost;127.0.0.1;[::1]";
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        // Program.cs explains a failed start in a line or two, so leave out the stack trace.
        builder.Logging.AddFilter("Microsoft.Extensions.Hosting", LogLevel.None);
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.RequestHeaderEncodingSelector = _ => Encoding.Latin1;
            kestrel.ResponseHeaderEncodingSelector = _ => Encoding.Latin1;
            kestrel.Limits.MaxRequestBodySize = RequestBody.MaxBytes;
            kestrel.ListenLocalhost(options.Port);
            kestrel.ListenLocalhost(options.ProxyPort);
            kestrel.ListenLocalhost(options.DemoPort);
        });

        AddServices(builder.Services, options, addresses);
        var app = builder.Build();

        app.MapWhen(context => context.Connection.LocalPort == options.ProxyPort, proxy =>
        {
            proxy.UseWebSockets();
            proxy.Run(context => context.RequestServices.GetRequiredService<ProxyHandler>().HandleAsync(context));
        });

        app.MapWhen(context => context.Connection.LocalPort == options.DemoPort, demo =>
        {
            demo.UseRouting();
            demo.UseEndpoints(DemoShop.Map);
        });

        app.Use(AddSecurityHeaders);
        app.UseDefaultFiles();
        app.UseStaticFiles(new StaticFileOptions
        {
            OnPrepareResponse = file => file.Context.Response.Headers.CacheControl = "no-cache",
        });
        DashboardApi.Map(app, options.Port);
        return app;
    }

    private static void AddServices(IServiceCollection services, Options options, Addresses addresses)
    {
        services.ConfigureHttpJsonOptions(json =>
        {
            json.SerializerOptions.RespectNullableAnnotations = true;
            json.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        });

        services.AddSingleton(addresses);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(Random.Shared);
        services.AddSingleton<EventStream>();
        services.AddSingleton(provider => new TrafficLog(provider.GetRequiredService<EventStream>(), options.MaxTraffic));
        services.AddSingleton<FaultPlanner>();
        services.AddSingleton<JsonMangler>();
        services.AddSingleton<ApiClient>();
        services.AddSingleton<ProxyHandler>();
        services.AddSingleton<Resender>();
        services.AddSingleton(provider => new SampleClients(addresses.Proxy, provider.GetRequiredService<EventStream>()));
        services.AddSingleton(provider => new DataFolder(options.Data, provider.GetRequiredService<ILogger<DataFolder>>()));
        services.AddSingleton(provider =>
        {
            var tape = new TapeRecorder();
            tape.Load(provider.GetRequiredService<DataFolder>().LoadTape());
            return tape;
        });
        services.AddSingleton(provider => new SettingsStore(
            InitialSettings(provider.GetRequiredService<DataFolder>(), options, addresses),
            provider.GetRequiredService<EventStream>()));
        services.AddHostedService<AutoSaver>();
    }

    private static Settings InitialSettings(DataFolder folder, Options options, Addresses addresses)
    {
        var settings = folder.LoadSettings()
            ?? new Settings { Target = new Uri(addresses.Demo), Rules = DashboardApi.WithIds(Scenes.Starter) };

        if (options.Target is null)
        {
            return settings;
        }

        return TargetAddress.TryParse(options.Target, addresses, out var target, out var problem)
            ? settings with { Target = target }
            : throw new ArgumentException($"--target {options.Target}: {problem}");
    }

    private static Task AddSecurityHeaders(HttpContext context, RequestDelegate next)
    {
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = "default-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "no-referrer";
        return next(context);
    }
}
