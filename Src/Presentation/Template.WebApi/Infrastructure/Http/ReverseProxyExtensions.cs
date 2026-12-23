using Microsoft.AspNetCore.HttpOverrides;
using IPNetwork = System.Net.IPNetwork;

namespace Template.WebApi.Infrastructure.Http;

/// <summary>
/// Trusted reverse proxies, bound from <c>ReverseProxySettings</c>. Empty by default: <c>X-Forwarded-For</c> is ignored
/// unless the connection comes from a listed network, so a client cannot choose its own address.
/// </summary>
public sealed class ReverseProxySettings
{
    public const string SectionName = nameof(ReverseProxySettings);

    /// <summary>Networks in CIDR notation, for example <c>10.0.0.0/8</c>.</summary>
    public string[] KnownNetworks { get; set; } = [];
}

public static class ReverseProxyExtensions
{
    /// <summary>
    /// Restores the client address behind the trusted proxy, which partitions the authentication rate limits (SEC-007)
    /// and identifies the client in the audit trail. Only the address of the nearest proxy hop is used.
    /// </summary>
    public static IApplicationBuilder UseTrustedReverseProxy(this IApplicationBuilder app, IConfiguration configuration)
    {
        var settings = configuration.GetSection(ReverseProxySettings.SectionName).Get<ReverseProxySettings>() ?? new();
        if (settings.KnownNetworks.Length == 0)
            return app;

        var options = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor, ForwardLimit = 1 };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();
        foreach (var network in settings.KnownNetworks)
        {
            options.KnownIPNetworks.Add(IPNetwork.TryParse(network, out var parsed)
                ? parsed
                : throw new InvalidOperationException($"{ReverseProxySettings.SectionName}:{nameof(ReverseProxySettings.KnownNetworks)} must contain networks in CIDR notation."));
        }

        return app.UseForwardedHeaders(options);
    }
}
