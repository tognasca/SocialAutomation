'use client'

import Link from 'next/link'
import Script from 'next/script'
import { useCallback, useEffect, useRef, useState } from 'react'
import { Button } from '@/components/ui/button'
import api from '@/lib/api'

type GraphVersionInfo = { version: string; expiresOn: string | null; expiresSoon: boolean }

type Signup = { nonce: string; appId: string; configId: string; version: string }
type Assets = { wabaId: string; phoneId: string }
type FacebookSdk = {
  init(options: { appId: string; version: string; xfbml: boolean }): void
  login(callback: (result: { authResponse?: { code?: string } }) => void, options: object): void
}
type Diagnosis = {
  instagramGraph: GraphVersionInfo
  whatsappGraph: GraphVersionInfo
  signupConfigured: boolean
  webhookConfigured: boolean
  accounts: { phoneId: string; wabaId: string; expiresAt: string | null; expiresSoon: boolean;
    subscribed: boolean; scopes: string[]; lastWebhookAt: string | null; tokenValid: boolean | null; tokenCheckedAt: string | null }[]
  usage: { category: string | null; count: number; currency: string | null; estimatedCost: number | null }[]
  instagramFailures: { id: string; createdAt: string; replayCount: number }[]
  templates: { phoneId: string; name: string; language: string; status: string; category: string }[]
}
const date = (value: string | null) => value ? new Date(value).toLocaleString('pt-BR') : 'Sem registro'

