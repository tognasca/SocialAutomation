using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SocialAutomation.Infrastructure.Meta;

public sealed record WhatsAppWebhookEvent(string WabaId, string PhoneId, string Key, string Kind,
    string? Category, bool? Billable)
{
    public static IReadOnlyList<WhatsAppWebhookEvent> Parse(ReadOnlyMemory<byte> payload)
    {
        using var document = JsonDocument.Parse(payload);
        var root = document.RootElement;
        if (ReadString(root, "object") != "whatsapp_business_account")
            throw new JsonException("Objeto WhatsApp inválido.");

        var events = new List<WhatsAppWebhookEvent>();
        foreach (var entry in Array(root, "entry"))
        {
            var waba = ReadString(entry, "id");
            if (!MetaGraph.IsAssetId(waba))
                continue;

            foreach (var change in Array(entry, "changes"))
            {
                if (ReadString(change, "field") != "messages")
                    continue;

                var value = Property(change, "value");
                var phone = ReadString(Property(value, "metadata"), "phone_number_id");
                if (!MetaGraph.IsAssetId(phone))
                    continue;

                foreach (var message in Array(value, "messages"))
                {
                    var id = ReadString(message, "id");
                    if (!string.IsNullOrEmpty(id))
                        events.Add(new(waba!, phone!, Hash("inbound", id), "inbound", null, null));
                }

                foreach (var status in Array(value, "statuses"))
                {
                    var id = ReadString(status, "id");
                    var kind = ReadString(status, "status");
                    if (string.IsNullOrEmpty(id) || kind is not ("sent" or "delivered" or "read" or "failed" or "deleted"))
                        continue;

                    var pricing = Property(status, "pricing");
                    var billable = kind == "delivered" ? Property(pricing, "billable").ValueKind switch
                    {
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        _ => (bool?)null
                    } : null;
                    var category = kind == "delivered" ? ReadString(pricing, "category") : null;
                    events.Add(new(waba!, phone!, Hash(kind, id), kind, category, billable));
                }
            }
        }

        return events;
    }

    public sealed record Incoming(string WabaId, string PhoneId, string Key, string Contact, string Text, DateTimeOffset ReceivedAt);

    public static IReadOnlyList<Incoming> ParseIncoming(ReadOnlyMemory<byte> payload, DateTimeOffset now)
    {
        using var document = JsonDocument.Parse(payload);
        var incoming = new List<Incoming>();
        foreach (var entry in Array(document.RootElement, "entry"))
        foreach (var change in Array(entry, "changes"))
        {
            if (ReadString(change, "field") != "messages")
                continue;
            var value = Property(change, "value");
            var waba = ReadString(entry, "id");
            var phone = ReadString(Property(value, "metadata"), "phone_number_id");
            if (!MetaGraph.IsAssetId(waba) || !MetaGraph.IsAssetId(phone))
                continue;

            foreach (var message in Array(value, "messages"))
            {
                var id = ReadString(message, "id");
                var contact = ReadString(message, "from");
                var body = DescribeIncoming(message);
                if (string.IsNullOrEmpty(id) || contact is not { Length: >= 6 and <= 15 } ||
                    !contact.All(char.IsAsciiDigit) || string.IsNullOrWhiteSpace(body) || body.Length > 4096 ||
                    !long.TryParse(ReadString(message, "timestamp"), out var unix) ||
                    unix <= now.AddDays(-30).ToUnixTimeSeconds() || unix > now.AddMinutes(5).ToUnixTimeSeconds())
                    continue;
                incoming.Add(new(waba!, phone!, Hash("inbound", id), contact, body,
                    DateTimeOffset.FromUnixTimeSeconds(unix)));
            }
        }
        return incoming;
    }

    private static string? DescribeIncoming(JsonElement message)
    {
        var type = ReadString(message, "type");
        var text = ReadString(Property(message, "text"), "body");
        if (type is null or "text")
            return text;

        return type switch
        {
            "image" => DescribeMedia("Imagem", Property(message, type)),
            "video" => DescribeMedia("Vídeo", Property(message, type)),
            "document" => DescribeMedia("Documento", Property(message, type)),
            "audio" => "[Áudio]",
            "sticker" => "[Figurinha]",
            "location" => "[Localização]",
            "contacts" => "[Contato compartilhado]",
            "interactive" or "button" => "[Resposta interativa]",
            _ => "[Mensagem de formato não reconhecido]"
        };
    }

    private static string DescribeMedia(string label, JsonElement media)
    {
        var caption = ReadString(media, "caption");
        return string.IsNullOrWhiteSpace(caption) ? $"[{label}]" : $"[{label}] {caption}";
    }

    private static string Hash(string kind, string id) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{kind}:{id}")));

    private static JsonElement Property(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) ? value : default;

    private static string? ReadString(JsonElement element, string key)
    {
        var value = Property(element, key);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static IEnumerable<JsonElement> Array(JsonElement element, string key)
    {
        var value = Property(element, key);
        if (value.ValueKind != JsonValueKind.Array)
            yield break;

        foreach (var item in value.EnumerateArray())
            yield return item;
    }
}
