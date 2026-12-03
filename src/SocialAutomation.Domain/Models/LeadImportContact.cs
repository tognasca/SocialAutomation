namespace SocialAutomation.Domain.Models;

public sealed record LeadImportContact(string Name, string? Email, string? Phone, string? Company, string? Origin = null, string? Cnpj = null);

public sealed record LeadImportResult(int Imported, int Duplicates);
