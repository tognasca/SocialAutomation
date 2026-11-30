using System.Net.Mail;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.VisualBasic.FileIO;
using SocialAutomation.Api.Filters;
using SocialAutomation.Application.Common.Interfaces;
using SocialAutomation.Domain.Interfaces.Repositories;
using SocialAutomation.Domain.Models;

namespace SocialAutomation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/leads/import")]
[RequirePermission("leads.create")]
public sealed class LeadImportController(ILeadRepository leads, ITenantContext tenant) : ControllerBase
{
    private const int MaxBytes = 512 * 1024;
    private const int MaxRows = 500;
    private const string Header = "nome;email;telefone;empresa";
    private static readonly string[] Columns = Header.Split(';');

    [HttpGet("template")]
    public IActionResult Template() => File(Encoding.UTF8.GetBytes(Header + "\r\n"),
        "text/csv; charset=utf-8", "modelo-leads.csv");

    [HttpPost]
    [RequestSizeLimit(MaxBytes + 65536)]
    public async Task<IActionResult> Import(IFormFile file, [FromForm] string origin,
        [FromForm] string legalBasis, CancellationToken ct)
    {
        if (tenant.TenantId == Guid.Empty || tenant.UserId == Guid.Empty)
            return Forbid();

        origin = origin.Trim();
        if (file.Length is <= 0 or > MaxBytes || origin.Length is < 3 or > 255 ||
            legalBasis is not ("consentimento" or "legitimo_interesse" or "contrato"))
            return BadRequest(new { error = "Informe um CSV de até 512 KB, a origem e a base legal declarada." });

        try
        {
            await using var stream = file.OpenReadStream();
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
            var csv = await reader.ReadToEndAsync(ct);
            using var parser = new TextFieldParser(new StringReader(csv));
            parser.SetDelimiters(";");
            var header = parser.ReadFields();
            if (header is null || !header.SequenceEqual(Columns, StringComparer.OrdinalIgnoreCase))
                return BadRequest(new { error = "Use o cabeçalho nome;email;telefone;empresa do modelo de importação." });

            var contacts = new List<LeadImportContact>();
            while (!parser.EndOfData)
            {
                ct.ThrowIfCancellationRequested();
                var line = parser.LineNumber;
                var fields = parser.ReadFields();
                if (fields is null) continue;
                if (contacts.Count == MaxRows)
                    return BadRequest(new { error = "O CSV pode conter até 500 contatos." });
                if (fields.Length != Columns.Length || !TryReadContact(fields, out var contact))
                    return BadRequest(new { error = $"Revise a linha {line}: informe o nome e um e-mail ou telefone válido." });
                contacts.Add(contact);
            }

            if (contacts.Count == 0)
                return BadRequest(new { error = "Inclua pelo menos um contato." });

            var result = await leads.ImportAsync(tenant.TenantId, tenant.UserId, origin, legalBasis, contacts, ct);
            return Ok(new { success = true, data = result });
        }
        catch (MalformedLineException ex)
        {
            return BadRequest(new { error = $"CSV inválido na linha {ex.LineNumber}." });
        }
        catch (DecoderFallbackException)
        {
            return BadRequest(new { error = "Salve o CSV com codificação UTF-8." });
        }
    }

    private static bool TryReadContact(string[] fields, out LeadImportContact contact)
    {
        var name = fields[0];
        var email = fields[1].ToLowerInvariant();
        var rawPhone = fields[2];
        var phone = new string(rawPhone.Where(char.IsAsciiDigit).ToArray());
        var company = fields[3];
        contact = new LeadImportContact(name, email.Length > 0 ? email : null,
            phone.Length > 0 ? phone : null, company.Length > 0 ? company : null);

        return name.Length is > 0 and <= 255 && company.Length <= 255 &&
            fields.All(field => !field.Contains('\0')) &&
            (email.Length == 0 || (email.Length <= 255 && MailAddress.TryCreate(email, out var address) && address.Address == email)) &&
            (rawPhone.Length == 0 || (phone.Length is >= 8 and <= 15 &&
                rawPhone.All(c => char.IsAsciiDigit(c) || "+ ()-.".Contains(c)))) &&
            (email.Length > 0 || phone.Length > 0);
    }
}
