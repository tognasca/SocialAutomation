using Dapper;
using Microsoft.Extensions.Configuration;
using SocialAutomation.Infrastructure.Database;

namespace SocialAutomation.Infrastructure.Meta;

public sealed class WhatsAppTokenHealth(DbConnectionFactory database, IConfiguration configuration,
    WhatsAppSecrets secrets, MetaGraph graph)
{
    public bool IsConfigured => secrets.IsConfigured &&
        MetaGraph.IsAssetId(configuration["Meta:WhatsApp:AppId"]) &&
        !string.IsNullOrWhiteSpace(configuration["Meta:WhatsApp:AppSecret"]);

    public async Task<TokenStatus> InspectAsync(string token, CancellationToken ct)
    {
        var appId = configuration["Meta:WhatsApp:AppId"];
        var secret = configuration["Meta:WhatsApp:AppSecret"];
        var response = await graph.SendAsync(HttpMethod.Get,
            $"debug_token?input_token={Uri.EscapeDataString(token)}", $"{appId}|{secret}", ct);
        var data = response.GetProperty("data");
        if (!data.GetProperty("is_valid").GetBoolean())
            return new TokenStatus(false, [], null);

        var scopes = data.TryGetProperty("scopes", out var value)
            ? value.EnumerateArray().Select(scope => scope.GetString()!).ToArray() : [];
        var valid = data.GetProperty("app_id").GetString() == appId &&
            scopes.Contains("whatsapp_business_management") && scopes.Contains("whatsapp_business_messaging");
        var expirations = new[] { "expires_at", "data_access_expires_at" }
            .Select(key => data.TryGetProperty(key, out var expiry) && expiry.GetInt64() > 0
                ? DateTimeOffset.FromUnixTimeSeconds(expiry.GetInt64()) : (DateTimeOffset?)null)
            .Where(expiry => expiry.HasValue);
        return new TokenStatus(valid, scopes, expirations.Min());
    }

    public async Task<TokenStatus?> CheckAsync(Guid tenantId, string phoneId, CancellationToken ct)
    {
        using var db = database.CreateConnection();
        var encrypted = await db.QuerySingleOrDefaultAsync<string>(new CommandDefinition("""
            SELECT encrypted_token FROM meta_whatsapp_accounts WHERE tenant_id = @tenantId AND phone_id = @phoneId
            """, new { tenantId, phoneId }, cancellationToken: ct));
        if (encrypted is null)
            return null;

        var result = await InspectAsync(secrets.Unprotect(tenantId, encrypted), ct);
        var updated = await db.ExecuteAsync(new CommandDefinition("""
            UPDATE meta_whatsapp_accounts SET token_valid = @Valid, token_checked_at = now(),
                expires_at = COALESCE(@ExpiresAt, expires_at), scopes = @Scopes
            WHERE tenant_id = @tenantId AND phone_id = @phoneId AND encrypted_token = @encrypted
            """, new { tenantId, phoneId, encrypted, result.Valid, result.Scopes, result.ExpiresAt }, cancellationToken: ct));
        return updated == 1 ? result : null;
    }

    public async Task<IReadOnlyList<DueAccount>> ListDueAsync(CancellationToken ct)
    {
        using var db = database.CreateConnection();
        var accounts = await db.QueryAsync<DueAccount>(new CommandDefinition("""
            SELECT tenant_id AS TenantId, phone_id AS PhoneId FROM meta_whatsapp_accounts
            WHERE token_valid IS DISTINCT FROM false
              AND (token_checked_at IS NULL OR token_checked_at <= now() - interval '1 day')
            ORDER BY token_checked_at NULLS FIRST, phone_id LIMIT 100
            """, cancellationToken: ct));
        return accounts.AsList();
    }

    public sealed record TokenStatus(bool Valid, string[] Scopes, DateTimeOffset? ExpiresAt);
    public sealed record DueAccount(Guid TenantId, string PhoneId);
}
