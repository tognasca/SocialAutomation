using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Configuration;

namespace SocialAutomation.Infrastructure.Meta;

public sealed class MetaGraph(HttpClient http, IConfiguration configuration)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static string GetVersion(IConfiguration configuration)
    {
        var version = configuration["Meta:GraphApiVersion"];
        if (string.IsNullOrWhiteSpace(version))
            return "v24.0";

        return Regex.IsMatch(version, @"\Av[1-9][0-9]{0,2}\.0\z")
            ? version : throw new InvalidOperationException("Meta:GraphApiVersion inválida.");
    }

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

public sealed class MetaGraphException(int statusCode) : Exception($"Meta HTTP {statusCode}")
{
    public int StatusCode { get; } = statusCode;
}
