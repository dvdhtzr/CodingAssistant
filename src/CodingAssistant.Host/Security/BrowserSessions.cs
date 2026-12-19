using System.Buffers.Binary;
using System.Security.Cryptography;

namespace CodingAssistant.Host.Security;

/// <summary>
/// Stateless 12-hour browser bearer for the same-origin Windows UI (ported from v1
/// <c>LocalBrowserSessions</c>). The token holds its issue time, a random nonce and a
/// truncated HMAC keyed by the owner token, so the owner token itself is never sent
/// to the browser. Sessions expire but cannot be revoked individually; rotating the
/// owner token revokes all of them.
/// </summary>
public sealed class BrowserSessions(byte[] ownerKey, TimeProvider clock)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(12);

    public string Issue()
    {
        var bytes = new byte[32];
        var now = checked((uint)clock.GetUtcNow().ToUnixTimeSeconds());
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(0, 4), now);
        RandomNumberGenerator.Fill(bytes.AsSpan(4, 12));
        HMACSHA256.HashData(ownerKey, bytes.AsSpan(0, 16)).AsSpan(0, 16).CopyTo(bytes.AsSpan(16, 16));
        return Convert.ToHexStringLower(bytes);
    }

    public bool IsValid(string token)
    {
        if (!OwnerToken.IsWellFormed(token))
        {
            return false;
        }

        var bytes = Convert.FromHexString(token);
        var issued = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(0, 4));
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (issued > now || now - issued > Lifetime.TotalSeconds)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(ownerKey, bytes.AsSpan(0, 16));
        return CryptographicOperations.FixedTimeEquals(bytes.AsSpan(16, 16), expected.AsSpan(0, 16));
    }

    /// <summary>
    /// Allows the session bootstrap only for a same-origin request from this app's own UI
    /// on Windows. Browsers cannot forge <c>Sec-Fetch-Site</c> or add the custom header
    /// cross-origin without CORS, which is not enabled; the Host check blocks DNS rebinding.
    /// This does not defend against other local processes, which can send any headers;
    /// the local user account is inside the trust boundary.
    /// </summary>
    public static bool MayBootstrap(HttpRequest request) =>
        OperatingSystem.IsWindows() &&
        HttpMethods.IsPost(request.Method) &&
        request.Host.Host == "127.0.0.1" &&
        request.Headers["Sec-Fetch-Site"] == "same-origin" &&
        request.Headers["X-CodingAssistant-Client"] == "mission-control" &&
        request.Headers.Origin == $"http://127.0.0.1:{request.Host.Port}";
}
