using Template.Application.Interfaces.Access;

namespace Template.Infrastructure.Identity.Sessions;

/// <summary>Access-link tokens have the same strength and stored form as refresh tokens; no signing key is needed.</summary>
public sealed class AccessLinkTokens : IAccessLinkTokens
{
    public (string Token, string Hash) Create()
    {
        var generated = SessionTokenService.NewToken();
        return (generated.Token, generated.Hash);
    }

    public string? Hash(string token) => SessionTokenService.HashToken(token);
}
