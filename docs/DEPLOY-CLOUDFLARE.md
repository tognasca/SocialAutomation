# Deploy SocialAutomation com Docker + Cloudflare Tunnel

## Portas (quando o cloudflared roda no host Windows)

- Frontend: `http://localhost:3100`
- API: `http://localhost:5010`
- Banco: `postgres:5432` (somente rede Docker)
- Redis: `redis:6379` (somente rede Docker)

Rotas públicas no `C:\Cloudflared\config\config.yml` (integrar às rotas existentes, sem substituir seus outros serviços):

```yaml
  - hostname: socialautomation.ademartognasca.com.br
    service: http://localhost:3100
  - hostname: api-socialautomation.ademartognasca.com.br
    service: http://localhost:5010
```

Mantenha uma regra final `- service: http_status:404`.
Se o tunnel estiver em container, `localhost` aponta para o container e não para o host. Adapte o endereço conforme a rede real.

## Deploy

```powershell
docker compose --env-file .env -f docker-compose.prod.yml config --quiet
docker compose --env-file .env -f docker-compose.prod.yml up -d --build
docker compose --env-file .env -f docker-compose.prod.yml ps
docker compose --env-file .env -f docker-compose.prod.yml logs --tail=100 api worker frontend
```

Compare os volumes ativos antes de migrar um deploy existente: os nomes dos volumes do Compose de desenvolvimento e de produção diferem. Faça backup e mantenha o PostgreSQL existente ou restaure o backup no volume de produção. Nunca use `down -v` para essa troca.

Crie um `.env` local a partir de `.env.example`. Preencha `JWT_SECRET`, `POSTGRES_USER`, `POSTGRES_PASSWORD`, `REDIS_PASSWORD`, `INSTAGRAM_APP_ID`, `INSTAGRAM_APP_SECRET`, `INSTAGRAM_WEBHOOK_VERIFY_TOKEN` e `INSTAGRAM_TOKEN_ENCRYPTION_KEY`. Use a mesma chave aleatória de pelo menos 32 caracteres na API e no worker e mantenha-a estável para preservar a leitura dos tokens. Configure `OPENAI_API_KEY` se usar respostas ou geração de conteúdo com IA. O App Secret e o token de verificação anteriores precisam ser rotacionados na Meta porque já foram versionados.

## Instagram

1. No app da Meta para Facebook Login, cadastre o retorno `https://socialautomation.ademartognasca.com.br/instagram/callback`. Use uma conta profissional conectada a uma Página do Facebook. Confira as permissões de leitura, mensagens e publicação, bem como o acesso a conteúdo público para pesquisa por hashtag.
2. Configure o webhook `https://api-socialautomation.ademartognasca.com.br/api/webhooks/instagram` com a assinatura do mesmo app e a inscrição de mensagens. O token de verificação do GET e o App Secret do POST são credenciais distintas.
3. Reconecte as contas existentes pelo painel para obter o token de usuário usado em pesquisa e publicação. O token da Página continua sendo usado para DMs. Confira os estados da conta e do webhook no painel.
4. Em **Instagram**, consulte uma hashtag ou um perfil profissional. No **Inbox**, responda a alguém que tenha iniciado uma conversa nas últimas 24 horas. Para resposta automática, ative o agente padrão da empresa e coloque a conversa em modo **IA_ATIVA**.
5. Em **Conteúdo**, selecione a conta e forneça uma URL HTTPS pública da mídia. Use imagem JPEG para Post ou Story e vídeo compatível para Reel. Selecione **Publicar agora** ou uma data de agendamento. Confira o estado no painel e verifique a publicação na conta de teste.

O worker usa a fila persistente do PostgreSQL. Se uma execução for interrompida depois de iniciar uma chamada externa, confira a conta e o inbox antes de repetir o envio. Publicações históricas com ID do antigo simulador aparecem como `Simulado`.

## Testes automatizados

