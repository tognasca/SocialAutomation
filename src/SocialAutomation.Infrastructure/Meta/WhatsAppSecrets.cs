using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using SocialAutomation.Infrastructure.Security;

namespace SocialAutomation.Infrastructure.Meta;

public sealed class WhatsAppSecrets(IConfiguration configuration)
    : TenantSecretProtector(configuration, "Meta:WhatsApp:EncryptionKey")
{
    public string ContactKey(Guid tenantId, string contact)
    {
        var key = Key() ?? throw new InvalidOperationException("Chave WhatsApp indisponível.");
        return Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"whatsapp-contact:{tenantId:D}:{contact}")));
    }
}
