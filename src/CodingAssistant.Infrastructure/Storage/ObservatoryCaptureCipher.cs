using System.Security.Cryptography;
using System.Text;
using CodingAssistant.Domain.Observatory;

namespace CodingAssistant.Infrastructure.Storage;

/// <summary>Encrypted bytes only. Plaintext is owned and cleared by the caller.</summary>
internal sealed record ObservatoryEncryptedCapture(byte[] Nonce, byte[] Ciphertext, byte[] Tag);

/// <summary>G1 cryptographic primitive; not connected to inference, storage or API admission yet.</summary>
internal static class ObservatoryCaptureCipher
{
    internal const int KeyBytes = 32;
    internal const int NonceBytes = 12;
    internal const int TagBytes = 16;

    internal static ObservatoryEncryptedCapture Encrypt(CaptureIdentity identity, ReadOnlySpan<byte> plaintext,
        ReadOnlySpan<byte> key)
    {
        identity.Validate();
        if (key.Length != KeyBytes || plaintext.Length != identity.PlaintextBytes)
        {
            throw new CryptographicException("Invalid capture envelope.");
        }

        var nonce = RandomNumberGenerator.GetBytes(NonceBytes);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagBytes];
        using var cipher = new AesGcm(key, TagBytes);
        cipher.Encrypt(nonce, plaintext, ciphertext, tag, AssociatedData(identity));
        return new ObservatoryEncryptedCapture(nonce, ciphertext, tag);
    }

    internal static byte[] Decrypt(CaptureIdentity identity, ObservatoryEncryptedCapture envelope, ReadOnlySpan<byte> key)
    {
        identity.Validate();
        if (key.Length != KeyBytes || envelope.Nonce.Length != NonceBytes ||
            envelope.Tag.Length != TagBytes || envelope.Ciphertext.Length != identity.PlaintextBytes)
        {
            throw new CryptographicException("Invalid capture envelope.");
        }

        var plaintext = new byte[identity.PlaintextBytes];
        try
        {
            using var cipher = new AesGcm(key, TagBytes);
            cipher.Decrypt(envelope.Nonce, envelope.Ciphertext, envelope.Tag, plaintext, AssociatedData(identity));
            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
    }

    // Versioned, invariant, unambiguous fields: validated lowercase hex identifiers,
    // numeric ordinals and enum codes, UTC ticks, flags and length. No user text.
    private static byte[] AssociatedData(CaptureIdentity identity) =>
        Encoding.ASCII.GetBytes(FormattableString.Invariant(
            $"CodingAssistant|Observatory|{CaptureIdentity.SchemaVersion}|{identity.ProjectId.Value}|{identity.CaptureId}|{identity.InvocationId}|{identity.Round}|{identity.ConsultationOrdinal ?? 0}|{identity.PolicyRevision}|{(int)identity.Level}|{(int)identity.Classification}|{identity.CreatedUtc.UtcTicks}|{identity.ExpiresUtc.UtcTicks}|{(identity.Redacted ? 1 : 0)}|{(identity.Truncated ? 1 : 0)}|{identity.PlaintextBytes}"));
}