Execute `dotnet test SocialAutomation.slnx` com o SDK .NET 10. Para incluir o teste de concorrência e migrations, defina `SOCIALAUTOMATION_TEST_POSTGRES` com uma conexão a um PostgreSQL de testes que permita criar e excluir um banco temporário. No frontend, execute `npm ci`, `npm run lint` e `npm run build`.

## Teste de CORS preflight

```powershell
curl.exe -i -X OPTIONS "http://localhost:5010/api/auth/login" -H "Origin: https://socialautomation.ademartognasca.com.br" -H "Access-Control-Request-Method: POST" -H "Access-Control-Request-Headers: content-type"
curl.exe -i -X OPTIONS "https://api-socialautomation.ademartognasca.com.br/api/auth/login" -H "Origin: http://localhost:3101" -H "Access-Control-Request-Method: POST" -H "Access-Control-Request-Headers: content-type"
```

Esperado: status 204 e Access-Control-Allow-Origin com a origem enviada. Se o teste local funcionar mas o público falhar, verifique túnel, DNS e regras Cloudflare, incluindo Access/WAF.

**Segurança:** troque as credenciais de desenvolvimento e revogue quaisquer tokens publicados no histórico do Git. Retirar o token do commit mais recente não o apaga de commits anteriores.

Na homologação, confira a saída das migrations no log da API e valide o fluxo com uma conta de teste da Meta.

## Campanhas de comentário para Direct

1. No app da Meta, assine o campo `comments` do objeto Instagram no mesmo webhook que já recebe DMs. Confirme que a conta profissional e a Página conectada concederam as permissões exigidas para comentários e mensagens. O app precisa estar autorizado para a conta usada no teste.
2. Em **Automação → Campanhas**, selecione a conta e uma publicação própria, preencha a palavra-chave e a mensagem. Use um convite para responder e avançar com a demonstração. A campanha é criada pausada. Ative-a quando quiser começar a receber comentários novos.
3. Com outra conta, comente a palavra-chave em um post próprio e confira a mensagem privada no Instagram. Teste o webhook com o mesmo ID de comentário duas vezes e confirme que existe apenas um envio. Verifique o contador na campanha.
4. Responda à mensagem privada para abrir a conversa no Inbox e criar ou localizar o lead. Os contadores registram envios confirmados, respostas atribuídas e falhas. A conversa usa o agente e o CRM existentes da empresa.

Resultados da busca de perfis podem ser salvos no CRM. O link para o perfil permite abordagem manual. Para ofertas e fechamento use o histórico, as etapas e as tarefas do CRM. A implementação não faz disparos para perfis encontrados na pesquisa.

### Qualificação e agenda da campanha

Em **Automação → Campanhas → Configurar qualificação e agenda**, cadastre até cinco perguntas e os horários de demonstração no horário de Brasília. Cada horário representa um bloco de 30 minutos e só pode ser cadastrado uma vez por empresa. Deixe as perguntas vazias para desligar o fluxo da campanha. A primeira mensagem privada deve convidar a pessoa a responder para começar.

Depois da resposta do lead, uma conversa em **IA ativa** segue as perguntas da campanha em ordem. O CRM grava as respostas em **Atividades** e move os leads nas etapas iniciais para **Interessado**. Ao terminar, o Direct oferece até três horários; a pessoa escolhe com `AGENDAR <código>`. A reserva aparece na campanha, e o CRM cria uma tarefa no horário reservado. Se não houver vaga, o CRM registra uma tarefa para combinar o horário. O fluxo respeita o modo **Humano** e a janela de envio que o Inbox já aplica.

A agenda é interna. O teste com Instagram deve confirmar a chegada da pergunta, o registro das respostas, a escolha do horário e a existência de uma única tarefa de demonstração.

### Proposta comercial da campanha

Abra **Automação → Campanhas → Configurar qualificação e agenda**. Use a quantidade de veículos como primeira pergunta de qualificação. Cadastre em **Proposta comercial** as faixas de veículos, o preço oficial e as condições, incluindo a periodicidade. O sistema escolhe a menor faixa que comporta a quantidade informada. Se a resposta estiver fora das regras, cria uma tarefa de revisão e transfere o atendimento.

