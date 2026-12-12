using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Shanyraq.Core;

/// <summary>A pinned (or pending) teacher key: base64 SPKI, fingerprint, PC name and when it was added/seen.</summary>
public sealed record TrustedTeacher(string Pk, string Fp, string Name, DateTimeOffset At)
{
    public JsonObject ToJson(string atKey) => new() { ["pk"] = Pk, ["fp"] = Fp, ["name"] = Name, [atKey] = At.ToUnixTimeSeconds() };

    public static TrustedTeacher? FromJson(JsonNode? n, string atKey) => n is JsonObject o && Json.Str(o["pk"]).Length > 0
        ? new TrustedTeacher(Json.Str(o["pk"]), Json.Str(o["fp"]), Json.Str(o["name"]), DateTimeOffset.FromUnixTimeSeconds((long)Json.Double(o[atKey], 0)))
        : null;
}

/// <summary>Outcome of <see cref="TeacherTrust.Admit"/>.</summary>
public enum TrustResult { Trusted, PinnedNow, Pending, StillPending }

/// <summary>
/// Student's pinned teacher keys (PROTOCOL.md, "Teacher pinning"): trust on first use, then unknown keys become a
/// single pending entry the student PC's settings can allow. Thread-safe; <see cref="Changed"/> fires after every change.
/// </summary>
public sealed class TeacherTrust
{
    private readonly object _lock = new();
    private readonly List<TrustedTeacher> _trusted = [];
    private TrustedTeacher? _pending;

    public TeacherTrust(IEnumerable<TrustedTeacher>? trusted = null, TrustedTeacher? pending = null)
    {
        if (trusted is not null) _trusted.AddRange(trusted.GroupBy(t => t.Pk).Select(g => g.First()));
        _pending = pending is not null && _trusted.All(t => t.Pk != pending.Pk) ? pending : null;
    }

    /// <summary>Raised (outside the lock) after the lists changed, e.g. to save them.</summary>
    public event Action<TeacherTrust>? Changed;

    public IReadOnlyList<TrustedTeacher> Trusted { get { lock (_lock) return [.. _trusted]; } }
    public TrustedTeacher? Pending { get { lock (_lock) return _pending; } }

    /// <summary>First 16 hex chars (upper case) of SHA-256 over the SPKI bytes.</summary>
    public static string FingerprintOf(byte[] spki) => Convert.ToHexString(SHA256.HashData(spki))[..16];

    /// <summary>"AB12CD34EF567890" → "AB12 CD34 EF56 7890".</summary>
    public static string Grouped(string fp) => string.Join(' ', Enumerable.Range(0, (fp.Length + 3) / 4).Select(i => fp.Substring(i * 4, Math.Min(4, fp.Length - i * 4))));

    public bool IsTrusted(string pk) { lock (_lock) return _trusted.Any(t => t.Pk == pk); }

    /// <summary>
    /// Called after a teacher proved its key and passed the password check: trusted → Trusted; nobody pinned yet →
    /// pinned now; otherwise stored as the pending teacher (replacing an older pending one) → Pending, or StillPending
    /// when it already was the pending one.
    /// </summary>
    public TrustResult Admit(TeacherProof proof)
    {
        TrustResult r;
        lock (_lock)
        {
            if (_trusted.Any(t => t.Pk == proof.Pk)) return TrustResult.Trusted;
            if (_trusted.Count == 0)
            {
                _trusted.Add(new TrustedTeacher(proof.Pk, proof.Fp, proof.Name, DateTimeOffset.UtcNow));
                _pending = null;
                r = TrustResult.PinnedNow;
            }
            else
            {
                if (_pending?.Pk == proof.Pk && _pending.Name == proof.Name) return TrustResult.StillPending;
                _pending = new TrustedTeacher(proof.Pk, proof.Fp, proof.Name, DateTimeOffset.UtcNow);
                r = TrustResult.Pending;
            }
        }
        Changed?.Invoke(this);
        return r;
    }

    /// <summary>Moves the pending teacher to the trusted list (only if it still has fingerprint <paramref name="fp"/>).</summary>
    public bool AllowPending(string fp)
    {
        lock (_lock)
        {
            if (_pending is null || _pending.Fp != fp) return false;
            _trusted.Add(_pending with { At = DateTimeOffset.UtcNow });
            _pending = null;
        }
        Changed?.Invoke(this);
        return true;
    }

    public bool Remove(string pk)
    {
        lock (_lock) { if (_trusted.RemoveAll(t => t.Pk == pk) == 0) return false; }
        Changed?.Invoke(this);
        return true;
    }

    public void DismissPending()
    {
        lock (_lock) { if (_pending is null) return; _pending = null; }
        Changed?.Invoke(this);
    }
}
