using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace SocialAutomation.Infrastructure.Prospecting;

public sealed class ProspectingSecrets(IConfiguration configuration)
{
    private byte[]? Key()
    {
        var value = configuration["Prospecting:EncryptionKey"];
        if (string.IsNullOrWhiteSpace(value)) return null;
        Span<byte> buffer = stackalloc byte[32];
        return Convert.TryFromBase64String(value, buffer, out var size) && size == 32 ? buffer.ToArray() : null;
    }

    public bool IsConfigured => Key() is not null;

    public string Protect(Guid tenantId, string secret)
    {
        var key = Key() ?? throw new InvalidOperationException("Chave de criptografia da prospecção indisponível.");
        var plaintext = Encoding.UTF8.GetBytes(secret);
        var buffer = new byte[28 + plaintext.Length];
        RandomNumberGenerator.Fill(buffer.AsSpan(0, 12));
        using var cipher = new AesGcm(key, 16);
        cipher.Encrypt(buffer.AsSpan(0, 12), plaintext, buffer.AsSpan(28), buffer.AsSpan(12, 16), tenantId.ToByteArray());
        return Convert.ToBase64String(buffer);
    }

    public string Unprotect(Guid tenantId, string encrypted)
    {
        var key = Key() ?? throw new InvalidOperationException("Chave de criptografia da prospecção indisponível.");
        var buffer = Convert.FromBase64String(encrypted);
        var plaintext = new byte[buffer.Length - 28];
        using var cipher = new AesGcm(key, 16);
        cipher.Decrypt(buffer.AsSpan(0, 12), buffer.AsSpan(28), buffer.AsSpan(12, 16), plaintext, tenantId.ToByteArray());
        return Encoding.UTF8.GetString(plaintext);
    }
}
