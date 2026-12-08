# Central Meta

Acesse **Configurações → Central Meta** para diagnóstico do WhatsApp Cloud, sincronização de templates, estimativa de custo e reprocessamento de falhas recentes do Instagram. A tela requer `settings.manage`. O reprocessamento também requer `instagram.manage` e aceita até três tentativas para eventos com até sete dias de contas ativas.

## Homologação

1. Configure o app do WhatsApp com Embedded Signup e permissões `whatsapp_business_management` e `whatsapp_business_messaging`. Cadastre o domínio HTTPS do frontend na Meta. Defina as variáveis `META_WHATSAPP_*` do [.env.example](../.env.example). Gere a chave de 32 bytes com `[Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))` em PowerShell 7 e guarde-a junto aos backups.
2. Em Webhooks na Meta, registre `https://<api>/api/webhooks/whatsapp` para o objeto `whatsapp_business_account` e o campo `messages`. Use a mesma configuração do app que emite o token do Embedded Signup.
3. Prepare e abra o cadastro pela Central Meta. Confira WABA, escopos, inscrição e o último webhook. Se a Meta exigir registro do número, envie `POST /api/meta/whatsapp/{phoneId}/register` com `{ "pin": "<PIN de 6 dígitos>" }`. Guarde o PIN fora dos logs e do histórico.
4. Sincronize os templates. Para enviar um template aprovado de teste, use `POST /api/meta/whatsapp/{phoneId}/messages/template` com `recipient` no formato internacional sem o sinal de mais, `name`, `language` e, se necessário, `components` conforme o formato Meta. A rota também exige `conversations.reply`. Antes de repetir um envio com resultado incerto, confira a entrega no destino ou na Meta.
5. Cadastre as tarifas na Central e confira os eventos faturáveis. A estimativa usa a tarifa registrada para a categoria e em vigor na data do recebimento do webhook. A visão agrupa as entregas faturáveis dos últimos 30 dias por categoria e moeda. Tarifas existentes migradas passam a vigorar na data da migration, pois a versão anterior não guardava o início da vigência. Concilie o valor com a fatura do provedor, que considera mercado de destino, faixas e regras comerciais.
6. Teste reconexão, assinatura inválida, entrega duplicada e tentativa de acesso com outra empresa. O WhatsApp registra identificadores de evento em hash e metadados de entrega. O Inbox armazena textos e números de contato criptografados por empresa. Os registros do número são removidos ao desvinculá-lo. A associação de uma WABA a uma empresa persiste após desvincular um número.
7. Valide também OAuth, recebimento de mensagens, comentários e publicação no Instagram. A Graph API usa `v24.0` por padrão. Configure `INSTAGRAM_GRAPH_API_VERSION` e `META_WHATSAPP_GRAPH_API_VERSION` para mudar cada canal independentemente. Ambos herdam `META_GRAPH_API_VERSION` quando não configurados. Aplique a mesma configuração à API e ao Worker. O catálogo local rejeita versões ausentes ou expiradas e informa na Central as expirações nos próximos 90 dias. Revise o catálogo ao adotar uma versão nova e confirme o cronograma oficial antes do rollout. A `v24.0` é a candidata inicial por já estar na implementação reaproveitada e ter suporte Graph até 18/02/2028. Homologue as permissões e os endpoints de cada canal antes de alterar a versão em produção. Para rollback, fixe uma versão já homologada que ainda conste como suportada. [Calendário oficial da Graph API](https://developers.facebook.com/docs/graph-api/changelog/versions/)

Se a inscrição na Meta falhar depois de gravar a conta, use **Inscrever webhook**. Para renovar o token, repita o Embedded Signup. O alerta na Central e no Dashboard aparece nos sete dias anteriores ao vencimento informado ou quando a verificação na Meta detecta que o token ficou inválido. O worker revalida tokens ativos diariamente e a Central permite verificar sob demanda. O sistema suspende operações com tokens marcados como inválidos até a reconexão. Desvincular remove o token e os dados locais do número. Para revogar o acesso do app no provedor, use as configurações da Meta.

Para o Instagram, confira se o efeito externo já ocorreu antes de reprocessar um evento. A fila deduplica mensagens pelo identificador da Meta. A análise de uma falha após um envio externo pode exigir conferência na conta da Meta.

## Inbox do WhatsApp

Abra **Inbox → WhatsApp** depois de receber uma mensagem de texto em um número conectado. A empresa dona do número vê o histórico e pode responder dentro de 24 horas após a última mensagem recebida. Em uma falha de rede após a solicitação de envio, o Inbox indica que a entrega é incerta. Confira antes de iniciar novo envio. Anexos recebidos geram metadados operacionais. O worker remove mensagens e conversas inativas depois de 30 dias e metadados operacionais depois de 90 dias. As configurações do próprio provedor e as políticas de backup continuam sujeitas à política de retenção da empresa.

## Jornada de autosserviço

A página inicial apresenta uma demonstração interativa com dados de exemplo. O botão **Criar conta gratuita** abre o cadastro da empresa e segue ao Dashboard com acesso à conexão dos canais, à criação de campanhas e ao Inbox. O cadastro gratuito continua usando o plano `free` existente.

## Atualização Docker e rollback

Execute de `C:\git\SocialAutomation` em PowerShell, após homologar a revisão e obter aprovação. Use o mesmo diretório, arquivo `.env`, projeto Docker Compose e volumes da instância em execução. Pare se uma etapa falhar e confira a existência do backup antes de avançar.

```powershell
Set-Location C:\git\SocialAutomation
$previousRevision = (git rev-parse HEAD).Trim()
$previousRevision | Set-Content -NoNewline .git/meta-pre-update-revision
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backupDir = Read-Host 'Caminho de backup com acesso restrito e fora do checkout'
New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
Copy-Item .env (Join-Path $backupDir "socialautomation-$stamp.env")
docker compose --env-file .env -f docker-compose.prod.yml images |
    Set-Content (Join-Path $backupDir "socialautomation-$stamp-images.txt")

docker compose --env-file .env -f docker-compose.prod.yml exec -T postgres sh -ec 'pg_dump -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc -f /tmp/sa-pre-meta.dump && pg_restore -l /tmp/sa-pre-meta.dump >/dev/null'
docker compose --env-file .env -f docker-compose.prod.yml cp postgres:/tmp/sa-pre-meta.dump (Join-Path $backupDir "sa-pre-meta-$stamp.dump")

git switch master
git pull --ff-only origin master
docker compose --env-file .env -f docker-compose.prod.yml config --quiet
docker compose --env-file .env -f docker-compose.prod.yml build api worker frontend
docker compose --env-file .env -f docker-compose.prod.yml up -d api worker frontend
docker compose --env-file .env -f docker-compose.prod.yml logs --tail=100 api worker frontend
curl.exe --fail http://localhost:5010/health/ready
```

Para rollback da aplicação, recupere o SHA salvo. As migrations `029_meta_whatsapp.sql` a `033_whatsapp_rate_history.sql` são aditivas e podem permanecer aplicadas durante esse rollback. Restaure o banco em uma operação separada apenas se houver necessidade de recuperar dados. Uma versão anterior a `1018b49` exige reconexão das contas de Instagram cujos tokens de Página foram gravados com o novo formato criptografado. Os tokens antigos continuam legíveis na versão atual até a reconexão.

```powershell
$previousRevision = (Get-Content .git/meta-pre-update-revision).Trim()
git switch --detach $previousRevision
docker compose --env-file .env -f docker-compose.prod.yml config --quiet
docker compose --env-file .env -f docker-compose.prod.yml up -d --build api worker frontend
curl.exe --fail http://localhost:5010/health/ready
```

## Validação de ponta a ponta local

A suíte .NET executa o Embedded Signup, a sincronização de templates, a verificação de tokens e as respostas do Inbox com uma Graph API simulada. Para executar os testes PostgreSQL, configure `SOCIALAUTOMATION_TEST_POSTGRES` com uma conexão a uma instância isolada que permita criar bancos de teste.

O teste Chromium em `tests/e2e/sales-and-whatsapp.cjs` usa a API real e duas empresas fictícias. Ele percorre demonstração, cadastro, Dashboard e Central Meta em desktop e celular. Depois, verifica a assinatura, a deduplicação e o isolamento da mensagem no Inbox. O teste insere um número sintético para simular a ativação no provedor.

Para repeti-lo, prepare um PostgreSQL descartável no contêiner `sa-meta-e2e-pg` com a API conectada ao banco `sa_browser_e2e`. Sirva a API em `http://127.0.0.1:15011` e o frontend em `http://127.0.0.1:3000`. Compile o frontend com `NEXT_PUBLIC_API_URL=http://127.0.0.1:15011` e permita essa origem do frontend na API. Use `Meta__WhatsApp__AppSecret=sa-local-e2e-webhook`, `Meta__WhatsApp__VerifyToken=sa-local-e2e-verify` e uma chave aleatória de testes em `Meta__WhatsApp__EncryptionKey`. Mantenha o App ID do WhatsApp vazio nesse cenário.

```bash
npm install --prefix /tmp/sa-e2e playwright-core
NODE_PATH=/tmp/sa-e2e/node_modules SA_E2E_CHROMIUM=/usr/bin/chromium node tests/e2e/sales-and-whatsapp.cjs
```

A homologação com a Meta é uma etapa separada e usa um app e um número de teste do provedor.
