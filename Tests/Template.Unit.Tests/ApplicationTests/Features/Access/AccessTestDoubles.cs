using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Template.Application.Common.Concurrency;
using Template.Application.Interfaces;
using Template.Application.Interfaces.Access;
using Template.Application.Interfaces.Auditing;
using Template.Application.Services.Access;
using Template.Application.Settings;
using Template.Domain.Access;
using Template.Domain.Auditing;

namespace Template.Unit.Tests.ApplicationTests.Features.Access;

/// <summary>Port fakes for the session use cases. Token values are synthetic and never asserted in messages.</summary>
internal sealed class AccessTestDoubles
{
    public static readonly DateTime Start = new(2026, 10, 18, 12, 0, 0, DateTimeKind.Utc);

    public MutableClock Clock { get; } = new(Start);
    public FakeAccounts Accounts { get; } = new();
    public FakeTokens Tokens { get; } = new();
    public FakeSessions Sessions { get; } = new();
    public FakeAccessTokens AccessTokens { get; } = new();
    public FakeAccessLinkTokens AccessLinkTokens { get; } = new();
    public FakeAccessLinks AccessLinks { get; } = new();
    public FakeTwoStep TwoStep { get; } = new();
    public FakeTwoStepCodes TwoStepCodes { get; } = new();
    public FakeAuditTrail Audit { get; } = new();
    public FakeUnitOfWork UnitOfWork { get; } = new();
    public SessionSettings Settings { get; } = new();
    public IOptions<SessionSettings> Options => Microsoft.Extensions.Options.Options.Create(Settings);

    public SecurityAuditRecorder Recorder => new(Audit, Clock, new FixedRequestContext());

    public SessionFamily AddFamily(Guid userId, string tokenHash, DateTime? startedAt = null, string? stamp = null)
    {
        var family = SessionFamily.Start(Guid.NewGuid(), userId, stamp ?? FakeAccounts.Fingerprint, tokenHash, startedAt ?? Clock.UtcNow, Settings.ToPolicy());
        Sessions.Families.Add(family);
        return family;
    }

    internal sealed class MutableClock(DateTime utcNow) : IClock
    {
        public DateTime UtcNow { get; set; } = utcNow;
    }

    internal sealed class FixedRequestContext : IRequestContext
    {
        public string CorrelationId => "unit-test-trace";
    }

    internal sealed class FakeAccounts : IAccountDirectory
    {
        public static readonly string Fingerprint = Sha('s');
        public Guid UserId { get; } = Guid.NewGuid();
        public string Password { get; set; } = "synthetic-password";
        public string? CurrentFingerprint { get; set; } = Fingerprint;

        public Task<VerifiedAccount?> VerifyCredentialsAsync(string userName, string password, CancellationToken cancellationToken) =>
            Task.FromResult(userName == "synthetic-user" && password == Password ? new VerifiedAccount(UserId, Fingerprint) : null);

        public Task<string?> GetSecurityStampFingerprintAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(CurrentFingerprint);

        public Task<AccountProfile?> GetProfileAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(userId == UserId ? new AccountProfile(UserId, "synthetic-user", "Synthetic", ["Buyer", "Auditor"]) : null);

        /// <summary>Users considered active by ORG-006 checks; <see cref="UserId"/> is active by default.</summary>
        public HashSet<Guid> ActiveUsers { get; } = [];

        public Task<bool> IsActiveUserAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(userId == UserId || ActiveUsers.Contains(userId));

        public Task<Template.Application.Common.Paging.PagedResult<UserListItem>> SearchUsersAsync(
            UserSearch search, Template.Application.Common.Paging.PageRequest page, CancellationToken cancellationToken) =>
            Task.FromResult(new Template.Application.Common.Paging.PagedResult<UserListItem>(
                [new UserListItem(UserId, "synthetic-user", "Synthetic", true, ["Buyer"])], page.Page, page.PageSize, 1));
    }

    internal sealed class FakeTokens : ISessionTokenService
    {
        private int counter;

        public GeneratedRefreshToken NewRefreshToken()
        {
            var token = $"refresh-{Interlocked.Increment(ref counter)}";
            return new GeneratedRefreshToken(token, Hash(token));
        }

        public string? HashRefreshToken(string? token) => string.IsNullOrEmpty(token) ? null : Hash(token);

        public string CreateCsrfToken(Guid sessionFamilyId) => $"csrf-{sessionFamilyId:N}";

        public bool IsValidCsrfToken(Guid sessionFamilyId, string? csrfToken) => csrfToken == CreateCsrfToken(sessionFamilyId);

        public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    internal sealed class FakeSessions : ISessionFamilyRepository
    {
        public List<SessionFamily> Families { get; } = [];

        public void Add(SessionFamily family) => Families.Add(family);

        public Task<SessionFamily?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken) =>
            Task.FromResult(Families.SingleOrDefault(family => family.Contains(tokenHash)));

