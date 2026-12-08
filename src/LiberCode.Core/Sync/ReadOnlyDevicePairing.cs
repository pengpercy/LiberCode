using System.Security.Cryptography;

namespace LiberCode.Core.Sync;

// Secret-bearing values deliberately do not implement a record's synthesized ToString.
public sealed class PairingChallenge
{
    internal PairingChallenge(string secret, DateTimeOffset expiresAt) => (Secret, ExpiresAt) = (secret, expiresAt);
    public string Secret { get; }
    public DateTimeOffset ExpiresAt { get; }
}

public sealed class PairingCredential
{
    internal PairingCredential(string secret, DateTimeOffset expiresAt) => (Secret, ExpiresAt) = (secret, expiresAt);
    public string Secret { get; }
    public DateTimeOffset ExpiresAt { get; }
}

public sealed record SharedDevicePairing(string GuestId, GuestThreadScope Scope, DateTimeOffset ExpiresAt, bool IsPending);

/// <summary>Volatile, owner-initiated pairing for the exact registered read scope. Never writes secrets to disk.</summary>
public sealed class ReadOnlyDevicePairing(Func<GuestThreadScope, bool> isRegisteredScope, TimeProvider? clock = null)
{
    private readonly record struct Key(string GuestId, GuestThreadScope Scope);
    private sealed record Entry(byte[] Digest, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, long IssuedTimestamp, TimeSpan Lifetime, bool Pending);
    public const string LocalEnvironmentId = "environment:local";
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(3);
    public static readonly TimeSpan GrantLifetime = TimeSpan.FromMinutes(30);
    private const int MaximumEntries = 32;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly Dictionary<Key, Entry> _entries = [];
    private readonly object _gate = new();

    public PairingChallenge? Begin(string guestId, GuestThreadScope scope)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            Prune(now);
            var key = new Key(guestId, scope);
            if (_entries.Count >= MaximumEntries || _entries.ContainsKey(key) || !Registered(key)) return null;
            var secret = NewSecret(out var digest);
            var expiry = now + ChallengeLifetime;
            _entries.Add(key, new(digest, now, expiry, _clock.GetTimestamp(), ChallengeLifetime, true));
            return new(secret, expiry);
        }
    }

    public PairingCredential? Redeem(string guestId, GuestThreadScope scope, string challenge)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var key = new Key(guestId, scope);
            if (!TryGetCurrent(key, now, out var entry) || !entry.Pending || !Matches(challenge, entry.Digest))
                return null;
            var secret = NewSecret(out var digest);
            var expiry = now + GrantLifetime;
            CryptographicOperations.ZeroMemory(entry.Digest);
            _entries[key] = new(digest, now, expiry, _clock.GetTimestamp(), GrantLifetime, false);
            return new(secret, expiry);
        }
    }

    // Called on every reconnect/operation, not only once for the life of a socket.
    public bool Authorize(string guestId, GuestThreadScope scope, string credential)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var key = new Key(guestId, scope);
            return TryGetCurrent(key, now, out var entry) && !entry.Pending &&
                Matches(credential, entry.Digest) &&
                ReadOnlyGuestPolicy.Evaluate(new(guestId, scope, GuestOperation.ReadSharedThread),
                    new(guestId, scope, entry.IssuedAt, entry.ExpiresAt), now, guestReadsEnabled: true) == GuestReadDecision.Allowed;
        }
    }

    public bool Revoke(string guestId, GuestThreadScope scope)
    {
        lock (_gate) return Remove(new(guestId, scope));
    }

    public IReadOnlyList<SharedDevicePairing> List()
    {
        lock (_gate)
        {
            Prune(_clock.GetUtcNow());
            return _entries.Select(pair => new SharedDevicePairing(pair.Key.GuestId, pair.Key.Scope,
                pair.Value.ExpiresAt, pair.Value.Pending)).OrderBy(row => row.ExpiresAt).ToArray();
        }
    }

    private bool TryGetCurrent(Key key, DateTimeOffset now, out Entry entry)
    {
        if (!_entries.TryGetValue(key, out entry!)) return false;
        if (Current(key, entry, now)) return true;
        Remove(key);
        return false;
    }

    private bool Registered(Key key) => ReadOnlyGuestPolicy.IsIdentifier(key.GuestId) &&
        ReadOnlyGuestPolicy.IsValidScope(key.Scope) && isRegisteredScope(key.Scope);

    private bool Current(Key key, Entry entry, DateTimeOffset now) =>
        now >= entry.IssuedAt && now < entry.ExpiresAt &&
        _clock.GetElapsedTime(entry.IssuedTimestamp) < entry.Lifetime && Registered(key);

    private void Prune(DateTimeOffset now)
    {
        foreach (var (key, entry) in _entries)
            if (!Current(key, entry, now))
                Remove(key);
    }

    private bool Remove(Key key)
    {
        if (!_entries.Remove(key, out var previous)) return false;
        CryptographicOperations.ZeroMemory(previous.Digest);
        return true;
    }

    private static string NewSecret(out byte[] digest)
    {
        Span<byte> secret = stackalloc byte[32];
        RandomNumberGenerator.Fill(secret);
        digest = SHA256.HashData(secret);
        var encoded = Convert.ToHexString(secret);
        CryptographicOperations.ZeroMemory(secret);
        return encoded;
    }

    private static bool Matches(string? candidate, byte[] expected)
    {
        if (candidate is not { Length: 64 }) return false;
        Span<byte> secret = stackalloc byte[32];
        if (Convert.FromHexString(candidate.AsSpan(), secret, out _, out var written) != System.Buffers.OperationStatus.Done || written != secret.Length)
        {
            CryptographicOperations.ZeroMemory(secret);
            return false;
        }
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(secret, digest);
        CryptographicOperations.ZeroMemory(secret);
        var matches = CryptographicOperations.FixedTimeEquals(digest, expected);
        CryptographicOperations.ZeroMemory(digest);
        return matches;
    }
}
