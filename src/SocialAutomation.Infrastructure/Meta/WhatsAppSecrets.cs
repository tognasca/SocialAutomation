using Microsoft.Extensions.Configuration;
using SocialAutomation.Infrastructure.Security;

namespace SocialAutomation.Infrastructure.Meta;

public sealed class WhatsAppSecrets(IConfiguration configuration)
    : TenantSecretProtector(configuration, "Meta:WhatsApp:EncryptionKey");