        public Task<IReadOnlyList<SessionFamily>> ListActiveAsync(Guid userId, DateTime nowUtc, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<SessionFamily>>(Families.Where(family => family.UserId == userId && family.IsActive(nowUtc))
                .OrderBy(family => family.CreatedAtUtc).ToList());

        public Task<bool> IsActiveAsync(Guid sessionFamilyId, Guid userId, DateTime nowUtc, CancellationToken cancellationToken) =>
            Task.FromResult(Families.Any(family => family.Id == sessionFamilyId && family.UserId == userId && family.IsActive(nowUtc)));
    }

    internal sealed class FakeAccessLinkTokens : IAccessLinkTokens
    {
        public (string Token, string Hash) Create()
        {
            var token = $"token-{Guid.NewGuid():N}";
            return (token, Hash(token));
        }

        public string Hash(string token) => FakeTokens.Hash(token);
    }

    internal sealed class FakeAccessLinks : IAccessLinkRepository
    {
        public List<AccessLink> Links { get; } = [];
        public List<(Guid UserId, Guid RequestId, string Template)> Messages { get; } = [];

        public Task<AccessLink?> FindAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Links.SingleOrDefault(link => link.UserId == userId));

        public Task<AccessLink?> FindByTokenHashAsync(string tokenHash, CancellationToken cancellationToken) =>
            Task.FromResult(Links.SingleOrDefault(link => link.TokenHash == tokenHash));

        public void Add(AccessLink link) => Links.Add(link);

        public void QueueMessage(AccessLink link, string template) => Messages.Add((link.UserId, link.RequestId, template));
    }

    internal sealed class FakeTwoStep : ITwoStepRepository
    {
        public List<TwoStepSignIn> Items { get; } = [];

        public Task<TwoStepSignIn?> FindAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Items.SingleOrDefault(item => item.UserId == userId));

        public Task<bool> IsEnabledAsync(Guid userId, CancellationToken cancellationToken) =>
            Task.FromResult(Items.Any(item => item.UserId == userId && item.IsEnabled));

        public void Add(TwoStepSignIn item) => Items.Add(item);

        public void Remove(TwoStepSignIn item) => Items.Remove(item);

        /// <summary>Turned on, with the recovery codes <c>recovery00</c> to <c>recovery09</c>.</summary>
        public TwoStepSignIn AddEnabled(Guid userId, long step = 1)
        {
            var item = TwoStepSignIn.Start(userId, "protected", Start);
            item.Enable(step, Enumerable.Range(0, TwoStepPolicy.RecoveryCodeCount).Select(index => FakeTokens.Hash($"recovery0{index}")), Start);
            Items.Add(item);
            return item;
        }
    }

    /// <summary>A code <c>000nnn</c> is the one of time step nnn; <c>999999</c> is always wrong.</summary>
    internal sealed class FakeTwoStepCodes : ITwoStepCodes
    {
        private int counter;
        public bool IsAvailable { get; set; } = true;

        public TwoStepKey CreateKey(Guid userId, string userName) => new($"protected-{++counter}", "MANUAL", $"otpauth://{userName}", "M0 0h1v1h-1z", 1);

        public long? FindStep(Guid userId, string protectedKey, string code, DateTime nowUtc) =>
            long.TryParse(code, out var step) && step < 1000 ? step : null;

        public IReadOnlyList<(string Code, string Hash)> CreateRecoveryCodes(Guid userId)
        {
            var batch = ++counter;
            return [.. Enumerable.Range(0, TwoStepPolicy.RecoveryCodeCount).Select(index => $"batch{batch:000}-{index:00}").Select(code => (code, FakeTokens.Hash(code.Replace("-", ""))))];
        }

        public string? HashRecoveryCode(Guid userId, string code) => code.Length == 10 ? FakeTokens.Hash(code) : null;
    }

    internal sealed class FakeAccessTokens : IAccessTokenIssuer
    {
        public List<Guid> IssuedFor { get; } = [];

        public Task<IssuedAccessToken> IssueAsync(Guid userId, Guid sessionFamilyId, CancellationToken cancellationToken)
        {
            IssuedFor.Add(sessionFamilyId);
            return Task.FromResult(new IssuedAccessToken($"access-{IssuedFor.Count}", Start.AddMinutes(15)));
        }
    }

    internal sealed class FakeAuditTrail : IAuditTrail
    {
        public List<AuditRecord> Records { get; } = [];

        public void Append(AuditRecord record) => Records.Add(record);
    }

    internal sealed class FakeUnitOfWork : IUnitOfWork
    {
        public int Saves { get; private set; }
        public int Discards { get; private set; }
        public int ConflictsToThrow { get; set; }

        public Task<bool> SaveChangesAsync(CancellationToken cancellationToken = default)
        {
            if (ConflictsToThrow > 0)
            {
                ConflictsToThrow--;
                throw new ConcurrencyConflictException("synthetic conflict");
            }

            Saves++;
            return Task.FromResult(true);
        }

        public void DiscardChanges() => Discards++;

        public Task BeginTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> CommitTransactionAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task RollbackTransactionAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    internal static string Sha(char seed) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seed.ToString())));
}
