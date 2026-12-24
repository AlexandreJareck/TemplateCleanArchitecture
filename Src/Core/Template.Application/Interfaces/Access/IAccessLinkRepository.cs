#nullable enable
using Template.Domain.Access;

namespace Template.Application.Interfaces.Access;

/// <summary>Access links by user (one each, SEC-011) and the queue of their messages.</summary>
public interface IAccessLinkRepository
{
    Task<AccessLink?> FindAsync(Guid userId, CancellationToken cancellationToken);

    Task<AccessLink?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken);

    void Add(AccessLink link);

    /// <summary>Queues the message of the current request in the same commit. The token is created only when it is sent.</summary>
    void QueueMessage(AccessLink link, string template);
}

/// <summary>256-bit random tokens of access links. Only the hash is stored; the token itself goes only into the e-mail (SEC-011).</summary>
public interface IAccessLinkTokens
{
    (string Token, string Hash) Create();

    /// <summary>Hash of a presented token, or <c>null</c> when it cannot be one.</summary>
    string? Hash(string token);
}

/// <summary>Whether this installation can send access links: the e-mail channel is on and the address of the application is known.</summary>
public sealed record AccessLinkChannel(bool IsAvailable);
