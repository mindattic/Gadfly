using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Options;
using MindAttic.Components.Electron.Host;

namespace Gadfly.Server.Bridge;

/// <summary>
/// The Bridge on the host (GAD-T1049): the MindAttic Electron host's WebSocket at <c>/bridge</c>, beside the Blazor UI,
/// with one method registry both transports reach. The Electron shell connects on loopback with the per-launch token from
/// the discovery file (<c>%LOCALAPPDATA%\MindAttic\Gadfly\uihost.json</c> and its <c>uihost.token</c>); the browser build
/// connects same-origin once signed-in Bridge sessions land (GAD-T1050). <c>app.info</c> is registered here, and later
/// stories add their <c>app.*</c> methods beside it.
/// <para>
/// The kit's <c>AddElectronHost</c> rebinds Kestrel to 127.0.0.1 on one port, which would take the site's own <c>--urls</c>
/// (every interface for the pilot host, the public Hetzner site) off the network. This host is a web app first, so that
/// rebinding is dropped and Kestrel keeps the app's own endpoints; the discovery file names the plain-HTTP one, the port a
/// <c>ws://127.0.0.1</c> client can reach. <c>Gadfly:Bridge:Enabled=false</c> leaves the Bridge out entirely.
/// </para>
/// </summary>
public static class GadflyBridge
{
    /// <summary>The configuration switch; the Bridge is on unless it is <c>false</c>.</summary>
    public const string EnabledSetting = "Gadfly:Bridge:Enabled";

    /// <summary>The app name: the discovery folder under <c>%LOCALAPPDATA%\MindAttic</c>.</summary>
    public const string AppName = "Gadfly";

    /// <summary>The socket path.</summary>
    public const string Path = "/bridge";

    /// <summary>Adds the Electron host's services, keeping Kestrel on the app's own endpoints.</summary>
    public static WebApplicationBuilder AddGadflyBridge(this WebApplicationBuilder builder)
    {
        if (!builder.Configuration.GetValue(EnabledSetting, true))
            return builder;

        var services = builder.Services;
        var kestrelBefore = services.Where(IsKestrelSetup).ToHashSet();

        builder.AddElectronHost(options =>
        {
            options.AppName = AppName;
            options.HostName = "Gadfly.Server";
            options.Path = Path;
            // Gadfly already logs to MindAttic.Log through its own setup; a second registration would double every row.
            options.UseMindAtticLog = false;
        });

        // Undo the kit's loopback-only Kestrel binding: the site keeps listening where --urls / Kestrel config says.
        foreach (var added in services.Where(d => IsKestrelSetup(d) && !kestrelBefore.Contains(d)).ToList())
            services.Remove(added);

        // Report the plain-HTTP port in the discovery file: ws:// cannot reach the HTTPS endpoint listed first.
        var infoDescriptor = services.Last(d => d.ServiceType == typeof(IElectronHostInfo));
        var kitInfoType = infoDescriptor.ImplementationType
            ?? throw new InvalidOperationException("The Electron host's IElectronHostInfo registration changed shape.");
        services.Remove(infoDescriptor);
        services.AddSingleton(kitInfoType);
        services.AddSingleton<IElectronHostInfo>(sp =>
            new HttpPortHostInfo((IElectronHostInfo)sp.GetRequiredService(kitInfoType), sp.GetRequiredService<IServer>()));

        return builder;
    }

    /// <summary>
    /// Lets the Bridge socket past the site's default-deny authorization and its HTTPS redirect: the socket authenticates
    /// in <c>session.hello</c> (the launch token), not with the sign-in cookie. Call before authentication.
    /// </summary>
    public static WebApplication UseGadflyBridgeAccess(this WebApplication app)
    {
        if (app.Services.GetService<ElectronHostOptions>() is null)
            return app;

        app.Use((context, next) =>
        {
            if (IsBridgeRequest(context) && context.GetEndpoint() is { } endpoint
                && endpoint.Metadata.GetMetadata<IAllowAnonymous>() is null)
            {
                context.SetEndpoint(new Endpoint(
                    endpoint.RequestDelegate,
                    new EndpointMetadataCollection([.. endpoint.Metadata, new AllowAnonymousAttribute()]),
                    endpoint.DisplayName));
            }
            return next(context);
        });
        return app;
    }

    /// <summary>Maps the Bridge socket at <see cref="Path"/> and registers Gadfly's own methods.</summary>
    public static WebApplication MapGadflyBridge(this WebApplication app)
    {
        if (app.Services.GetService<ElectronHostOptions>() is null)
            return app;

        app.MapElectronHost();
        app.MapMethod("app.info", AppInfo);
        return app;
    }

    /// <summary>Whether the request is for the Bridge socket.</summary>
    public static bool IsBridgeRequest(HttpContext context) =>
        context.Request.Path.StartsWithSegments(Path, StringComparison.OrdinalIgnoreCase);

    /// <summary><c>app.info</c>: the app's name, version, protocol and capabilities.</summary>
    internal static JsonObject AppInfo() => new()
    {
        ["name"] = AppName,
        ["version"] = AppVersion.Label,
        ["commit"] = AppVersion.Commit,
        ["protocol"] = new JsonObject
        {
            ["version"] = HostProtocol.Version,
            ["minVersion"] = HostProtocol.MinVersion,
        },
        ["capabilities"] = new JsonArray([.. HostProtocol.Capabilities.Select(c => (JsonNode)c)]),
    };

    private static bool IsKestrelSetup(ServiceDescriptor d) =>
        d.ServiceType == typeof(IConfigureOptions<KestrelServerOptions>);

    /// <summary>The kit's host info, with the port taken from the app's plain-HTTP endpoint when it has one.</summary>
    private sealed class HttpPortHostInfo(IElectronHostInfo inner, IServer server) : IElectronHostInfo
    {
        private int _port;

        public string AppName => inner.AppName;
        public string HostName => inner.HostName;
        public string HostVersion => inner.HostVersion;
        public int Pid => inner.Pid;
        public DateTimeOffset StartedAt => inner.StartedAt;
        public string Epoch => inner.Epoch;
        public string Path => inner.Path;
        public bool IsPrimary => inner.IsPrimary;

        public int Port
        {
            get
            {
                if (_port != 0)
                    return _port;

                foreach (var address in server.Features.Get<IServerAddressesFeature>()?.Addresses ?? [])
                {
                    // Kestrel reports wildcard hosts as "+" or "*", which Uri does not parse; only the scheme and port matter.
                    var parsable = address.Replace("://+", "://localhost").Replace("://*", "://localhost");
                    if (Uri.TryCreate(parsable, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp && uri.Port > 0)
                        return _port = uri.Port;
                }

                return _port = inner.Port;
            }
        }

        public Uri Url => new($"ws://127.0.0.1:{Port}{Path}");
    }
}
