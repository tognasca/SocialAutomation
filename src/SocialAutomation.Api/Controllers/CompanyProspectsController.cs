using System.ComponentModel.DataAnnotations;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualBasic.FileIO;
using SocialAutomation.Api.Filters;
using SocialAutomation.Application.Common.Interfaces;
using SocialAutomation.Domain.Interfaces.Repositories;
using SocialAutomation.Domain.Models;
using SocialAutomation.Infrastructure.Database;

namespace SocialAutomation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/prospecting/companies")]
public sealed class CompanyProspectsController(DbConnectionFactory database, ITenantContext tenant, ILeadRepository leads)
    : ControllerBase
{
    private const int MaximumBytes = 5 * 1024 * 1024;
    private const int PageSize = 25;
    private const string Header = "cnpj;empresa;uf;cidade;bairro;cep;cnae;atividade;situacao;matriz;telefone;email";
    private const string Projection = """
        cnpj, name, state, city, district, postal_code AS PostalCode, cnae, activity, status,
        headquarters, phone, email, origin
        """;

    [HttpGet]
    [RequirePermission("leads.read")]
    public async Task<IActionResult> Search([FromQuery] SearchFilters filters, CancellationToken ct)
    {
        if (tenant.TenantId == Guid.Empty) return Forbid();
        using var connection = database.CreateConnection();

        const string where = """
            FROM company_prospects
            WHERE tenant_id = @TenantId
              AND (@State = '' OR state = @State)
              AND (@City = '' OR lower(city) = lower(@City))
              AND (@District = '' OR lower(district) = lower(@District))
              AND (@PostalCode = '' OR starts_with(postal_code, @PostalCode))
              AND (@Cnae = '' OR starts_with(cnae, @Cnae))
              AND (@Status = '' OR lower(status) = lower(@Status))
              AND (NOT @Headquarters OR headquarters)
              AND (@Term = '' OR strpos(lower(name), lower(@Term)) > 0 OR strpos(lower(activity), lower(@Term)) > 0)
            """;
        var parameters = new
        {
            tenant.TenantId, State = filters.State?.Trim().ToUpperInvariant() ?? "",
            City = filters.City?.Trim() ?? "", District = filters.District?.Trim() ?? "",
            PostalCode = filters.PostalCode?.Trim() ?? "", Cnae = filters.Cnae?.Trim() ?? "",
            Status = filters.Status?.Trim() ?? "", filters.Headquarters, Term = filters.Term?.Trim() ?? "",
            Offset = (filters.Page - 1) * PageSize, PageSize
        };
        using var result = await connection.QueryMultipleAsync(new CommandDefinition(
            $"SELECT count(*) {where}; SELECT {Projection} {where} ORDER BY name, cnpj LIMIT @PageSize OFFSET @Offset",
            parameters, cancellationToken: ct));
        var total = await result.ReadSingleAsync<long>();
        var items = (await result.ReadAsync<Company>()).AsList();
        return Ok(new { data = new { items, total, pageSize = PageSize } });
    }

    [HttpGet("template")]
    [RequirePermission("leads.create")]
    public IActionResult Template() => File(Encoding.UTF8.GetBytes(Header + "\r\n"), "text/csv", "modelo-prospeccao.csv");

    [HttpPost("directory")]
    [RequirePermission("leads.create")]
    [RequestSizeLimit(MaximumBytes + 65536)]
    public async Task<IActionResult> LoadDirectory(IFormFile file, [FromForm, StringLength(255, MinimumLength = 3)] string origin,
        CancellationToken ct)
    {
        if (tenant.TenantId == Guid.Empty) return Forbid();
        origin = origin.Trim();
        if (file.Length is <= 0 or > MaximumBytes || origin.Length < 3 || origin.Contains(char.MinValue))
            return BadRequest(new { error = "Informe a fonte autorizada e selecione um CSV de até 5 MB." });

        var entries = new Dictionary<string, Company>(StringComparer.Ordinal);
        try
        {
            await using var stream = file.OpenReadStream();
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true));
            using var parser = new TextFieldParser(new StringReader(await reader.ReadToEndAsync(ct)));
            parser.SetDelimiters(";");
            if (parser.ReadFields()?.SequenceEqual(Header.Split(';'), StringComparer.OrdinalIgnoreCase) != true)
                return BadRequest(new { error = "Use as colunas do modelo de prospecção." });

            var rowCount = 0;
            while (!parser.EndOfData)
            {
                ct.ThrowIfCancellationRequested();
                var line = parser.LineNumber;
                var fields = parser.ReadFields();
                if (++rowCount > 10000)
                    return BadRequest(new { error = "Importe até 10.000 empresas por arquivo." });
                if (fields is null || ReadCompany(fields, origin) is not Company company)
                    return BadRequest(new { error = $"Dados empresariais inválidos na linha {line}." });
                entries[company.Cnpj] = company;
            }
        }
        catch (MalformedLineException ex)
        {
            return BadRequest(new { error = $"CSV inválido na linha {ex.LineNumber}." });
        }
        catch (DecoderFallbackException)
        {
            return BadRequest(new { error = "Salve o arquivo como CSV UTF-8." });
        }

        if (entries.Count == 0) return BadRequest(new { error = "O arquivo está vazio." });

        using var connection = database.CreateConnection();
        var count = await connection.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO company_prospects (tenant_id, cnpj, name, state, city, district, postal_code, cnae, activity,
                status, headquarters, phone, email, origin)
            SELECT @TenantId, x."Cnpj", x."Name", x."State", x."City", x."District", x."PostalCode", x."Cnae",
                   x."Activity", x."Status", x."Headquarters", x."Phone", x."Email", x."Origin"
            FROM jsonb_to_recordset(CAST(@Entries AS jsonb)) AS x (
                "Cnpj" text, "Name" text, "State" text, "City" text, "District" text, "PostalCode" text, "Cnae" text,
                "Activity" text, "Status" text, "Headquarters" boolean, "Phone" text, "Email" text, "Origin" text)
            ORDER BY x."Cnpj"
            ON CONFLICT (tenant_id, cnpj) DO UPDATE SET name = excluded.name, state = excluded.state,
                city = excluded.city, district = excluded.district, postal_code = excluded.postal_code,
                cnae = excluded.cnae, activity = excluded.activity, status = excluded.status,
                headquarters = excluded.headquarters, phone = excluded.phone, email = excluded.email,
                origin = excluded.origin, updated_at = now()
            """, new { tenant.TenantId, Entries = JsonSerializer.Serialize(entries.Values) }, cancellationToken: ct));
        return Ok(new { data = new { count } });
    }

    [HttpPost("export")]
    [RequirePermission("leads.read")]
    public async Task<IActionResult> Export([FromBody] Selection request, CancellationToken ct)
    {
        if (tenant.TenantId == Guid.Empty) return Forbid();
        if (!ValidSelection(request.Cnpjs)) return BadRequest(new { error = "Selecione até 500 empresas." });
        var entries = await ReadSelection(request.Cnpjs, ct);
        var csv = new StringBuilder(Header + "\r\n");
        foreach (var item in entries)
        {
            string?[] cells = [item.Cnpj, item.Name, item.State, item.City, item.District, item.PostalCode,
                item.Cnae, item.Activity, item.Status, item.Headquarters ? "sim" : "nao", item.Phone, item.Email];
            csv.AppendJoin(';', cells.Select(CsvCell)).Append("\r\n");
        }
        return File(Encoding.UTF8.GetBytes("\uFEFF" + csv), "text/csv; charset=utf-8", "empresas-selecionadas.csv");
    }

    [HttpPost("leads")]
    [RequirePermission("leads.create")]
    public async Task<IActionResult> SaveLeads([FromBody] LeadSelection request, CancellationToken ct)
    {
        if (tenant.TenantId == Guid.Empty || tenant.UserId == Guid.Empty) return Forbid();
        if (!ValidSelection(request.Cnpjs) ||
            request.LegalBasis is not ("consentimento" or "legitimo_interesse" or "contrato"))
            return BadRequest(new { error = "Selecione até 500 empresas e informe a base legal aplicável." });

        var companies = await ReadSelection(request.Cnpjs, ct);
        var contacts = companies.Where(company => company.Email is not null || company.Phone is not null)
            .Select(company => new LeadImportContact(company.Name, company.Email, company.Phone, company.Name,
                company.Origin, company.Cnpj)).ToArray();
        var result = await leads.ImportAsync(tenant.TenantId, tenant.UserId, "Prospecção B2B", request.LegalBasis, contacts, ct);
        return Ok(new { data = new { result.Imported, result.Duplicates, skipped = request.Cnpjs.Distinct().Count() - contacts.Length } });
    }

    private async Task<IReadOnlyList<Company>> ReadSelection(string[] cnpjs, CancellationToken ct)
    {
        using var connection = database.CreateConnection();
        return (await connection.QueryAsync<Company>(new CommandDefinition(
            $"SELECT {Projection} FROM company_prospects WHERE tenant_id = @TenantId AND cnpj = ANY(@Cnpjs) ORDER BY name, cnpj",
            new { tenant.TenantId, Cnpjs = cnpjs }, cancellationToken: ct))).AsList();
    }

    private static bool ValidSelection(string[] cnpjs) =>
        cnpjs.Length is >= 1 and <= 500 && cnpjs.All(value => value is { Length: 14 } && value.All(char.IsAsciiDigit));

    private static string CsvCell(string? cell)
    {
        var value = cell ?? "";
        if (value.Length > 0 && "=+-@\t\r\n".Contains(value[0])) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static Company? ReadCompany(string[] fields, string origin)
    {
        if (fields.Length != 12 || fields.Any(field => field.Length > 255 || field.Contains(char.MinValue))) return null;

        var cnpj = Compact(fields[0]);
        var state = fields[2].ToUpperInvariant();
        var postal = Compact(fields[5]);
        var cnae = Compact(fields[6]);
        var headquarters = fields[9].ToLowerInvariant();
        var phone = Compact(fields[10]);
        var email = fields[11].ToLowerInvariant();

        if (cnpj.Length != 14 || !cnpj.All(char.IsAsciiDigit) ||
            state.Length != 2 || !state.All(char.IsAsciiLetter) ||
            fields[1].Length == 0 || fields[3].Length is < 1 or > 120 || fields[4].Length > 120 ||
            (postal.Length != 0 && (postal.Length != 8 || !postal.All(char.IsAsciiDigit))) ||
            cnae.Length != 7 || !cnae.All(char.IsAsciiDigit) || fields[7].Length == 0 ||
            fields[8].Length is < 1 or > 40 || headquarters is not ("sim" or "nao" or "não") ||
            (phone.Length != 0 && (phone.Length is < 8 or > 15 || !phone.All(char.IsAsciiDigit))) ||
            (email.Length != 0 && (!MailAddress.TryCreate(email, out var address) || address.Address != email)))
            return null;

        return new Company(cnpj, fields[1], state, fields[3], EmptyToNull(fields[4]), EmptyToNull(postal),
            cnae, fields[7], fields[8], headquarters == "sim", EmptyToNull(phone), EmptyToNull(email), origin);
    }

    private static string Compact(string value) => Regex.Replace(value, @"[ .()+/-]", "");
    private static string? EmptyToNull(string value) => value.Length == 0 ? null : value;

    public sealed class SearchFilters
    {
        [StringLength(2)] public string? State { get; init; }
        [StringLength(120)] public string? City { get; init; }
        [StringLength(120)] public string? District { get; init; }
        [RegularExpression(@"^[0-9]{1,8}$")] public string? PostalCode { get; init; }
        [RegularExpression(@"^[0-9]{1,7}$")] public string? Cnae { get; init; }
        [StringLength(40)] public string? Status { get; init; }
        [StringLength(120)] public string? Term { get; init; }
        public bool Headquarters { get; init; }
        [Range(1, 100000)] public int Page { get; init; } = 1;
    }

    public sealed record Selection(string[] Cnpjs);
    public sealed record LeadSelection(string[] Cnpjs, string LegalBasis);
    private sealed record Company(string Cnpj, string Name, string State, string City, string? District, string? PostalCode,
        string Cnae, string Activity, string Status, bool Headquarters, string? Phone, string? Email, string Origin);
}
