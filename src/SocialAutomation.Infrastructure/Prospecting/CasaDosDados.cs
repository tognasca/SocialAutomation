using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;

namespace SocialAutomation.Infrastructure.Prospecting;

public sealed class CasaDosDados(HttpClient client)
{
    public const string Source = "Casa dos Dados";

    public async Task<SearchResult> Search(CampaignRun campaign, string key, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.casadosdados.com.br/v5/cnpj/pesquisa");
        request.Headers.Add("api-key", key);
        var filters = new Dictionary<string, object>
        {
            ["uf"] = new[] { campaign.State.ToLowerInvariant() },
            ["codigo_atividade_principal"] = new[] { campaign.Cnae },
            ["situacao_cadastral"] = new[] { "ATIVA" },
            ["limite"] = campaign.DailyLimit,
            ["pagina"] = campaign.Page
        };
        if (campaign.City.Length > 0) filters["municipio"] = new[] { campaign.City.ToLowerInvariant() };
        if (campaign.Headquarters) filters["matriz_filial"] = "MATRIZ";
        request.Content = JsonContent.Create(filters);
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"O provedor retornou HTTP {(int)response.StatusCode}.", null, response.StatusCode);

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var items = json.RootElement.GetProperty("cnpjs");
        var companies = new List<DiscoveredCompany>();
        foreach (var item in items.EnumerateArray().Take(campaign.DailyLimit))
        {
            var cnpj = Read(item, "cnpj");
            var name = Read(item, "razao_social");
            if (!item.TryGetProperty("endereco", out var address) || !item.TryGetProperty("situacao_cadastral", out var registration))
                continue;
            var state = Read(address, "uf").ToUpperInvariant();
            var city = Read(address, "municipio");
            var status = Read(registration, "situacao_cadastral");
            if (cnpj.Length != 14 || !cnpj.All(char.IsAsciiDigit) || name.Length is < 1 or > 255 ||
                state != campaign.State || city.Length is < 1 or > 120 ||
                (campaign.City.Length > 0 && CultureInfo.InvariantCulture.CompareInfo.Compare(city, campaign.City,
                    CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) != 0) ||
                !status.Equals("ATIVA", StringComparison.OrdinalIgnoreCase) ||
                (campaign.Headquarters && !Read(item, "matriz_filial").Equals("MATRIZ", StringComparison.OrdinalIgnoreCase)))
                continue;
            companies.Add(new(cnpj, name, city, state));
        }
        return new(companies, items.GetArrayLength(), json.RootElement.GetProperty("total").GetInt64());
    }

    private static string Read(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()?.Trim().Replace("\0", "") ?? "" : "";
}

public sealed record DiscoveredCompany(string Cnpj, string Name, string City, string State);
public sealed record SearchResult(IReadOnlyList<DiscoveredCompany> Companies, int Found, long Total);
public sealed record CampaignRun(Guid Id, Guid TenantId, string State, string City, string Cnae,
    bool Headquarters, int DailyLimit, int Page, Guid RunId, string ProtectedKey);
