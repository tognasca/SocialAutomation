using Dapper;
using Npgsql;
using SocialAutomation.Domain.Models;

namespace SocialAutomation.Infrastructure.Database.Repositories;

public partial class LeadRepository
{
    public async Task<LeadImportResult> ImportAsync(Guid tenantId, Guid userId, string origin, string legalBasis,
        IReadOnlyList<LeadImportContact> contacts, CancellationToken ct)
    {
        await using var connection = (NpgsqlConnection)_connectionFactory.CreateConnection();
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync(new CommandDefinition(
            "SELECT pg_advisory_xact_lock(hashtextextended('lead-import:' || CAST(@tenantId AS text), 0))",
            new { tenantId }, transaction, cancellationToken: ct));

        const string insert = """
            WITH imported AS (
                INSERT INTO leads (tenant_id, name, email, phone, company, source)
                SELECT @tenantId, @Name, @Email, @Phone, @Company, CASE WHEN @Cnpj IS NULL THEN 'CSV' ELSE 'Prospecção B2B' END
                WHERE NOT EXISTS (
                    SELECT 1 FROM leads WHERE tenant_id = @tenantId AND (
                        (@Email IS NOT NULL AND email IS NOT NULL AND lower(btrim(email)) = @Email) OR
                        (@Phone IS NOT NULL AND phone IS NOT NULL AND regexp_replace(phone, '[^0-9]', '', 'g') = @Phone)
                    )
                )
                AND NOT EXISTS (
                    SELECT 1 FROM lead_activities
                    WHERE tenant_id = @tenantId AND type = 'lead_imported' AND metadata->>'cnpj' = @Cnpj
                )
                RETURNING id
            )
            INSERT INTO lead_activities (tenant_id, lead_id, user_id, type, title, description, metadata)
            SELECT @tenantId, id, @userId, 'lead_imported', 'Lead importado', @origin,
                jsonb_strip_nulls(jsonb_build_object('declaredLegalBasis', CAST(@legalBasis AS text), 'cnpj', CAST(@Cnpj AS text)))
            FROM imported
            """;
        var imported = 0;
        foreach (var contact in contacts)
        {
            imported += await connection.ExecuteAsync(new CommandDefinition(insert,
                new { tenantId, userId, Origin = contact.Origin ?? origin, legalBasis, contact.Name, contact.Email, contact.Phone, contact.Company, contact.Cnpj },
                transaction, cancellationToken: ct));
        }

        await transaction.CommitAsync(ct);
        return new LeadImportResult(imported, contacts.Count - imported);
    }
}