Após a reserva da demonstração, o lead pode responder `PROPOSTA` no Direct. O link abre os dados comerciais salvos no momento da emissão e permite registrar um aceite em até sete dias. O aceite é registrado nas atividades e gera uma tarefa no CRM. Configure `PUBLIC_API_URL` no Compose se a API utilizar outro domínio público. O aceite operacional não executa cobrança.

### Campanha de captura ESTOQUE

Em **Automação → Campanhas**, selecione **Usar modelo de diagnóstico de estoque**. Adapte o roteiro e a legenda, publique o Reel e associe o ID da publicação e a conta do Instagram. Salve a campanha pausada, configure os horários em **Configurar qualificação e agenda** e ative a campanha.

Para homologar com outra conta do Instagram, comente `ESTOQUE`, responda `QUERO` ao Direct e responda às duas perguntas. Confira o checklist na conversa e as respostas no CRM. Envie `DEMO` para consultar horários, escolha `AGENDAR <código>` e valide a reserva. Se houver planos cadastrados, envie `PROPOSTA` após a reserva e confirme que a aceitação aparece no funil. A conversa precisa estar em **IA ativa** para avançar automaticamente.

A API aplica a migration `022_campaign_capture.sql` na inicialização. Atualize API, worker e frontend para disponibilizar a campanha.

### Página pública de captura

Depois de atualizar a API, o worker e o frontend, abra uma campanha com material em **Automação → Campanhas → Página pública de captura**. Personalize a oferta e clique em **Publicar página**. A página tem publicação própria e pode ser despublicada pelo painel. **Configurar qualificação e agenda** controla as perguntas e as vagas compartilhadas com o Direct.

Selecione a origem antes de copiar o link para cada canal. O painel usa a primeira origem registrada na sessão do visitante. O visitante recebe o checklist sem informar contato. Para solicitar retorno e reservar uma demonstração, ele informa e-mail ou WhatsApp e autoriza o contato. O CRM registra as respostas, a origem e o agendamento. Se a campanha tiver planos cadastrados, após a reserva o visitante pode consultar e aceitar sua proposta.

A API aplica a migration `023_public_campaign_capture.sql` na inicialização. Para homologar, abra um link de Stories em uma sessão anônima, complete o diagnóstico, autorize um contato de teste e reserve uma vaga. Confira a atividade e a tarefa no CRM, e atualize o funil por origem para conferir a visita, o diagnóstico, a demonstração e o aceite.

## Estúdio de vídeo, calendário e follow-up

- Em **Conteúdo → Editor de vídeo**, importe um MP4 de até 64 MB. Informe o segundo inicial e a duração máxima do clipe e selecione 9:16 para Instagram ou TikTok, ou 16:9 para o site.
- Cole uma legenda SRT com tempos relativos ao clipe ou gere as marcações a partir das cenas do roteiro. Revise o MP4 exportado. O arquivo usa H.264, com áudio AAC quando há uma faixa de áudio na origem.
- Com `PUBLIC_API_URL` configurada em HTTPS, use **Usar em um Reel** para carregar o clipe vertical no formulário de publicação do Instagram. Selecione a conta e publique ou agende. Para TikTok e sites, use o MP4 exportado.
- A aba **Calendário editorial** filtra os agendamentos por mês no horário local e mostra os totais de agendamentos, publicações confirmadas e erros.
- As exportações ficam no volume `content_media`, no diretório `videos/<tenant>`. O arquivo exportado fica acessível a quem tiver o link, para reprodução e publicação. Inclua o volume no backup e reserve espaço para os vídeos.
- A migration `024` atualiza a data do próximo follow-up para o primeiro vencimento pendente. Tarefas criadas pela interface, pelas campanhas e pelas automações atualizam a data do lead pela mesma regra.
- Use **Configurações → Integrações e primeiros passos** para acessar as contas do Instagram, os provedores de IA, as campanhas e o estúdio.

## Importação de leads e gestão das publicações

