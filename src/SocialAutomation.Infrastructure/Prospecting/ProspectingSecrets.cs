using Microsoft.Extensions.Configuration;
using SocialAutomation.Infrastructure.Security;

namespace SocialAutomation.Infrastructure.Prospecting;

public sealed class ProspectingSecrets(IConfiguration configuration)
    : TenantSecretProtector(configuration, "Prospecting:EncryptionKey");
