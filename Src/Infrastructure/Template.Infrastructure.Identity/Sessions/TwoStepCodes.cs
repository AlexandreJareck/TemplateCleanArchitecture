using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using QRCoder;
using Template.Application.Interfaces.Access;
using Template.Domain.Access;
using Template.Infrastructure.Identity.Settings;

namespace Template.Infrastructure.Identity.Sessions;

/// <summary>
/// Second-step cryptography (SEC-013..015).
/// <list type="bullet">
/// <item>Codes follow RFC 6238 with the parameters every authenticator app supports: SHA-1, 6 digits, 30 seconds. The
/// neighbouring steps are accepted for clock differences. The step is returned, so the caller can refuse a replay;
/// the provider of ASP.NET Core Identity does not offer that and stores the key in clear text.</item>
/// <item>Keys are stored with AES-256-GCM bound to the user, under a key derived from <c>TwoStepSettings:Key</c>.</item>
/// <item>Recovery codes are stored as HMAC-SHA256 bound to the user, so the database alone does not allow guessing.</item>
/// </list>
/// No value produced here is logged.
/// </summary>
public sealed class TwoStepCodes(IOptions<TwoStepSettings> settings) : ITwoStepCodes
{
    public const int StepSeconds = 30;
    private const int SecretBytes = 20;
    private const int Digits = 6;
    private const int RecoveryCodeLength = 10;
    private const string Version = "v1.";

    // Without characters that people confuse when they copy by hand.
    private const string RecoveryAlphabet = "abcdefghjkmnpqrstuvwxyz23456789";
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    private readonly Lazy<byte[]> encryptionKey = new(() => Derive(settings.Value.Key, "template.two-step.encryption.v1"));
    private readonly Lazy<byte[]> recoveryKey = new(() => Derive(settings.Value.Key, "template.two-step.recovery.v1"));

    public bool IsAvailable => settings.Value.Key.Length > 0;

    public TwoStepKey CreateKey(Guid userId, string userName)
    {
        var secret = RandomNumberGenerator.GetBytes(SecretBytes);
        var text = Base32(secret);
        var issuer = Uri.EscapeDataString(settings.Value.Issuer);
        var uri = $"otpauth://totp/{issuer}:{Uri.EscapeDataString(userName)}?secret={text}&issuer={issuer}&algorithm=SHA1&digits={Digits}&period={StepSeconds}";
        var (path, size) = Draw(uri);
        return new TwoStepKey(Protect(userId, secret), text, uri, path, size);
    }

    public long? FindStep(Guid userId, string protectedKey, string code, DateTime nowUtc)
    {
        if (code.Length != Digits || !code.All(char.IsAsciiDigit) || Unprotect(userId, protectedKey) is not { } secret)
            return null;
        var current = new DateTimeOffset(nowUtc, TimeSpan.Zero).ToUnixTimeSeconds() / StepSeconds;
        var presented = Encoding.ASCII.GetBytes(code);
        long? found = null;
        foreach (var step in (long[])[current - 1, current, current + 1])
        {
            if (CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(ComputeCode(secret, step)), presented))
                found = step;
        }
        return found;
    }

    public IReadOnlyList<(string Code, string Hash)> CreateRecoveryCodes(Guid userId)
    {
        var codes = new Dictionary<string, string>(StringComparer.Ordinal);
        while (codes.Count < TwoStepPolicy.RecoveryCodeCount)
        {
            var code = RandomNumberGenerator.GetString(RecoveryAlphabet, RecoveryCodeLength);
            codes[$"{code[..5]}-{code[5..]}"] = Hash(userId, code);
        }
        return [.. codes.Select(pair => (pair.Key, pair.Value))];
    }

    public string? HashRecoveryCode(Guid userId, string code)
    {
        var typed = code.ToLowerInvariant();
        return typed.Length == RecoveryCodeLength && typed.All(RecoveryAlphabet.Contains) ? Hash(userId, typed) : null;
    }

    /// <summary>RFC 4226 code of one time step.</summary>
    public static string ComputeCode(ReadOnlySpan<byte> secret, long step)
    {
        Span<byte> counter = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> hash = stackalloc byte[HMACSHA1.HashSizeInBytes];
        HMACSHA1.HashData(secret, counter, hash);
        var number = BinaryPrimitives.ReadInt32BigEndian(hash[(hash[^1] & 0x0F)..]) & 0x7FFFFFFF;
        return (number % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>RFC 4648 Base32 without padding, the form that authenticator apps accept.</summary>
    public static string Base32(ReadOnlySpan<byte> value)
    {
        var text = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var item in value)
        {
            buffer = (buffer << 8) | item;
            for (bits += 8; bits >= 5; bits -= 5)
                text.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]);
            buffer &= (1 << bits) - 1;
        }
        return bits == 0 ? text.ToString() : text.Append(Base32Alphabet[(buffer << (5 - bits)) & 31]).ToString();
    }

    private string Protect(Guid userId, byte[] secret)
    {
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];
        var cipher = new byte[secret.Length];
        using var aes = new AesGcm(encryptionKey.Value, tag.Length);
        aes.Encrypt(nonce, secret, cipher, tag, userId.ToByteArray());
        return Version + Convert.ToBase64String([.. nonce, .. tag, .. cipher]);
    }

    /// <summary><c>null</c> when the value belongs to another user or was protected with another installation key.</summary>
    private byte[]? Unprotect(Guid userId, string protectedKey)
    {
        int nonce = AesGcm.NonceByteSizes.MaxSize, tag = AesGcm.TagByteSizes.MaxSize;
        var bytes = new byte[nonce + tag + SecretBytes];
        if (!IsAvailable || !protectedKey.StartsWith(Version, StringComparison.Ordinal)
            || !Convert.TryFromBase64String(protectedKey[Version.Length..], bytes, out var written) || written != bytes.Length)
            return null;
        var secret = new byte[SecretBytes];
        using var aes = new AesGcm(encryptionKey.Value, tag);
        try
        {
            aes.Decrypt(bytes.AsSpan(0, nonce), bytes.AsSpan(nonce + tag), bytes.AsSpan(nonce, tag), secret, userId.ToByteArray());
            return secret;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private string Hash(Guid userId, string code) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(recoveryKey.Value, (byte[])[.. userId.ToByteArray(), .. Encoding.ASCII.GetBytes(code)]));

    /// <summary>One SVG path with a rectangle per horizontal run of dark modules; the library adds the quiet zone.</summary>
    private static (string Path, int Size) Draw(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var rows = data.ModuleMatrix;
        var path = new StringBuilder();
        for (var y = 0; y < rows.Count; y++)
        {
            for (var x = 0; x < rows.Count; x++)
            {
                if (!rows[y][x])
                    continue;
                var start = x;
                while (x < rows.Count && rows[y][x])
                    x++;
                path.Append(CultureInfo.InvariantCulture, $"M{start} {y}h{x - start}v1h-{x - start}z");
            }
        }
        return (path.ToString(), rows.Count);
    }

    private static byte[] Derive(string key, string purpose) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(key), 32, salt: [], info: Encoding.ASCII.GetBytes(purpose));
}