- Em **CRM → Leads → Importar leads de CSV**, baixe o modelo. Use CSV UTF-8 com ponto e vírgula e as colunas `nome;email;telefone;empresa`. É possível preparar a planilha no Excel e exportar em CSV.
- Informe a origem e a base legal declarada. Cada linha deve ter um nome e pelo menos um e-mail ou telefone válido. O limite é 500 contatos e 512 KB por arquivo. Se uma linha for inválida, corrija o arquivo e envie novamente. Os contatos duplicados por e-mail ou telefone normalizado dentro da empresa são ignorados. A importação não inicia mensagens. Consulte a atividade **Lead importado** para verificar a origem.
- A API expõe `GET /api/leads/import/template` e `POST /api/leads/import`. Envie `file`, `origin` e `legalBasis` como multipart. As duas rotas exigem `leads.create`. A migration `025` cria os índices de busca por e-mail e telefone normalizados.
- Em **Conteúdo**, abra **Gerenciar agendamento** para reagendar ou cancelar uma publicação ainda na fila. Se o worker já tiver assumido a publicação, a operação é recusada. O calendário conserva a data original do item cancelado. A API `PUT /api/content/{id}/schedule` exige `content.publish` e aceita `{ "cancel": true }` ou `{ "scheduledAt": "<data e hora ISO 8601 com fuso>" }`.
- O editor também aceita MOV com cabeçalho compatível, exporta vídeos 1:1 e 4:5 para feed e oferece normalização de volume. O resultado usa MP4. A marcação **Normalizar volume do áudio** funciona quando existe uma faixa de áudio.

## Backup, atualização e rollback desta versão

A partir do checkout de produção, registre a revisão atual e faça o backup antes de atualizar. Use o mesmo arquivo Compose e o mesmo projeto da instância em execução.

```powershell
$previousRevision = (git rev-parse HEAD).Trim()
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'

docker compose --env-file .env -f docker-compose.prod.yml exec -T postgres sh -c 'pg_dump -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc -f /tmp/sa-pre-update.dump'
docker compose --env-file .env -f docker-compose.prod.yml exec -T postgres pg_restore -l /tmp/sa-pre-update.dump
docker compose --env-file .env -f docker-compose.prod.yml cp 'postgres:/tmp/sa-pre-update.dump' ".\sa-db-$stamp.dump"
docker compose --env-file .env -f docker-compose.prod.yml cp 'api:/data/content-media/.' ".\sa-media-$stamp"

git switch master
git pull --ff-only origin master
docker compose --env-file .env -f docker-compose.prod.yml config --quiet
docker compose --env-file .env -f docker-compose.prod.yml up -d --build api worker frontend
docker compose --env-file .env -f docker-compose.prod.yml logs --tail=100 api worker frontend
curl.exe --fail http://localhost:5010/health/ready
```

Confira que cada comando foi concluído e que a cópia do banco e da mídia está disponível antes de iniciar a atualização. Se precisar reverter o código, execute o seguinte no mesmo checkout e mantenha os volumes.

```powershell
git switch --detach $previousRevision
docker compose --env-file .env -f docker-compose.prod.yml up -d --build api worker frontend
curl.exe --fail http://localhost:5010/health/ready
```

A migration `025` é aditiva e pode ficar aplicada durante o rollback do código. Uma restauração de dados deve ser tratada separadamente, pois pode substituir dados gravados após o backup.

## Prospecção B2B

Abra **Prospecção B2B → Carregar base empresarial**, baixe o modelo e carregue um CSV UTF-8 separado por ponto e vírgula com uma fonte autorizada. O arquivo pode conter até 10 mil linhas e 5 MB. Novos arquivos atualizam os CNPJs já carregados na mesma empresa. A base começa vazia.

Pesquise por UF, cidade, bairro, prefixo do CEP, CNAE principal, nome ou atividade, situação cadastral e matriz. Marque até 500 empresas e exporte apenas essa seleção para CSV ou adicione os contatos selecionados ao CRM. O CRM exige a base legal declarada, registra origem e CNPJ na atividade do lead e ignora empresas sem telefone ou e-mail. Nenhuma mensagem é iniciada pela importação.

