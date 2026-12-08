const assert = require('node:assert/strict')
const { createHmac, randomUUID } = require('node:crypto')
const { execFileSync } = require('node:child_process')
const { mkdirSync } = require('node:fs')
const { join } = require('node:path')
const { chromium } = require('playwright-core')

const app = 'http://127.0.0.1:3000'
const api = 'http://127.0.0.1:15011'
const chromiumPath = process.env.SA_E2E_CHROMIUM || '/usr/bin/chromium'
const screenshots = process.env.SA_E2E_SCREENSHOTS
const password = 'E2e-local-Pass2026'
const tag = randomUUID().slice(0, 8)
const contactMessage = 'Quero agendar uma demonstração'
async function enroll(browser, name, company, email, mobile) {
  const context = await browser.newContext(mobile ? { viewport: {width: 390, height: 844} } : {})
  const page = await context.newPage()
  await page.goto(app, { waitUntil: 'networkidle' })
  await page.getByRole('heading', { name: 'Do primeiro direct à próxima oportunidade.' }).waitFor()
  await page.getByRole('button', { name: 'Ver atendimento' }).click()
  await page.getByRole('heading', { name: 'Necessidade identificada' }).waitFor()
  await page.getByRole('button', { name: 'Ver agendamento' }).click()
  await page.getByRole('heading', { name: 'Demonstração na agenda' }).waitFor()
  assert(await page.evaluate(() => document.documentElement.scrollWidth === window.innerWidth), 'layout must fit viewport')
  if (screenshots) {
    mkdirSync(screenshots, { recursive: true })
    await page.screenshot({ path: join(screenshots, mobile ? 'mobile.png' : 'desktop.png'), fullPage: true })
  }
  await page.getByRole('link', { name: 'Criar conta gratuita' }).click()
  await page.getByLabel('Nome da empresa').fill(company)
  await page.getByLabel('Seu nome').fill(name)
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Senha', { exact: true }).fill(password)
  await page.getByLabel('Confirmar senha').fill(password)
  await page.getByRole('button', { name: 'Criar conta', exact: true }).click()
  await page.getByRole('heading', { name: 'Dashboard' }).waitFor()
  await page.getByText(`Bem-vindo, ${name}!`).waitFor()
  assert.equal(await page.getByText('Não foi possível carregar os indicadores.').count(), 0)
  const access = await page.evaluate(() => localStorage.getItem('accessToken'))
  const response = await fetch(api + '/api/auth/me', { headers: { Authorization: 'Bearer ' + access } })
  assert.equal(response.status, 200)
  const { data } = await response.json()
  return { page, access, tenant: data.tenantId }
}

async function main() {
  const health = await fetch(api + '/health/ready')
  assert.equal(health.status, 200)
  const browser = await chromium.launch({ executablePath: chromiumPath, headless: true, args: ['--no-sandbox'] })
  try {
    const a = await enroll(browser, 'Ana Teste', 'Empresa E2E ' + tag, `ana.${tag}@example.test`, false)
    const b = await enroll(browser, 'Bia Teste', 'Outra Empresa ' + tag, `bia.${tag}@example.test`, true)
    assert.notEqual(a.tenant, b.tenant)
    assert.match(a.tenant, /^[a-f0-9-]{36}$/)
    await a.page.getByRole('link', {name: 'Conectar WhatsApp'}).click()
    await a.page.getByRole('heading', {name: 'Central Meta'}).waitFor()
    await a.page.getByText('Embedded Signup aguarda configuração do aplicativo Meta.').waitFor()

    const suffix = String(parseInt(tag, 16)).padStart(10, '0')
    const waba = '92' + suffix
    const phone = '93' + suffix
    execFileSync('docker', ['exec', process.env.SA_E2E_POSTGRES_CONTAINER || 'sa-meta-e2e-pg', 'psql', '-v', 'ON_ERROR_STOP=1', '-U', 'postgres', '-d', 'sa_browser_e2e', '-c',
      `INSERT INTO meta_whatsapp_business_accounts (waba_id, tenant_id) VALUES ('${waba}', '${a.tenant}');
        INSERT INTO meta_whatsapp_accounts (phone_id, tenant_id, waba_id, encrypted_token, scopes)
        VALUES ('${phone}', '${a.tenant}', '${waba}', 'synthetic-fixture', ARRAY[]::text[]);`])
    const verify = await fetch(api + '/api/webhooks/whatsapp?hub.mode=subscribe&hub.verify_token=sa-local-e2e-verify&hub.challenge=E2E')
    assert.equal(await verify.text(), 'E2E')
    const body = JSON.stringify({ object: 'whatsapp_business_account', entry: [{ id: waba, changes: [{ field: 'messages',
      value: { metadata: { phone_number_id: phone }, messages: [{
        id: 'wamid.e2e.' + tag, from: '5511999990999', timestamp: String(Math.floor(Date.now() / 1000)), text: { body: contactMessage }
      }] } }] }] })
    const signature = 'sha256=' + createHmac('sha256', 'sa-local-e2e-webhook').update(body).digest('hex')
    const delivery = token => fetch(api + '/api/webhooks/whatsapp', { method: 'POST',
      headers: { 'Content-Type': 'application/json', 'X-Hub-Signature-256': token }, body })
    assert.equal((await delivery('sha256=' + '0'.repeat(64))).status, 401)
    assert.deepEqual((await Promise.all([delivery(signature), delivery(signature)])).map(r => r.status), [200, 200])

    await a.page.goto(app + '/inbox', { waitUntil: 'networkidle' })
    await a.page.getByRole('button', { name: 'WhatsApp', exact: true }).click()
    await a.page.getByRole('button', { name: '+5511999990999' }).click()
    await a.page.getByText(contactMessage).waitFor()
    assert.equal(await a.page.getByText(contactMessage).count(), 1)
    const conversations = await fetch(api + '/api/inbox/whatsapp', { headers: { Authorization: 'Bearer ' + a.access } })
    const [{ id }] = await conversations.json()
    const foreign = await fetch(api + `/api/inbox/whatsapp/${id}/messages`, { headers: { Authorization: 'Bearer ' + b.access } })
    assert.deepEqual(await foreign.json(), [])
    await b.page.goto(app + '/inbox', { waitUntil: 'networkidle' })
    await b.page.getByRole('button', { name: 'WhatsApp', exact: true }).click()
    await b.page.getByText('As conversas aparecem quando um contato envia uma mensagem ao número conectado.').waitFor()
    assert.equal(await b.page.getByText(contactMessage).count(), 0)
    console.log('PASS Chromium desktop + mobile: demo → registration → dashboard → Meta → signed webhook → deduplicated WhatsApp Inbox, second tenant isolated')
  } finally { await browser.close() }
}
main().catch(err => { console.error(err); process.exitCode = 1 })