export default function MetaSettings() {
  const [sdkReady, setSdkReady] = useState(false)
  const [diagnosis, setDiagnosis] = useState<Diagnosis>()
  const [signup, setSignup] = useState<Signup>()
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState('')
  const cleanup = useRef<(() => void) | undefined>(undefined)
  const refresh = useCallback(async () => {
    const { data } = await api.get<Diagnosis>('/api/meta')
    setDiagnosis(data)
  }, [])

  useEffect(() => {
    refresh().catch(() => setMessage('Diagnóstico indisponível. Verifique a permissão de configurações.'))
    return () => cleanup.current?.()
  }, [refresh])

  async function action(operation: () => Promise<unknown>, success: string) {
    setBusy(true)
    setMessage('')
    try {
      await operation()
      setMessage(success)
    } catch {
      setMessage('A operação falhou. Atualize o diagnóstico e confira a configuração da Meta.')
    } finally {
      await refresh().catch(() => undefined)
      setBusy(false)
    }
  }

  function launch() {
    const sdk = (window as Window & { FB?: FacebookSdk }).FB
    if (!sdk || !signup) return
    const { nonce, appId, version, configId } = signup
    setSignup(undefined)
    setBusy(true)
    setMessage('')
    let code: string | undefined
    let assets: Assets | undefined
    let finished = false

    function stop() {
      finished = true
      window.removeEventListener('message', onMessage)
      window.clearTimeout(timer)
      cleanup.current = undefined
    }
    function fail() {
      stop()
      setBusy(false)
      setMessage('Cadastro interrompido ou expirado. Prepare uma nova sessão.')
    }
    function complete() {
      if (finished || !code || !assets) return
      stop()
      void action(() => api.post('/api/meta/whatsapp/signup/complete', { nonce, code, ...assets }),
        'Conta do WhatsApp vinculada.')
    }
    function onMessage(event: MessageEvent) {
      if (finished || !['https://www.facebook.com', 'https://web.facebook.com'].includes(event.origin)) return
      try {
        const result = typeof event.data === 'string' ? JSON.parse(event.data) : event.data
        if (result?.type !== 'WA_EMBEDDED_SIGNUP') return
        if (result.event === 'CANCEL' || result.event === 'ERROR') {
          fail()
          return
        }
        if (['FINISH', 'FINISH_WHATSAPP_BUSINESS_APP_ONBOARDING'].includes(result.event) &&
          typeof result.data?.waba_id === 'string' && typeof result.data?.phone_number_id === 'string') {
          assets = { wabaId: result.data.waba_id, phoneId: result.data.phone_number_id }
          complete()
        }
      } catch {
        // Other Facebook SDK messages can contain non-JSON data.
      }
    }
    const timer = window.setTimeout(fail, 9 * 60 * 1000)
    cleanup.current = stop
    window.addEventListener('message', onMessage)
    try {
      sdk.init({ appId, version, xfbml: false })
      sdk.login(result => {
        if (finished) return
        code = result.authResponse?.code
        if (code) complete()
        else fail()
      }, {
        config_id: configId,
        response_type: 'code',
        override_default_response_type: true,
        extras: { sessionInfoVersion: '3' },
      })
    } catch {
      fail()
    }
  }

  return (
    <main className="max-w-4xl space-y-6">
      <Link href="/settings" className="text-sm underline">Configurações</Link>
      <h1 className="text-3xl font-bold">Central Meta</h1>
      {message && <p role="status">{message}</p>}
      {diagnosis && <>
        <section className="space-y-3 rounded-lg border p-4">
          <h2 className="text-xl font-semibold">WhatsApp Cloud</h2>
          <p>Webhook WhatsApp {diagnosis.webhookConfigured ? 'configurado' : 'pendente'}</p>
          {([['Instagram', diagnosis.instagramGraph], ['WhatsApp', diagnosis.whatsappGraph]] as const)
            .map(([channel, graph]) => (
              <p key={channel}>
                {channel} Graph API {graph.version}
                {graph.expiresOn && <> · Expira em <time dateTime={graph.expiresOn}>{graph.expiresOn}</time></>}
                {graph.expiresSoon && <strong> · Expiração próxima</strong>}
              </p>
            ))}
          {diagnosis.signupConfigured
            ? <Script src="https://connect.facebook.net/pt_BR/sdk.js" onReady={() => setSdkReady(true)}
                onError={() => setMessage('Não foi possível carregar o SDK da Meta.')} />
            : <p>Embedded Signup aguarda configuração do aplicativo Meta.</p>}
          {!signup ? <Button disabled={busy || !sdkReady} onClick={() => void action(async () => {
            const { data } = await api.post<Signup>('/api/meta/whatsapp/signup')
            setSignup(data)
          }, 'Sessão preparada.')}>Preparar cadastro</Button>
            : <Button disabled={busy} onClick={launch}>Abrir cadastro na Meta</Button>}
          {diagnosis.accounts.map(account => (
            <div key={account.phoneId} className="space-y-2 border-t py-3">
              <h3 className="font-semibold">Número {account.phoneId}</h3>
              <p className="text-sm">WABA {account.wabaId} · Último webhook {date(account.lastWebhookAt)}</p>
              <p className="text-sm">Token {account.expiresAt ? date(account.expiresAt) : 'sem expiração informada'} · {account.scopes.join(', ')}</p>
              <p className="text-sm">Última verificação do token · {date(account.tokenCheckedAt)}</p>
              {account.tokenValid === false
                ? <p role="alert">A Meta invalidou o token ou removeu um escopo necessário. Reconecte a conta.</p>
                : account.expiresSoon && <p role="alert">Token próximo do vencimento ou vencido. Reconecte a conta.</p>}
              <div className="flex flex-wrap gap-2">
                <Button variant="outline" disabled={busy} onClick={() => void action(
                  () => api.post(`/api/meta/whatsapp/${account.phoneId}/check-token`), 'Verificação concluída.')}>Verificar token</Button>
                {!account.subscribed && <Button variant="outline" disabled={busy} onClick={() => void action(
                  () => api.post(`/api/meta/whatsapp/${account.phoneId}/subscribe`), 'Webhook inscrito.')}>Inscrever webhook</Button>}
                <Button variant="outline" disabled={busy} onClick={() => void action(
                  () => api.post(`/api/meta/whatsapp/${account.phoneId}/templates/sync`), 'Templates sincronizados.')}>Sincronizar templates</Button>
                <Button variant="outline" disabled={busy} onClick={() => {
                  if (window.confirm('Desvincular este número e remover os registros locais associados?'))
                    void action(() => api.delete(`/api/meta/whatsapp/${account.phoneId}`), 'Número desvinculado.')
                }}>Desvincular</Button>
              </div>
            </div>
          ))}
        </section>
        <section className="space-y-2 rounded-lg border p-4">
          <h2 className="text-xl font-semibold">Entregas faturáveis em 30 dias</h2>
          {diagnosis.usage.length === 0 && <p>Sem entregas faturáveis registradas.</p>}
          {diagnosis.usage.map(item => <p key={JSON.stringify([item.category, item.currency])}>
            {item.category ?? 'Sem categoria'} · {item.count}
            {item.estimatedCost !== null && ` · ${item.currency} ${item.estimatedCost.toLocaleString('pt-BR')}`}
          </p>)}
          <p className="text-sm text-muted-foreground">A estimativa usa a tarifa da categoria vigente quando o webhook foi recebido. Entregas sem tarifa aparecem sem estimativa.</p>
          <form className="flex flex-wrap items-end gap-3" onSubmit={event => {
            event.preventDefault()
            const fields = new FormData(event.currentTarget)
            void action(() => api.put(`/api/meta/whatsapp/rates/${fields.get('category')}`, {
              currency: String(fields.get('currency')).toUpperCase(),
              unitPrice: Number(fields.get('unitPrice')),
            }), 'Tarifa salva.')
          }}>
            <label className="grid gap-1 text-sm">Categoria
              <select name="category" className="rounded-md border bg-background p-2">
                <option value="utility">Utilidade</option>
                <option value="marketing">Marketing</option>
                <option value="authentication">Autenticação</option>
                <option value="authentication_international">Autenticação internacional</option>
                <option value="service">Serviço</option>
              </select>
            </label>
            <label className="grid gap-1 text-sm">Moeda
              <input name="currency" className="w-20 rounded-md border bg-background p-2" defaultValue="BRL" pattern="[A-Za-z]{3}" required />
            </label>
            <label className="grid gap-1 text-sm">Tarifa por entrega
              <input name="unitPrice" className="w-32 rounded-md border bg-background p-2" type="number" min="0" max="99999999.999999" step="0.000001" required />
            </label>
            <Button variant="outline" disabled={busy} type="submit">Salvar tarifa</Button>
          </form>
        </section>
        <section className="space-y-2 rounded-lg border p-4">
          <h2 className="text-xl font-semibold">Templates sincronizados</h2>
          {diagnosis.templates.length === 0 && <p>Sem templates sincronizados.</p>}
          {diagnosis.templates.map(item => <p key={`${item.phoneId}:${item.name}:${item.language}`}>
            {item.name} · {item.language} · {item.status} · {item.category}
          </p>)}
        </section>
        <section className="space-y-2 rounded-lg border p-4">
          <h2 className="text-xl font-semibold">Falhas de webhook do Instagram</h2>
          {diagnosis.instagramFailures.length === 0 && <p>Sem falhas recentes em contas ativas.</p>}
          {diagnosis.instagramFailures.length > 0 && <p className="text-sm text-muted-foreground">
            Confira no Instagram e no Inbox se a operação já foi concluída antes de reprocessar.
          </p>}
          {diagnosis.instagramFailures.map(event => (
            <div key={event.id} className="flex flex-wrap items-center justify-between gap-2 border-t py-2">
              <p className="text-sm">{date(event.createdAt)} · {event.replayCount} de 3 reprocessamentos</p>
              <Button variant="outline" disabled={busy || event.replayCount >= 3}
                onClick={() => void action(() => api.post(`/api/meta/instagram/webhooks/${event.id}/retry`), 'Evento retornou à fila.')}>
                Reprocessar
              </Button>
            </div>
          ))}
        </section>
      </>}
      <Link href="/instagram" className="underline">Gerenciar Instagram</Link>
    </main>
  )
}
