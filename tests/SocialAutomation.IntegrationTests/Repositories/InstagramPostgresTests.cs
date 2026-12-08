using SocialAutomation.Infrastructure.Prospecting;
using SocialAutomation.Infrastructure.Meta;
using Dapper;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using SocialAutomation.Api.Controllers;
using SocialAutomation.Application.Common.Interfaces;
using SocialAutomation.Domain.Models;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using SocialAutomation.Domain.Entities;
using SocialAutomation.Domain.Enums;
using SocialAutomation.Infrastructure.Database;
using SocialAutomation.Infrastructure.Database.Repositories;

namespace SocialAutomation.IntegrationTests.Repositories;

public sealed class InstagramPostgresTests
{
    private static async Task VerifyWhatsAppWebhookAsync(DbConnectionFactory factory, IConfiguration settings,
        Guid tenantId, Guid alternateTenant)
    {
        using var db = factory.CreateConnection();
        var secrets = new WhatsAppSecrets(settings);
        await db.ExecuteAsync("""
            INSERT INTO meta_whatsapp_business_accounts(waba_id, tenant_id) VALUES ('123', @tenantId);
            INSERT INTO meta_whatsapp_accounts(phone_id, tenant_id, waba_id, encrypted_token, scopes)
            VALUES ('234', @tenantId, '123', @token, ARRAY[]::text[]);
            """, new { tenantId, token = secrets.Protect(tenantId, "test-access-token") });
        await Assert.ThrowsAsync<PostgresException>(() => db.ExecuteAsync("""
            INSERT INTO meta_whatsapp_accounts(phone_id, tenant_id, waba_id, encrypted_token, scopes)
            VALUES ('345', @alternateTenant, '123', 'fixture', ARRAY[]::text[]);
            """, new { alternateTenant }));

        const string payload = """
            {"object":"whatsapp_business_account","entry":[{"id":"123","changes":[{
            "field":"messages","value":{"metadata":{"phone_number_id":"234"},"statuses":[
            {"id":"wamid.2","status":"delivered","pricing":{"billable":true,"category":"utility"}}]}}]}]}
            """;
        async Task<IActionResult> Receive(string body, bool valid)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            var digest = System.Security.Cryptography.HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(valid ? "webhook-test" : "wrong"), bytes);
            var http = new DefaultHttpContext();
            http.Request.Body = new MemoryStream(bytes);
            http.Request.Headers["X-Hub-Signature-256"] = $"sha256={Convert.ToHexString(digest)}";
            return await new WhatsAppWebhookController(settings, factory, secrets)
            {
                ControllerContext = new ControllerContext { HttpContext = http }
            }.Receive(default);
        }

        Assert.IsType<UnauthorizedResult>(await Receive(payload, false));
        Assert.IsType<OkResult>(await Receive(payload.Replace("123", "777"), true));
        Assert.Equal(0, await db.ExecuteScalarAsync<int>("SELECT count(*) FROM meta_whatsapp_events"));
        var deliveries = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Receive(payload, true)));
        Assert.All(deliveries, response => Assert.IsType<OkResult>(response));
        Assert.Equal(1, await db.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM meta_whatsapp_events WHERE tenant_id = @tenantId AND billable", new { tenantId }));

        using var ratesHttp = new HttpClient();
        var ratesGraph = new MetaGraph(ratesHttp, settings);
        var rateAdmin = new MetaController(settings, new ImportTenant(tenantId, Guid.NewGuid()), factory, ratesGraph,
            secrets, new WhatsAppTokenHealth(factory, settings, secrets, ratesGraph));
        Assert.IsType<NoContentResult>(await rateAdmin.SetRate("utility", new("BRL", 0.10m), default));
        await db.ExecuteAsync("""
            INSERT INTO meta_whatsapp_events(tenant_id, phone_id, event_key, kind, pricing_category, billable)
            VALUES (@tenantId, '234', 'after-rate', 'delivered', 'utility', true)
            """, new { tenantId });
        Assert.IsType<NoContentResult>(await rateAdmin.SetRate("utility", new("BRL", 0.20m), default));
        var ratesResult = Assert.IsType<OkObjectResult>(await rateAdmin.Diagnose(default));
        var rates = System.Text.Json.JsonSerializer.SerializeToElement(ratesResult.Value).GetProperty("usage").EnumerateArray().ToArray();
        Assert.Single(rates, item => item.GetProperty("estimatedCost").ValueKind == System.Text.Json.JsonValueKind.Null);
        Assert.Single(rates, item => item.GetProperty("estimatedCost").ValueKind == System.Text.Json.JsonValueKind.Number &&
            item.GetProperty("estimatedCost").GetDecimal() == 0.10m);

        var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var messagePayload = """
            {"object":"whatsapp_business_account","entry":[{"id":"123","changes":[{
            "field":"messages","value":{"metadata":{"phone_number_id":"234"},"messages":[
            {"id":"wamid.inbox","from":"5511999990000","timestamp":"__TIME__","text":{"body":"Olá, quero uma demonstração"}}]}}]}]}
            """.Replace("__TIME__", time.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal);
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Receive(messagePayload, true)));
        var id = await db.QuerySingleAsync<Guid>("SELECT id FROM meta_whatsapp_conversations");
        var ciphertext = await db.QuerySingleAsync<string>("SELECT encrypted_text FROM meta_whatsapp_messages");
        Assert.DoesNotContain("demonstração", ciphertext);
        Assert.Equal("Olá, quero uma demonstração", secrets.Unprotect(tenantId, ciphertext));

        using var graphHandler = new WhatsAppReplyFixture();
        using var graphHttp = new HttpClient(graphHandler);
        var graph = new MetaGraph(graphHttp, settings);
        var inbox = new WhatsAppInboxController(new ImportTenant(tenantId, Guid.NewGuid()), factory, secrets, graph);
        var another = new WhatsAppInboxController(new ImportTenant(alternateTenant, Guid.NewGuid()), factory, secrets, graph);
        var request = new WhatsAppInboxController.ReplyRequest(Guid.NewGuid(), "Vamos agendar");
        Assert.IsType<NotFoundResult>(await another.Reply(id, request, default));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => inbox.Reply(id, request, default)));
        Assert.Equal(1, graphHandler.Calls);
        Assert.Equal(1, await db.ExecuteScalarAsync<int>(
            "SELECT count(*) FROM meta_whatsapp_messages WHERE status = 'sent'"));
        await db.ExecuteAsync("UPDATE meta_whatsapp_conversations SET last_inbound_at = now() - interval '25 hours'");
        Assert.IsType<ConflictObjectResult>(await inbox.Reply(id, request with { RequestId = Guid.NewGuid() }, default));

    }

    private static async Task VerifyWhatsAppSignupAsync(DbConnectionFactory factory, IConfiguration settings,
        Guid tenantId, Guid alternateTenant)
    {
        using var handler = new WhatsAppSignupFixture();
        using var http = new HttpClient(handler);
        var graph = new MetaGraph(http, settings);
        var secrets = new WhatsAppSecrets(settings);
        var owner = new MetaController(settings, new ImportTenant(tenantId, Guid.NewGuid()), factory, graph, secrets, new WhatsAppTokenHealth(factory, settings, secrets, graph));
        var other = new MetaController(settings, new ImportTenant(alternateTenant, Guid.NewGuid()), factory, graph, secrets, new WhatsAppTokenHealth(factory, settings, secrets, graph));

        var begin = Assert.IsType<OkObjectResult>(await owner.BeginSignup(default));
        var nonce = System.Text.Json.JsonSerializer.SerializeToElement(begin.Value).GetProperty("nonce").GetGuid();
        var signup = new MetaController.SignupResult(nonce, "test-code", "445", "556");
        Assert.IsType<BadRequestObjectResult>(await other.CompleteSignup(signup, default));
        Assert.IsType<OkResult>(await owner.CompleteSignup(signup, default));
        Assert.IsType<BadRequestObjectResult>(await owner.CompleteSignup(signup, default));
        Assert.IsType<NotFoundResult>(await other.SyncTemplates(signup.PhoneId, default));
        Assert.IsType<OkObjectResult>(await owner.SyncTemplates(signup.PhoneId, default));

        using var db = factory.CreateConnection();
        Assert.Equal(1, await db.ExecuteScalarAsync<int>("""
            SELECT count(*) FROM meta_whatsapp_templates
            WHERE tenant_id = @tenantId AND phone_id = '556' AND name = 'confirmacao' AND status = 'APPROVED'
            """, new { tenantId }));
        Assert.True(await db.ExecuteScalarAsync<bool>(
            "SELECT subscribed FROM meta_whatsapp_accounts WHERE phone_id = '556' AND tenant_id = @tenantId", new { tenantId }));
        var token = await db.ExecuteScalarAsync<string>(
            "SELECT encrypted_token FROM meta_whatsapp_accounts WHERE phone_id = '556' AND tenant_id = @tenantId", new { tenantId });
        Assert.NotEqual("signup-access-token", token);
        Assert.Equal("signup-access-token", secrets.Unprotect(tenantId, token!));

        handler.Valid = false;
        Assert.IsType<NotFoundResult>(await other.CheckToken(signup.PhoneId, default));
        Assert.IsType<OkObjectResult>(await owner.CheckToken(signup.PhoneId, default));
        Assert.False(await db.ExecuteScalarAsync<bool>(
            "SELECT token_valid FROM meta_whatsapp_accounts WHERE phone_id = '556' AND tenant_id = @tenantId", new { tenantId }));
        Assert.IsType<NotFoundResult>(await owner.SyncTemplates(signup.PhoneId, default));
    }

    private sealed class WhatsAppSignupFixture : HttpMessageHandler
    {
        public bool Valid { get; set; } = true;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var payload = request.RequestUri!.AbsolutePath switch
            {
                "/v24.0/oauth/access_token" => """{"access_token":"signup-access-token"}""",
                "/v24.0/debug_token" when !Valid => """{"data":{"is_valid":false}}""",
                "/v24.0/debug_token" => """{"data":{"is_valid":true,"app_id":"456","scopes":["whatsapp_business_management","whatsapp_business_messaging"],"expires_at":0}}""",
                "/v24.0/445/phone_numbers" => """{"data":[{"id":"556"}]}""",
                "/v24.0/445/subscribed_apps" => """{"success":true}""",
                "/v24.0/445/message_templates" => """{"data":[{"id":"1","name":"confirmacao","language":"pt_BR","status":"APPROVED","category":"UTILITY"}]}""",
                _ => throw new InvalidOperationException("Rota inesperada na fixture Graph.")
            };
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(payload) });
        }
    }

    private sealed class WhatsAppReplyFixture : HttpMessageHandler
    {
        private int calls;
        public int Calls => calls;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref calls);
            Assert.Equal("/v24.0/234/messages", request.RequestUri!.AbsolutePath);
            Assert.Equal("test-access-token", request.Headers.Authorization?.Parameter);
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Assert.Contains("5511999990000", body);
            Assert.Contains("Vamos agendar", body);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"messages":[{"id":"wamid.reply"}]}""")
            };
        }
    }

    [PostgresFact]
    public async Task WebhookAndPublicationClaimsAreDurableAndExclusive()
    {
        var connectionString = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("SOCIALAUTOMATION_TEST_POSTGRES"))
        {
            Database = $"socialautomation_test_{Guid.NewGuid():N}"
        };
        var factory = new DbConnectionFactory(connectionString.ConnectionString);
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:PostgreSQL"] = connectionString.ConnectionString,
            ["Meta:WhatsApp:AppSecret"] = "webhook-test",
            ["Meta:WhatsApp:AppId"] = "456",
            ["Meta:WhatsApp:ConfigId"] = "789",
            ["Meta:WhatsApp:EncryptionKey"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)),
            ["Instagram:TokenEncryptionKey"] = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
        }).Build();
        var migrations = Path.Combine(AppContext.BaseDirectory, "migrations");
        var runner = new MigrationRunner(factory, NullLogger<MigrationRunner>.Instance, settings);

        try
        {
            await runner.RunAsync(migrations);
            await runner.RunAsync(migrations);
            using var connection = factory.CreateConnection();
            var tenantId = await connection.ExecuteScalarAsync<Guid>(
                "INSERT INTO tenants (name, slug) VALUES ('Test', 'test') RETURNING id");
            var alternateTenant = await connection.ExecuteScalarAsync<Guid>(
                "INSERT INTO tenants (name, slug) VALUES ('Other', 'other') RETURNING id");
            await VerifyWhatsAppWebhookAsync(factory, settings, tenantId, alternateTenant);
            await VerifyWhatsAppSignupAsync(factory, settings, tenantId, alternateTenant);
            var importUser = await connection.ExecuteScalarAsync<Guid>(
                "INSERT INTO users (tenant_id, name, email, password_hash) VALUES (@tenantId, 'Importer', 'user@test.local', 'test') RETURNING id", new { tenantId });
            var otherUser = await connection.ExecuteScalarAsync<Guid>(
                "INSERT INTO users (tenant_id, name, email, password_hash) VALUES (@alternateTenant, 'Importer', 'user@test.local', 'test') RETURNING id", new { alternateTenant });
            var leadRepository = new LeadRepository(factory);
            var importer = new LeadImportController(leadRepository, new ImportTenant(tenantId, importUser));
            const string header = "nome;email;telefone;empresa";
            var invalidImport = CsvFile($"{header}\nValido;primeiro@test.local;;\nInvalido;;;\n");
            Assert.IsType<BadRequestObjectResult>(await importer.Import(invalidImport, "Formulário de teste", "consentimento", default));
            Assert.Equal(0, await connection.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM leads WHERE tenant_id = @tenantId", new { tenantId }));
            var file = CsvFile($"{header}\n\"Contato; com aspas\";IMPORT@test.local;+55 (11) 99999-0000;Empresa\n");
            Assert.IsType<OkObjectResult>(await importer.Import(file, "Formulário de teste", "consentimento", default));
            LeadImportContact[] contacts = [new("Lead duplicado", "import@test.local", null, null),
                new("Mesmo telefone", null, "5511999990000", null), new("Outro lead", "outro@test.local", null, null)];
            var repeated = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ =>
                leadRepository.ImportAsync(tenantId, importUser, "Formulário de teste", "consentimento", contacts, default)));
            Assert.Equal(1, repeated.Sum(result => result.Imported));
            Assert.Equal(8, repeated.Sum(result => result.Duplicates));
            Assert.Equal(3, (await leadRepository.ImportAsync(alternateTenant, otherUser,
                "Outro formulário", "contrato", contacts, default)).Imported);
            Assert.Equal(2, await connection.ExecuteScalarAsync<int>(
                """
                SELECT count(*) FROM lead_activities
                WHERE tenant_id = @tenantId AND metadata->>'declaredLegalBasis' = 'consentimento'
                  AND description = 'Formulário de teste'
                """, new { tenantId }));
            var directory = new CompanyProspectsController(factory, new ImportTenant(tenantId, importUser), leadRepository);
            var otherDirectory = new CompanyProspectsController(factory, new ImportTenant(alternateTenant, otherUser), leadRepository);
            const string companyHeader = "cnpj;empresa;uf;cidade;bairro;cep;cnae;atividade;situacao;matriz;telefone;email";
            const string company = "12345678000191;Clínica Teste;SP;Campinas;Centro;13010000;8630504;Odontologia;Ativa;sim;11999991111;clinica@test.local";
            const string branch = "12345678000272;=SOMA(1);SP;Campinas;Centro;13010001;8630504;Odontologia;Ativa;nao;;";
            Assert.IsType<BadRequestObjectResult>(await directory.LoadDirectory(
                CsvFile(companyHeader + "\n" + company + "\ninvalid"), "Base de teste", default));
            Assert.Equal(0, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM company_prospects"));
            Assert.IsType<OkObjectResult>(await directory.LoadDirectory(
                CsvFile(companyHeader + "\n" + company + "\n" + branch), "Base de teste", default));
            var filters = new CompanyProspectsController.SearchFilters
            {
                State = "sp", City = "campinas", District = "Centro", PostalCode = "1301",
                Cnae = "8630", Status = "ativa", Headquarters = true, Term = "odonto"
            };
            static System.Text.Json.JsonElement ResponseData(IActionResult response) =>
                System.Text.Json.JsonSerializer.SerializeToElement(Assert.IsType<OkObjectResult>(response).Value)
                    .GetProperty("data");
            var found = ResponseData(await directory.Search(filters, default));
            Assert.Equal(1, found.GetProperty("total").GetInt32());
            Assert.Equal("12345678000191", found.GetProperty("items")[0].GetProperty("Cnpj").GetString());
            Assert.Equal(0, ResponseData(await otherDirectory.Search(filters, default)).GetProperty("total").GetInt32());

            var selection = new CompanyProspectsController.Selection(["12345678000191", "12345678000272"]);
            var export = Assert.IsType<FileContentResult>(await directory.Export(selection, default));
            Assert.Contains("'=SOMA(1)", Encoding.UTF8.GetString(export.FileContents));
            var otherExport = Assert.IsType<FileContentResult>(await otherDirectory.Export(selection, default));
            Assert.DoesNotContain("clinica@test.local", Encoding.UTF8.GetString(otherExport.FileContents));

            var leadSelection = new CompanyProspectsController.LeadSelection(selection.Cnpjs, "contrato");
            var converted = ResponseData(await directory.SaveLeads(leadSelection, default));
            Assert.Equal(1, converted.GetProperty("Imported").GetInt32());
            Assert.Equal(1, converted.GetProperty("skipped").GetInt32());
            Assert.Equal(1, ResponseData(await directory.SaveLeads(leadSelection, default)).GetProperty("Duplicates").GetInt32());
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM lead_activities WHERE tenant_id = @tenantId AND metadata->>'cnpj' = '12345678000191'",
                new { tenantId }));

            var prospectingConfig = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Prospecting:EncryptionKey"] = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
            }).Build();
            var secrets = new ProspectingSecrets(prospectingConfig);
            var automation = new ProspectingAutomationController(factory, new ImportTenant(tenantId, importUser), secrets);
            var otherAutomation = new ProspectingAutomationController(factory, new ImportTenant(alternateTenant, otherUser), secrets);
            Assert.IsType<NoContentResult>(await automation.SetIntegration(new("authorised-test-key"), default));
            var protectedKey = await connection.ExecuteScalarAsync<string>(
                "SELECT protected_key FROM prospecting_integrations WHERE tenant_id = @tenantId", new { tenantId });
            Assert.NotEqual("authorised-test-key", protectedKey);
            Assert.Throws<System.Security.Cryptography.AuthenticationTagMismatchException>(() => secrets.Unprotect(alternateTenant, protectedKey!));

            var prospectingCampaign = ResponseData(await automation.Create(new("Teste B2B", "SP", "Cotia", "4520005", false, 10,
                DateTimeOffset.UtcNow.AddHours(3), "Olá, {empresa}!"), default)).GetProperty("id").GetGuid();
            Assert.IsType<NotFoundResult>(await otherAutomation.SetState(prospectingCampaign, new(true), default));
            Assert.IsType<NoContentResult>(await automation.SetState(prospectingCampaign, new(true), default));
            Assert.IsType<AcceptedResult>(await automation.RunNow(prospectingCampaign, default));
            using var http = new HttpClient(new ProspectingTestHandler());
            var job = new ProspectingJob(factory, new CasaDosDados(http), secrets, NullLogger<ProspectingJob>.Instance);
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => job.RunNext(default)));
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM prospecting_runs WHERE campaign_id = @campaign AND status = 'Concluído' AND queued = 1", new { campaign = prospectingCampaign }));
            Assert.IsType<ConflictObjectResult>(await automation.RunNow(prospectingCampaign, default));
            Assert.Equal("Olá, Empresa de teste!", ResponseData(await automation.List(default)).GetProperty("review")[0].GetProperty("Draft").GetString());
            Assert.IsType<NotFoundResult>(await otherAutomation.Review("98765432000100", new(true, "contrato"), default));
            Assert.IsType<OkObjectResult>(await automation.Review("98765432000100", new(true, "contrato"), default));
            Assert.IsType<NotFoundResult>(await automation.Review("98765432000100", new(true, "contrato"), default));
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
                """
                SELECT count(*) FROM crm_tasks t JOIN lead_activities a ON a.lead_id = t.lead_id AND a.tenant_id = t.tenant_id
                WHERE t.tenant_id = @tenantId AND t.assigned_user_id = @importUser AND t.description LIKE '%Olá, Empresa de teste!%' AND a.metadata->>'cnpj' = '98765432000100'
                """, new { tenantId, importUser }));
            var sales = new ProspectingSalesController(factory, new ImportTenant(tenantId, importUser));
            var otherSales = new ProspectingSalesController(factory, new ImportTenant(alternateTenant, otherUser));
            const string salesCnpj = "98765432000100";
            var salesContact = new ProspectingSalesController.ContactRequest("https://empresa.test", "vendas@empresa.test",
                "+55 11 99999-0000", "Site institucional");
            Assert.IsType<ConflictObjectResult>(await sales.RegisterEvent(salesCnpj, new("contacted", null, 0), default));
            Assert.IsType<NotFoundResult>(await otherSales.VerifyContact(salesCnpj, salesContact, default));
            Assert.IsType<NoContentResult>(await sales.VerifyContact(salesCnpj, salesContact, default));
            Assert.IsType<NoContentResult>(await sales.SaveDraft(salesCnpj, new("Olá, proposta de teste"), default));
            var salesQueue = ResponseData(await sales.Overview(prospectingCampaign, ct: default));
            var candidate = salesQueue.GetProperty("items")[0];
            Assert.Equal(100, candidate.GetProperty("score").GetInt32());
            Assert.Equal("Olá, proposta de teste", candidate.GetProperty("draft").GetString());
            Assert.Equal(0, ResponseData(await otherSales.Overview(null, ct: default)).GetProperty("items").GetArrayLength());

            var contacted = ResponseData(await sales.RegisterEvent(salesCnpj, new("contacted", "Contato comercial", 0), default));
            var followUpId = contacted.GetProperty("taskId").GetGuid();
            Assert.IsType<ConflictObjectResult>(await sales.RegisterEvent(salesCnpj, new("contacted", null, 0), default));
            Assert.Equal("Pendente", await connection.ExecuteScalarAsync<string>(
                "SELECT status FROM crm_tasks WHERE id = @followUpId AND due_date > now() + interval '1 day'", new { followUpId }));
            Assert.IsType<OkObjectResult>(await sales.RegisterEvent(salesCnpj, new("replied", null), default));
            Assert.Equal("Cancelada", await connection.ExecuteScalarAsync<string>(
                "SELECT status FROM crm_tasks WHERE id = @followUpId", new { followUpId }));
            Assert.IsType<ConflictObjectResult>(await sales.RegisterEvent(salesCnpj, new("contacted", null, 1), default));
            Assert.IsType<OkObjectResult>(await sales.RegisterEvent(salesCnpj, new("meeting", null), default));
            Assert.IsType<OkObjectResult>(await sales.RegisterEvent(salesCnpj, new("sold", null), default));
            var totals = ResponseData(await sales.Overview(prospectingCampaign, ct: default)).GetProperty("campaigns")[0];
            foreach (var metric in new[] { "returned", "discovered", "verified", "contacted", "replied", "meetings", "sales" })
                Assert.Equal(1, totals.GetProperty(metric).GetInt32());
            var logs = new AiMessageLogRepository(factory);
            await logs.CreateAsync(new AiMessageLog
            {
                Id = Guid.NewGuid(), TenantId = tenantId, Provider = "ollama", ModelName = "qwen2.5:1.5b",
                RequestPayload = """{"incomingMessage":"Olá"}""", ResponsePayload = string.Empty,
                Success = true, CreatedAt = DateTime.UtcNow
            });
            Assert.True(await connection.ExecuteScalarAsync<bool>(
                """
                SELECT request_payload->>'incomingMessage' = 'Olá' AND response_payload = '{}'::jsonb
                FROM ai_message_logs WHERE tenant_id = @tenantId
                """, new { tenantId }));
            var repository = new InstagramAccountRepository(factory, settings);
            var accountId = await repository.CreateOrUpdateAsync(new InstagramAccount
            {
                Id = Guid.NewGuid(), TenantId = tenantId, InstagramBusinessId = "instagram",
                PageId = "page", PageName = "Page", Username = "test", AccessToken = "page-token",
                UserAccessToken = "test-user-token", CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            });
            Assert.Equal("test-user-token", (await repository.GetByIdAsync(accountId, tenantId))?.UserAccessToken);
            Assert.NotEqual("test-user-token", await connection.ExecuteScalarAsync<string>(
                "SELECT user_access_token FROM instagram_accounts WHERE id = @accountId", new { accountId }));
            Assert.Equal("page-token", (await repository.GetByIdAsync(accountId, tenantId))?.AccessToken);
            Assert.NotEqual("page-token", await connection.ExecuteScalarAsync<string>(
                "SELECT access_token FROM instagram_accounts WHERE id = @accountId", new { accountId }));
            Assert.Null(await repository.GetByIdAsync(accountId, Guid.NewGuid()));

            var queue = new InstagramWebhookEventRepository(factory);
            InstagramWebhookEvent NewWebhook() => new()
            {
                Id = Guid.NewGuid(), TenantId = tenantId, InstagramAccountId = accountId, EventId = "stable",
                EntryId = "instagram", ObjectType = "instagram", EventType = "meta.entry",
                Payload = """{"id":"instagram"}""", Status = WebhookEventStatus.Received, CreatedAt = DateTime.UtcNow
            };
            var inserts = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => queue.TryCreateAsync(NewWebhook())));
            Assert.Single(inserts, value => value);
            var claims = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => queue.ClaimNextAsync()));
            var claimedWebhook = Assert.Single(claims.OfType<InstagramWebhookEvent>());
            Assert.Equal(await connection.ExecuteScalarAsync<Guid>("SELECT id FROM instagram_webhook_events WHERE event_id = 'stable'"), claimedWebhook.Id);
            await queue.UpdateStatusAsync(claimedWebhook.Id, WebhookEventStatus.Processed);
            Assert.Null(await queue.ClaimNextAsync());

            var content = new ContentRepository(factory);
            var contentId = await content.CreateAsync(new ContentItem
            {
                Id = Guid.NewGuid(), TenantId = tenantId, InstagramAccountId = accountId,
                Title = "Post", Status = "Agendado", ScheduledAt = DateTime.UtcNow.AddMinutes(-1),
                MediaUrls = ["https://example.test/post.jpg"], CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            });
            var future = DateTime.UtcNow.AddHours(1);
            Assert.False(await content.TryChangeScheduleAsync(contentId, alternateTenant, null, default));
            Assert.True(await content.TryChangeScheduleAsync(contentId, tenantId, future, default));
            Assert.False(await content.TryClaimPublicationAsync(contentId, tenantId, default));

            var cancelledId = await content.CreateAsync(new ContentItem
            {
                Id = Guid.NewGuid(), TenantId = tenantId, InstagramAccountId = accountId, Title = "Cancel test",
                Status = "Agendado", ScheduledAt = future, CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            });
            Assert.True(await content.TryChangeScheduleAsync(cancelledId, tenantId, null, default));
            Assert.Equal("Cancelado", (await content.GetByIdAsync(cancelledId, tenantId))?.Status);
            Assert.False(await content.TryClaimPublicationAsync(cancelledId, tenantId, default));

            await connection.ExecuteAsync("UPDATE content_items SET scheduled_at = now() WHERE id = @contentId",
                new { contentId });
            var publicationClaims = await Task.WhenAll(Enumerable.Range(0, 5)
                .Select(_ => content.TryClaimPublicationAsync(contentId, tenantId, default)));
            Assert.Single(publicationClaims, value => value);
            Assert.False(await content.TryChangeScheduleAsync(contentId, tenantId, null, default));
            await content.UpdateStatusAsync(contentId, tenantId, "Publicado", "confirmed-meta-id");
            Assert.Equal("confirmed-meta-id", (await content.GetByIdAsync(contentId, tenantId))?.InstagramPublicationId);

            var leadId = await connection.ExecuteScalarAsync<Guid>(
                "INSERT INTO leads (tenant_id, instagram_account_id, name, instagram_user_id) VALUES (@tenantId, @accountId, 'Lead', 'recipient') RETURNING id",
                new { tenantId, accountId });
            DateTime? followUp() => connection.QuerySingle<DateTime?>(
                "SELECT next_follow_up_at FROM leads WHERE tenant_id = @tenantId AND id = @leadId", new { tenantId, leadId });
            var firstDue = new DateTime(2030, 1, 1, 10, 0, 0, DateTimeKind.Utc);
            var secondDue = firstDue.AddDays(1);
            const string insertTask = """
                INSERT INTO crm_tasks (tenant_id, lead_id, title, due_date)
                VALUES (@tenantId, @leadId, 'Follow-up', @dueDate) RETURNING id
                """;
            var nextTask = await connection.ExecuteScalarAsync<Guid>(insertTask, new { tenantId, leadId, dueDate = secondDue });
            var firstTask = await connection.ExecuteScalarAsync<Guid>(insertTask, new { tenantId, leadId, dueDate = firstDue });
            var tasks = new CrmTaskRepository(factory);
            Assert.Equal(firstDue, followUp());
            await tasks.CompleteTaskAsync(firstTask, tenantId);
            Assert.Equal(secondDue, followUp());
            await tasks.DeleteAsync(nextTask, tenantId);
            Assert.Null(followUp());
            await tasks.DeleteAsync(firstTask, tenantId);

            var conversationId = await connection.ExecuteScalarAsync<Guid>(
                """
                INSERT INTO conversations (tenant_id, lead_id, instagram_account_id)
                VALUES (@tenantId, @leadId, @accountId) RETURNING id
                """, new { tenantId, leadId, accountId });
            var inbox = new InboxRepository(factory);
            var message = new Message
            {
                Id = Guid.NewGuid(), TenantId = tenantId, ConversationId = conversationId, SenderType = "Lead",
                InstagramMessageId = "mid", Content = "Olá", Status = "Delivered", CreatedAt = DateTime.UtcNow
            };
            var messages = await Task.WhenAll(Enumerable.Range(0, 5)
                .Select(_ => inbox.TryCreateInstagramMessageAsync(message, accountId, default)));
            Assert.Single(messages, value => value);
            Assert.True(await inbox.HasRecentInstagramConversationAsync(tenantId, accountId, "recipient", DateTime.UtcNow.AddHours(-24), default));
            Assert.False(await inbox.HasRecentInstagramConversationAsync(tenantId, accountId, "another-recipient", DateTime.UtcNow.AddHours(-24), default));
            var reply = new Message
            {
                TenantId = tenantId, ConversationId = conversationId, Content = "Resposta preparada",
                CreatedAt = DateTime.UtcNow
            };
            await Task.WhenAll(Enumerable.Range(0, 5).Select(_ =>
                inbox.EnqueueInstagramReplyAsync(reply, message.Id, accountId, "recipient", DateTime.UtcNow.AddHours(24), default)));
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM instagram_reply_outbox WHERE inbound_id = @Id", new { message.Id }));
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
                "SELECT count(*) FROM messages WHERE conversation_id = @conversationId AND status = 'Queued'", new { conversationId }));

            var prospects = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
                new LeadRepository(factory).SaveInstagramProspectAsync(tenantId, "revenda_teste", "Revenda Teste", default)));
            Assert.Single(prospects.Distinct());

            var campaigns = new CampaignRepository(factory);
            var campaign = new Campaign
            {
                Id = Guid.NewGuid(), TenantId = tenantId, InstagramAccountId = accountId,
                Name = "Demonstração", InstagramMediaId = "12345", CommentKeyword = "demo",
                MessageTemplate = "Quer agendar uma demonstração?", Status = "Ativa",
                CreatedAt = DateTime.UtcNow, UpdatedAt = DateTime.UtcNow
            };
            await campaigns.CreateAsync(campaign);
            Assert.Empty(await campaigns.GetActiveCommentCampaignsAsync(Guid.NewGuid(), accountId, "12345", default));
            Assert.Equal(campaign.Id, Assert.Single(await campaigns.GetActiveCommentCampaignsAsync(tenantId, accountId, "12345", default)).Id);
            var commentClaims = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => campaigns.TryClaimCommentAsync(campaign, "comment", default)));
            Assert.Single(commentClaims, claimed => claimed);
            await campaigns.FinishCommentAsync(accountId, "comment", "outgoing-mid", "recipient", default);
            Assert.True(await campaigns.RecordCommentCampaignResponseAsync(accountId, "recipient", "outgoing-mid", leadId, DateTime.UtcNow, default));
            Assert.False(await campaigns.RecordCommentCampaignResponseAsync(accountId, "recipient", "outgoing-mid", leadId, DateTime.UtcNow, default));
            var measured = await campaigns.GetByIdAsync(campaign.Id, tenantId);
            Assert.Equal(1, measured!.SentCount);
            Assert.Equal(1, measured.ReplyCount);
            var now = DateTime.UtcNow;
            var startsAt = now.Date.AddDays(1).AddHours(14);
            string[] questions = ["Quantos carros?", "Qual a principal dificuldade?"];
            Assert.True(await campaigns.SaveSalesSettingsAsync(tenantId, campaign.Id, questions, [startsAt], default));
            Assert.False(await campaigns.SaveSalesSettingsAsync(tenantId, campaign.Id, ["Conflito"], [startsAt], default));
            var settingsForCampaign = (await campaigns.GetSalesSettingsAsync(tenantId, campaign.Id, default))!;
            Assert.Equal(questions, settingsForCampaign.Questions);
            Assert.Null(await campaigns.GetSalesSettingsAsync(Guid.NewGuid(), campaign.Id, default));
            var slot = Assert.Single(settingsForCampaign.Slots);
            Assert.Equal(questions[0], await campaigns.AdvanceSalesFlowAsync(tenantId, accountId, leadId, "Olá", now, default));
            Assert.Equal(questions[1], await campaigns.AdvanceSalesFlowAsync(tenantId, accountId, leadId, "20", now, default));
            Assert.Contains($"AGENDAR {slot.Id}", await campaigns.AdvanceSalesFlowAsync(tenantId, accountId, leadId, "Cadastro", now, default));
            Assert.Contains("confirmada", await campaigns.AdvanceSalesFlowAsync(tenantId, accountId, leadId, $"AGENDAR {slot.Id}", now, default));
            Assert.Null(await campaigns.AdvanceSalesFlowAsync(tenantId, accountId, leadId, $"AGENDAR {slot.Id}", now, default));
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM crm_tasks WHERE lead_id = @leadId", new { leadId }));
            Assert.Equal(3, await connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM lead_activities WHERE lead_id = @leadId", new { leadId }));
            Assert.True(await campaigns.SaveProposalPlansAsync(tenantId, campaign.Id,
                [new(30, "Plano Loja", 199.90m, "Mensal, com implantação inclusa.")], default));
            Assert.Null(await campaigns.GetProposalPlansAsync(Guid.NewGuid(), campaign.Id, default));
            var proposalReply = await campaigns.AdvanceSalesFlowAsync(tenantId, accountId, leadId, "PROPOSTA", now, default);
            Assert.NotNull(proposalReply);
            var proposalId = Guid.Parse(proposalReply.Split("?codigo=")[1]);
            Assert.Equal(proposalReply, await campaigns.AdvanceSalesFlowAsync(tenantId, accountId, leadId, "PROPOSTA", now, default));
            Assert.Equal(199.90m, (await campaigns.GetPublicProposalAsync(proposalId, default))!.Price);
            Assert.True(await campaigns.SaveProposalPlansAsync(tenantId, campaign.Id,
                [new(30, "Plano Loja", 299.90m, "Mensal.")], default));
            Assert.Equal(199.90m, (await campaigns.GetPublicProposalAsync(proposalId, default))!.Price);

            var acceptances = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => campaigns.AcceptProposalAsync(proposalId, default)));
            Assert.All(acceptances, accepted => Assert.True(accepted));
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM lead_activities WHERE lead_id = @leadId AND type = 'campaign_proposal_accepted'", new { leadId }));
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>(
                "SELECT COUNT(*) FROM crm_tasks WHERE lead_id = @leadId AND title = 'Dar continuidade à proposta aceita'", new { leadId }));
            Assert.Contains("equipe", await campaigns.AdvanceSalesFlowAsync(tenantId, accountId, leadId, "Tem desconto?", now, default));
            Assert.Equal("HUMANO", await connection.ExecuteScalarAsync<string>(
                "SELECT mode FROM conversations WHERE id = @conversationId", new { conversationId }));

            var web = new Campaign
            {
                Id = Guid.NewGuid(), TenantId = tenantId, InstagramAccountId = accountId,
                Name = "Estoque", InstagramMediaId = "54321", CommentKeyword = "estoque",
                CaptureMaterial = "Checklist", QualificationQuestions = questions,
                CreatedAt = now, UpdatedAt = now
            };
            await campaigns.CreateAsync(web);
            var visitor = Guid.NewGuid();
            Assert.Null(await campaigns.VisitCaptureAsync(web.Id, visitor, "stories", default));
            Assert.False(await campaigns.SetPublicCaptureAsync(Guid.NewGuid(), web.Id, true, "Título", "Descrição", default));
            Assert.True(await campaigns.SetPublicCaptureAsync(tenantId, web.Id, true, "Título", "Descrição", default));
            Assert.True(await campaigns.SaveSalesSettingsAsync(tenantId, web.Id, questions, [startsAt.AddHours(1)], default));
            Assert.True(await campaigns.SaveProposalPlansAsync(tenantId, web.Id, [new(30, "Loja", 199m, "Mensal.")], default));
            Assert.Equal("Título", (await campaigns.VisitCaptureAsync(web.Id, visitor, "stories", default))!.Name);
            await campaigns.VisitCaptureAsync(web.Id, visitor, "bio", default);
            Assert.Null(await campaigns.DiagnoseCaptureAsync(web.Id, Guid.NewGuid(), ["20", "Estoque"], null, default));
            var diagnosis = (await campaigns.DiagnoseCaptureAsync(web.Id, visitor, ["20", "Estoque"], null, default))!;
            Assert.Equal("Checklist", diagnosis.Material);
            Assert.False(diagnosis.HasContact);
            var webSlot = Assert.Single(diagnosis.Slots);
            Assert.Null(await campaigns.BookCaptureAsync(web.Id, visitor, webSlot.Id, default));
            var anotherVisitor = Guid.NewGuid();
            await campaigns.VisitCaptureAsync(web.Id, anotherVisitor, "bio", default);
            var contact = new PublicCampaignContact("Lead Web", "web@example.com", null);
            var captures = await Task.WhenAll(new[] { visitor, anotherVisitor }.Select(session =>
                campaigns.DiagnoseCaptureAsync(web.Id, session, ["20", "Estoque"], contact, default)));
            Assert.All(captures, capture => Assert.True(capture!.HasContact));
            Assert.Equal(1, await connection.ExecuteScalarAsync<int>("SELECT count(*) FROM leads WHERE email = 'web@example.com'"));
            Assert.NotNull(await campaigns.BookCaptureAsync(web.Id, visitor, webSlot.Id, default));
            Assert.NotNull(await campaigns.BookCaptureAsync(web.Id, visitor, webSlot.Id, default));
            Assert.Null(await campaigns.BookCaptureAsync(web.Id, anotherVisitor, webSlot.Id, default));
            var webProposal = await campaigns.ProposeCaptureAsync(web.Id, visitor, default);
            Assert.NotNull(webProposal);
            Assert.True(await campaigns.AcceptProposalAsync(Guid.Parse(webProposal.Split("?codigo=")[1]), default));
            var channels = (await campaigns.GetWebMetricsAsync(tenantId, web.Id, default))!.ToArray();
            Assert.Contains(new CampaignChannelMetrics("stories", 1, 1, 1, 1), channels);
            Assert.Contains(new CampaignChannelMetrics("bio", 1, 1, 0, 0), channels);
            Assert.Null(await campaigns.GetWebMetricsAsync(Guid.NewGuid(), web.Id, default));
            Assert.True(await campaigns.SetPublicCaptureAsync(tenantId, web.Id, false, null, null, default));
            Assert.Null(await campaigns.VisitCaptureAsync(web.Id, visitor, "stories", default));



        }
        finally
        {
            var database = connectionString.Database;
            connectionString.Database = "postgres";
            await using var admin = new NpgsqlConnection(connectionString.ConnectionString);
            await admin.ExecuteAsync($"""DROP DATABASE IF EXISTS "{database}" WITH (FORCE)""");
        }
    }

    private sealed class PostgresFactAttribute : FactAttribute
    {
        public PostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SOCIALAUTOMATION_TEST_POSTGRES")))
                Skip = "Defina SOCIALAUTOMATION_TEST_POSTGRES para validar com PostgreSQL isolado.";
        }
    }
    private static IFormFile CsvFile(string text)
    {
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(text));
        return new FormFile(stream, 0, stream.Length, "file", "leads.csv");
    }

    private sealed class ImportTenant(Guid tenantId, Guid userId) : ITenantContext
    {
        public Guid TenantId { get; private set; } = tenantId;
        public Guid UserId { get; private set; } = userId;

        public void Set(Guid tenant, Guid user) => (TenantId, UserId) = (tenant, user);
    }

    private sealed class ProspectingTestHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("https://api.casadosdados.com.br/v5/cnpj/pesquisa", request.RequestUri?.AbsoluteUri);
            Assert.Equal("authorised-test-key", Assert.Single(request.Headers.GetValues("api-key")));
            using var body = System.Text.Json.JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            Assert.Equal("4520005", body.RootElement.GetProperty("codigo_atividade_principal")[0].GetString());
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""
                    {"total":1,"cnpjs":[{"cnpj":"98765432000100","razao_social":"Empresa de teste",
                    "endereco":{"uf":"SP","municipio":"COTIA"},"situacao_cadastral":{"situacao_cadastral":"ATIVA"}}]}
                    """, Encoding.UTF8, "application/json")
            };
        }
    }

}
