using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using SocialAutomation.Infrastructure.Meta;

namespace SocialAutomation.IntegrationTests.Api;

public sealed class WhatsAppGraphTests
{
    [Fact]
    public void RedeliveryUsesTheSameKeyAndKeepsOnlyOperationalMetadata()
    {
        const string payload = """
            {"object":"whatsapp_business_account","entry":[{"id":"42","changes":[{
              "field":"messages","value":{"metadata":{"phone_number_id":"99"},
                "messages":[{"id":"wamid.1","from":"5511000000000","text":{"body":"personal"}}],
                "statuses":[{"id":"wamid.2","status":"sent"},{"id":"wamid.2","status":"delivered",
                  "pricing":{"category":"utility","billable":true}}]}}]}]}
            """;
        var events = WhatsAppWebhookEvent.Parse(Encoding.UTF8.GetBytes(payload));
        Assert.Equal(events.ToArray(), WhatsAppWebhookEvent.Parse(Encoding.UTF8.GetBytes(payload)).ToArray());
        Assert.Equal(3, events.Count);
        Assert.Equal(3, events.Select(item => item.Key).Distinct().Count());
        Assert.All(events, item =>
        {
            Assert.Equal("42", item.WabaId);
            Assert.Equal("99", item.PhoneId);
        });
        Assert.Equal("utility", events[2].Category);
        Assert.True(events[2].Billable);
        Assert.DoesNotContain("personal", JsonSerializer.Serialize(events));
        Assert.DoesNotContain("5511000000000", JsonSerializer.Serialize(events));
    }

    [Fact]
    public void OtherWebhookObjectsAreRejected()
    {
        Assert.Throws<JsonException>(() => WhatsAppWebhookEvent.Parse("""{"object":"page"}"""u8.ToArray()));
    }

    [Theory]
    [InlineData("v25.0")]
    [InlineData("v24.0")]
    public void GraphVersionCanBePinned(string version)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Meta:GraphApiVersion"] = version }).Build();
        Assert.Equal(version, MetaGraph.GetVersion(configuration));
    }

    [Fact]
    public void EncryptedTokenCannotBeOpenedByAnotherTenant()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Meta:WhatsApp:EncryptionKey"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
        }).Build();
        var secrets = new WhatsAppSecrets(configuration);
        var tenant = Guid.NewGuid();
        var token = secrets.Protect(tenant, "test-token");
        Assert.Equal("test-token", secrets.Unprotect(tenant, token));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => secrets.Unprotect(Guid.NewGuid(), token));
    }
}
