using System.Text;
using Microsoft.Extensions.Options;

namespace Template.Infrastructure.Identity.Settings;

/// <summary>
/// Two-step sign-in (SEC-013). Without <see cref="Key"/> nobody can turn it on, and accounts that already use it cannot
/// sign in until the same key is back. It is separate from the JWT key, whose rotation must not disable every phone.
/// </summary>
public sealed class TwoStepSettings
{
    public const string SectionName = nameof(TwoStepSettings);
    public const int MinimumKeyBytes = 32;

    /// <summary>Secret that encrypts the authenticator keys and authenticates the recovery codes; no code default.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Name that the authenticator app shows beside the code.</summary>
    public string Issuer { get; set; } = "Procurement Hub";
}

/// <summary>Startup validation. Messages name keys only, never values.</summary>
public sealed class TwoStepSettingsValidator : IValidateOptions<TwoStepSettings>
{
    public ValidateOptionsResult Validate(string? name, TwoStepSettings options)
    {
        const string section = TwoStepSettings.SectionName;
        if (!string.IsNullOrEmpty(options.Key) && Encoding.UTF8.GetByteCount(options.Key) < TwoStepSettings.MinimumKeyBytes)
            return ValidateOptionsResult.Fail($"{section}:Key must be at least {TwoStepSettings.MinimumKeyBytes} bytes.");
        return string.IsNullOrWhiteSpace(options.Issuer) || options.Issuer.Contains(':')
            ? ValidateOptionsResult.Fail($"{section}:Issuer is required and cannot contain a colon.")
            : ValidateOptionsResult.Success;
    }
}
