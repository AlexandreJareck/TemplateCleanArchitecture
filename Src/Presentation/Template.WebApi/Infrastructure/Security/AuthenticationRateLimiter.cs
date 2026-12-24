using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;
using Template.Application.Settings;

namespace Template.WebApi.Infrastructure.Security;

public enum AuthenticationRateLimitPolicy
{
    /// <summary>Partitioned by client IP and normalized user name (SEC-007).</summary>
    Login,

    /// <summary>
    /// Partitioned by client IP and session (the CSRF cookie is bound to the session family and survives rotation), plus a
    /// wider limit per client IP: people behind one office address do not consume each other's allowance.
    /// </summary>
    Refresh,

    /// <summary>Access links (SEC-012): client IP and typed identifier, plus the wider limit per client IP.</summary>
    AccessLink
}

/// <summary>
/// Fixed-window limiter of the authentication endpoints (SEC-007: 10 per minute by default), built on the
/// <c>System.Threading.RateLimiting</c> primitives that back ASP.NET Core rate limiting. It is applied by
/// <see cref="AuthenticationRateLimitAttribute"/> only, so no other endpoint is affected. Partition keys are SHA-256
/// digests: the limiter never holds a user name or address in clear text.
/// </summary>
public sealed class AuthenticationRateLimiter : IDisposable
{
    /// <summary>The per-address refresh limit is this many times the per-session limit.</summary>
    public const int RefreshAddressMultiplier = 10;

    private readonly PartitionedRateLimiter<string> limiter;
    private readonly PartitionedRateLimiter<string> refreshAddressLimiter;
    private readonly TimeSpan window;

    public AuthenticationRateLimiter(IOptions<SessionSettings> settings)
    {
        var permitLimit = settings.Value.RateLimitPermitLimit;
        window = settings.Value.RateLimitWindow;
        limiter = FixedWindow(permitLimit, window);
        refreshAddressLimiter = FixedWindow((int)Math.Min((long)permitLimit * RefreshAddressMultiplier, int.MaxValue), window);
    }

    private static PartitionedRateLimiter<string> FixedWindow(int permitLimit, TimeSpan window) =>
        PartitionedRateLimiter.Create<string, string>(key => RateLimitPartition.GetFixedWindowLimiter(
            key,
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = window,
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    /// <summary>Returns <c>null</c> when allowed, otherwise the delay to send in <c>Retry-After</c>.</summary>
    public TimeSpan? TryAcquire(AuthenticationRateLimitPolicy policy, HttpContext context, string? userName)
    {
        // The address limit comes first: it also bounds how many session partitions invented cookies can create.
        var retryAfter = policy == AuthenticationRateLimitPolicy.Login
            ? null
            : Acquire(refreshAddressLimiter, AuditKey(policy, context, userName));
        // The use of a link has no identifier: its token is unguessable, so the address limit is enough.
        if (retryAfter is null && policy == AuthenticationRateLimitPolicy.AccessLink && userName is null)
            return null;
        return retryAfter ?? Acquire(limiter, PartitionKey(policy, context, userName));
    }

    private TimeSpan? Acquire(PartitionedRateLimiter<string> partitions, string key)
    {
        using var lease = partitions.AttemptAcquire(key);
        if (lease.IsAcquired)
            return null;

        return lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) && retryAfter > TimeSpan.Zero ? retryAfter : window;
    }

    public static string PartitionKey(AuthenticationRateLimitPolicy policy, HttpContext context, string? userName)
    {
        var address = Address(context);
        return Digest(policy, policy != AuthenticationRateLimitPolicy.Refresh
            ? $"{policy}|{address}|{(userName ?? string.Empty).Trim().ToUpperInvariant()}"
            : $"refresh|{address}|{context.Request.Cookies[SessionCookies.CsrfCookieName]}");
    }

    /// <summary>
    /// Key that samples the audit of rejected requests. A refresh is sampled per client IP, because the session part of its
    /// partition comes from the client and could otherwise be varied to write one audit record per request.
    /// </summary>
    public static string AuditKey(AuthenticationRateLimitPolicy policy, HttpContext context, string? userName) =>
        policy != AuthenticationRateLimitPolicy.Login ? Digest(policy, $"{policy}|{Address(context)}") : PartitionKey(policy, context, userName);

    private static string Address(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private static string Digest(AuthenticationRateLimitPolicy policy, string raw) =>
        $"{policy}:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)))}";

    public void Dispose()
    {
        limiter.Dispose();
        refreshAddressLimiter.Dispose();
    }
}
