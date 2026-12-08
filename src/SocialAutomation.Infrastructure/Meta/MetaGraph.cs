using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;

namespace SocialAutomation.Infrastructure.Meta;

public sealed class MetaGraph(HttpClient http, IConfiguration configuration)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    // Graph API lifecycle from the Meta version schedule. A null date means Meta has not published one.
    private static readonly IReadOnlyDictionary<string, DateOnly?> SupportedVersions =
        new Dictionary<string, DateOnly?>(StringComparer.Ordinal)
        {
            ["v21.0"] = new(2027, 1, 21),
            ["v22.0"] = new(2027, 5, 20),
            ["v23.0"] = new(2027, 10, 8),
            ["v24.0"] = new(2028, 2, 18),
            ["v25.0"] = new(2028, 7, 29),
            ["v26.0"] = null
        };

    public static GraphVersionInfo GetVersionInfo(IConfiguration configuration, bool instagram, DateOnly today)
    {
        var productKey = instagram ? "Instagram:GraphApiVersion" : "Meta:WhatsApp:GraphApiVersion";
        var productVersion = configuration[productKey];
        var sharedVersion = configuration["Meta:GraphApiVersion"];
        var version = !string.IsNullOrWhiteSpace(productVersion) ? productVersion
            : !string.IsNullOrWhiteSpace(sharedVersion) ? sharedVersion : "v24.0";

        if (!SupportedVersions.TryGetValue(version, out var expiration) || expiration <= today)
            throw new InvalidOperationException($"Versão da Graph API sem suporte no catálogo local. Revise {productKey} e Meta:GraphApiVersion.");

        return new(version, expiration, expiration is { } end && end.DayNumber - today.DayNumber <= 90);
    }

    public static string GetVersion(IConfiguration configuration, bool instagram = false) =>
        GetVersionInfo(configuration, instagram, DateOnly.FromDateTime(DateTime.UtcNow)).Version;

    public static bool IsAssetId(string? id) =>
        id is { Length: >= 1 and <= 32 } && id.All(char.IsAsciiDigit);

    public async Task<JsonElement> SendAsync(HttpMethod method, string resource,
        string? token, CancellationToken ct, object? body = null)
    {
        using var request = new HttpRequestMessage(method, $"https://graph.facebook.com/{GetVersion(configuration)}/{resource}");
        if (token is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
            request.Content = JsonContent.Create(body, options: JsonOptions);

        try
        {
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                throw new MetaGraphException((int)response.StatusCode);

            return await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken: ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new MetaGraphException(504);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException)
        {
            throw new MetaGraphException(502);
        }
    }
}

public sealed record GraphVersionInfo(string Version, DateOnly? ExpiresOn, bool ExpiresSoon);

public sealed class MetaGraphException(int statusCode) : Exception($"Meta HTTP {statusCode}")
{
    public int StatusCode { get; } = statusCode;
}
