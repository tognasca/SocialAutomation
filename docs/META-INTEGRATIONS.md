# Central Meta

Acesse **Configurações → Central Meta** para diagnóstico do WhatsApp Cloud, sincronização de templates, estimativa de custo e reprocessamento de falhas recentes do Instagram. A tela requer `settings.manage`. O reprocessamento também requer `instagram.manage` e aceita até três tentativas para eventos com até sete dias de contas ativas.

## Homologação

1. Configure o app do WhatsApp com Embedded Signup e permissões `whatsapp_business_management` e `whatsapp_business_messaging`. Cadastre o domínio HTTPS do frontend na Meta. Defina as variáveis `META_WHATSAPP_*` do [.env.example](../.env.example). Gere a chave de 32 bytes com `[Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))` em PowerShell 7 e guarde-a junto aos backups.
2. Em Webhooks na Meta, registre `https://<api>/api/webhooks/whatsapp` para o objeto `whatsapp_business_account` e o campo `messages`. Use a mesma configuração do app que emite o token do Embedded Signup.
3. Prepare e abra o cadastro pela Central Meta. Confira WABA, escopos, inscrição e o último webhook. Se a Meta exigir registro do número, envie `POST /api/meta/whatsapp/{phoneId}/register` com `{ "pin": "<PIN de 6 dígitos>" }`. Guarde o PIN fora dos logs e do histórico.
4. Sincronize os templates. Para enviar um template aprovado de teste, use `POST /api/meta/whatsapp/{phoneId}/messages/template` com `recipient` no formato internacional sem o sinal de mais, `name`, `language` e, se necessário, `components` conforme o formato Meta. A rota também exige `conversations.reply`. Antes de repetir um envio com resultado incerto, confira a entrega no destino ou na Meta.
5. Cadastre as tarifas na Central e confira os eventos faturáveis. A estimativa multiplica as entregas faturáveis dos últimos 30 dias pela tarifa atual da empresa, por categoria. Concilie o valor com a fatura do provedor, que considera mercado de destino, faixas e regras comerciais.
6. Teste reconexão, assinatura inválida, entrega duplicada e tentativa de acesso com outra empresa. O WhatsApp registra identificadores de evento em hash e metadados de entrega. Os registros são removidos ao desvincular o número. A associação de uma WABA a uma empresa persiste após desvincular um número.
7. Valide também OAuth, recebimento de mensagens, comentários e publicação no Instagram. A Graph API usa `v24.0` por padrão e aceita `META_GRAPH_API_VERSION` em ambos os serviços backend.

Se a inscrição na Meta falhar depois de gravar a conta, use **Inscrever webhook**. Para renovar o token, repita o Embedded Signup. O alerta na Central aparece nos sete dias anteriores ao vencimento informado. Desvincular remove o token e os dados locais do número. Para revogar o acesso do app no provedor, use as configurações da Meta.

Para o Instagram, confira se o efeito externo já ocorreu antes de reprocessar um evento. A fila deduplica mensagens pelo identificador da Meta. A análise de uma falha após um envio externo pode exigir conferência na conta da Meta.

## Atualização Docker e rollback

Execute do checkout de produção em PowerShell, após homologar a revisão e obter aprovação. Use o mesmo diretório, arquivo `.env`, projeto Docker Compose e volumes da instância em execução. Pare se uma etapa falhar e confira a existência do backup antes de avançar.

```powershell
$previousRevision = (git rev-parse HEAD).Trim()
$previousRevision | Set-Content -NoNewline .git/meta-pre-update-revision
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'

docker compose --env-file .env -f docker-compose.prod.yml exec -T postgres sh -ec 'pg_dump -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc -f /tmp/sa-pre-meta.dump && pg_restore -l /tmp/sa-pre-meta.dump >/dev/null'
docker compose --env-file .env -f docker-compose.prod.yml cp postgres:/tmp/sa-pre-meta.dump ".\sa-pre-meta-$stamp.dump"

git switch master
git pull --ff-only origin master
docker compose --env-file .env -f docker-compose.prod.yml config --quiet
docker compose --env-file .env -f docker-compose.prod.yml build api worker frontend
docker compose --env-file .env -f docker-compose.prod.yml up -d api worker frontend
docker compose --env-file .env -f docker-compose.prod.yml logs --tail=100 api worker frontend
curl.exe --fail http://localhost:5010/health/ready
```

Para rollback da aplicação, recupere o SHA salvo. A migration `029_meta_whatsapp.sql` é aditiva e pode permanecer aplicada durante esse rollback. Restaure o banco em uma operação separada apenas se houver necessidade de recuperar dados.

```powershell
$previousRevision = (Get-Content .git/meta-pre-update-revision).Trim()
git switch --detach $previousRevision
docker compose --env-file .env -f docker-compose.prod.yml config --quiet
docker compose --env-file .env -f docker-compose.prod.yml up -d --build api worker frontend
curl.exe --fail http://localhost:5010/health/ready
```
