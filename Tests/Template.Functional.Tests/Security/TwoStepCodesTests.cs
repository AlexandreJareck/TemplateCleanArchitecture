using System.Text;
using Microsoft.Extensions.Options;
using Shouldly;
using Template.Infrastructure.Identity.Sessions;
using Template.Infrastructure.Identity.Settings;

namespace Template.Functional.Tests.Security;

/// <summary>Cryptography of the second step (SEC-013..015). Keys are synthetic.</summary>
public sealed class TwoStepCodesTests
{
    private static readonly DateTime Now = new(2026, 12, 24, 12, 0, 10, DateTimeKind.Utc);
    private static readonly long Step = new DateTimeOffset(Now).ToUnixTimeSeconds() / TwoStepCodes.StepSeconds;
    private readonly Guid user = Guid.NewGuid();
    private readonly TwoStepCodes codes = Create('k');

    private static TwoStepCodes Create(char seed) => new(Options.Create(new TwoStepSettings { Key = new string(seed, 32) }));

    [Theory]
    [InlineData(59, "287082")]
    [InlineData(1111111109, "081804")]
    [InlineData(1111111111, "050471")]
    [InlineData(1234567890, "005924")]
    [InlineData(2000000000, "279037")]
    [InlineData(20000000000, "353130")]
    public void Codes_MatchTheVectorsOfRfc6238(long seconds, string expected) =>
        TwoStepCodes.ComputeCode(Encoding.ASCII.GetBytes("12345678901234567890"), seconds / 30).ShouldBe(expected);

    [Theory]
    [InlineData("f", "MY")]
    [InlineData("foobar", "MZXW6YTBOI")]
    [InlineData("fooba", "MZXW6YTB")]
    public void Base32_MatchesRfc4648(string text, string expected) => TwoStepCodes.Base32(Encoding.ASCII.GetBytes(text)).ShouldBe(expected);

    [Fact]
    public void AKey_AcceptsTheNeighbouringSteps_AndIsBoundToTheUserAndTheInstallation()
    {
        var key = codes.CreateKey(user, "ana maria");
        var secret = TwoStepTestCodes.Decode(key.ManualKey);

        secret.Length.ShouldBe(20);
        foreach (var offset in new[] { -1, 0, 1 })
            codes.FindStep(user, key.ProtectedKey, TwoStepCodes.ComputeCode(secret, Step + offset), Now).ShouldBe(Step + offset);
        codes.FindStep(user, key.ProtectedKey, TwoStepCodes.ComputeCode(secret, Step + 3), Now).ShouldBeNull();

        var valid = TwoStepCodes.ComputeCode(secret, Step);
        codes.FindStep(Guid.NewGuid(), key.ProtectedKey, valid, Now).ShouldBeNull();
        Create('x').FindStep(user, key.ProtectedKey, valid, Now).ShouldBeNull();
        foreach (var damaged in new[] { "", "v1.", "v1.AAAA", "v1.not base64", key.ProtectedKey[3..] })
            codes.FindStep(user, damaged, valid, Now).ShouldBeNull();
        foreach (var malformed in new[] { "", "12345", "1234567", "12a456" })
            codes.FindStep(user, key.ProtectedKey, malformed, Now).ShouldBeNull();
        key.ProtectedKey.ShouldNotContain(key.ManualKey);
        key.ProtectedKey.Length.ShouldBeLessThanOrEqualTo(200);
        key.Uri.ShouldBe($"otpauth://totp/Procurement%20Hub:ana%20maria?secret={key.ManualKey}&issuer=Procurement%20Hub&algorithm=SHA1&digits=6&period=30");
    }

    [Fact]
    public void TheQrCode_HasTheFinderPatterns_InsideAQuietZone()
    {
        var key = codes.CreateKey(user, "ana");

        // Four light units around; each finder pattern starts with a run of exactly seven dark units.
        key.QrPath.ShouldStartWith("M4 4h7v1h-7z");
        key.QrPath.ShouldContain($"M{key.QrSize - 11} 4h7v1h-7z");
        key.QrPath.ShouldContain($"M4 {key.QrSize - 11}h7v1h-7z");
        key.QrPath.ShouldMatch("^(M[0-9]+ [0-9]+h[0-9]+v1h-[0-9]+z)+$");
    }

    [Fact]
    public void RecoveryCodes_AreDifferent_AndHashedPerUser()
    {
        var created = codes.CreateRecoveryCodes(user);

        created.Select(code => code.Hash).Distinct().Count().ShouldBe(10);
        foreach (var (code, hash) in created)
        {
            code.ShouldMatch("^[a-z2-9]{5}-[a-z2-9]{5}$");
            codes.HashRecoveryCode(user, code.Replace("-", "").ToUpperInvariant()).ShouldBe(hash);
            codes.HashRecoveryCode(Guid.NewGuid(), code.Replace("-", "")).ShouldNotBe(hash);
        }
        codes.HashRecoveryCode(user, "short").ShouldBeNull();
        codes.HashRecoveryCode(user, "abcde0fghj").ShouldBeNull();
    }

    [Theory]
    [InlineData("", "Hub", true)]
    [InlineData("short", "Hub", false)]
    [InlineData("0123456789012345678901234567890123", "Hub", true)]
    [InlineData("", " ", false)]
    [InlineData("", "A:B", false)]
    public void Settings_AreValidated_WithoutEchoingTheKey(string key, string issuer, bool valid)
    {
        var result = new TwoStepSettingsValidator().Validate(null, new TwoStepSettings { Key = key, Issuer = issuer });
        result.Succeeded.ShouldBe(valid);
        if (key.Length > 0 && !valid)
            result.FailureMessage!.ShouldNotContain(key);
        Create('k').IsAvailable.ShouldBeTrue();
        new TwoStepCodes(Options.Create(new TwoStepSettings())).IsAvailable.ShouldBeFalse();
    }
}

/// <summary>What an authenticator app does.</summary>
internal static class TwoStepTestCodes
{
    public static byte[] Decode(string base32)
    {
        var bits = string.Concat(base32.Select(character => Convert.ToString("ABCDEFGHIJKLMNOPQRSTUVWXYZ234567".IndexOf(character), 2).PadLeft(5, '0')));
        return [.. Enumerable.Range(0, bits.Length / 8).Select(index => Convert.ToByte(bits.Substring(index * 8, 8), 2))];
    }

    /// <summary>Code of the current step plus <paramref name="offset"/>; near the end of a step it waits for the next one.</summary>
    public static async Task<string> CreateAsync(string manualKey, int offset)
    {
        var left = 30_000 - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() % 30_000;
        if (left < 3_000)
            await Task.Delay((int)left + 50);
        return TwoStepCodes.ComputeCode(Decode(manualKey), DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30 + offset);
    }
}