A migration `026_company_prospects.sql` cria o diretório isolado por empresa. Rotas em `/api/prospecting/companies`: pesquisa (`GET`), modelo (`GET /template`), carga (`POST /directory`), exportação (`POST /export`) e inclusão no CRM (`POST /leads`). As rotas usam as permissões existentes `leads.read` e `leads.create`. Nenhuma configuração de ambiente nova é necessária para o CSV.

## Campanhas automáticas de prospecção

1. Defina `PROSPECTING_ENCRYPTION_KEY` no `.env` com uma chave aleatória de 32 bytes em Base64. Em PowerShell 7, gere com `[Convert]::ToBase64String([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32))`. Mantenha a mesma chave na API e no worker e guarde-a com o backup. A rotação exige recadastrar as chaves de API.
2. Atualize API, worker e frontend. A API aplica a migration `027_prospecting_campaigns.sql`.
3. Em **Configurações → Casa dos Dados**, salve a chave de API do provedor. A chave fica criptografada por empresa e não aparece na resposta. Uma execução ativa pode consumir saldo da conta do provedor.
4. Em **Prospecção B2B → Campanhas automáticas**, crie uma campanha com UF, CNAE principal, cidade opcional, opção somente matrizes e limite de até 20 empresas por consulta. A campanha começa pausada. Ao ativá-la, o worker consulta na primeira data configurada e então a cada 24 horas. **Executar agora** antecipa a consulta quando o intervalo permite. A pausa bloqueia novas consultas e uma consulta já em andamento pode terminar.
5. Confira o histórico para ver resultados retornados, novas empresas enfileiradas e falhas. A busca faz uma página por execução. CNPJs que já entraram no CRM ou passaram pela fila não voltam a ser enfileirados.
6. Em **Empresas para revisar**, descarte o item ou informe a base legal declarada para encaminhá-lo ao CRM. O sistema registra origem, CNPJ e campanha e cria a tarefa **Validar contato comercial** para quem aprovou. Se a campanha tiver um modelo de abordagem, o rascunho aparece na revisão e na tarefa. O endereço de e-mail e o telefone devem ser conferidos separadamente. Nenhuma mensagem é enviada pela campanha.

A integração usa a [pesquisa avançada da Casa dos Dados](https://docs.casadosdados.com.br/pesquisa-avan%C3%A7ada-de-empresas-16579062e0). Para homologar com custo controlado, use uma campanha de teste com limite de um resultado, ative e confira a primeira consulta no histórico.

## Fila comercial e conversão B2B

Abra **Prospecção B2B → Campanhas automáticas → Fila comercial e conversão**. A migration `028_prospecting_sales_pipeline.sql` adiciona os campos e índices usados pelo módulo. Nenhuma variável de ambiente adicional é necessária.

- Telefones e e-mails encontrados no diretório autorizado por CNPJ aparecem como sugestões. Confira o site ou outro canal corporativo e registre a fonte antes de marcar o contato como verificado. O sistema registra o responsável e a data da conferência. A descoberta de novos canais fora da base carregada continua manual.
- A fila mostra primeiro os follow-ups vencidos. Entre os demais itens, a prioridade começa em 50 pontos pelo CNAE da campanha. Soma 20 quando a campanha é direcionada a uma cidade e soma 15 por contato sugerido ou 30 por contato verificado.
- Depois de aprovar a empresa na campanha, use a fila para editar o rascunho e registrar uma abordagem já realizada. O registro agenda uma tarefa em dois dias, até o máximo de três abordagens registradas. Resposta, reunião, venda, recusa ou descadastramento registrados na fila cancelam a tarefa pendente. Esses eventos são informados pela equipe. Nenhuma mensagem é enviada pelo módulo.
- A tabela de conversão mostra retornos da API (incluindo repetições), empresas novas (CNPJs distintos na fila), verificações, abordagens, respostas, reuniões e vendas registradas, por campanha.
