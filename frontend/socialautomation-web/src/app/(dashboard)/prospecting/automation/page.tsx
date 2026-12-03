'use client'

import { useCallback, useEffect, useState, type FormEvent } from 'react'
import Link from 'next/link'
import { isAxiosError } from 'axios'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import api from '@/lib/api'
import { useAuthStore } from '@/stores/authStore'

const path = '/api/prospecting/automation'
type Campaign = { id: string; name: string; state: string; city: string; cnae: string; dailyLimit: number; active: boolean; nextRunAt: string }
type Run = { id: string; name: string; startedAt: string; status: string; found: number; queued: number; error?: string }
type Candidate = { cnpj: string; name: string; city: string; state: string; campaign: string; cnae: string; draft?: string }
type Overview = { connected: boolean; encryptionConfigured: boolean; campaigns: Campaign[]; runs: Run[]; review: Candidate[] }

export default function ProspectingAutomationPage() {
  const canManage = useAuthStore(state => state.user?.roles.includes('SuperAdmin') || state.user?.permissions.includes('settings.manage'))
  const canWrite = useAuthStore(state => state.user?.roles.includes('SuperAdmin') || state.user?.permissions.includes('leads.create'))
  const [overview, setOverview] = useState<Overview>()
  const [basis, setBasis] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')

  const refresh = useCallback(async () => {
    const response = await api.get<{ data: Overview }>(path)
    setOverview(response.data.data)
  }, [])

  useEffect(() => { void refresh().catch(() => setError('Não foi possível carregar a prospecção automática.')) }, [refresh])

  async function act(operation: () => Promise<unknown>, success: string) {
    setBusy(true)
    setMessage('')
    setError('')
    try {
      await operation()
      setMessage(success)
      await refresh()
    } catch (failure) {
      setError(isAxiosError(failure) ? failure.response?.data?.error ?? 'Não foi possível concluir a operação.' : 'Não foi possível concluir a operação.')
    } finally {
      setBusy(false)
    }
  }

  function saveIntegration(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    const key = String(new FormData(form).get('key')).trim()
    void act(async () => {
      await api.put(path + '/integration', { key })
      form.reset()
    }, 'Chave salva. A primeira execução verifica o acesso ao provedor.')
  }

  function create(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    const data = new FormData(form)
    const firstRunAt = String(data.get('firstRunAt') ?? '')
    void act(async () => {
      await api.post(path + '/campaigns', {
        name: data.get('name'), state: data.get('state'), city: data.get('city'), cnae: data.get('cnae'),
        dailyLimit: Number(data.get('dailyLimit')), headquarters: data.has('headquarters'),
        firstRunAt: firstRunAt ? new Date(firstRunAt).toISOString() : null, messageTemplate: data.get('messageTemplate')
      })
      form.reset()
    }, 'Campanha criada e pausada. Ative-a quando estiver pronta para consultar o provedor.')
  }

  return (
    <section className="space-y-5">
      <header>
        <Link className="text-sm text-primary underline" href="/prospecting">Prospecção B2B</Link>
        <h1 className="mt-2 text-3xl font-bold">Prospecção automática</h1>
        <Link href="/prospecting/sales" className="text-sm text-primary underline">Fila comercial e conversão</Link>
      </header>
      {error && <p role="alert" className="text-destructive">{error}</p>}
      {message && <p role="status">{message}</p>}
      {!overview && !error && <p role="status">Carregando…</p>}
      {overview && <>
        <section id="integration" className="space-y-3 rounded-lg border p-4">
          <h2 className="font-semibold">Casa dos Dados</h2>
          <p className="text-sm text-muted-foreground">{!overview.encryptionConfigured ? 'A chave de criptografia precisa ser configurada no servidor.'
            : overview.connected ? 'Chave de API cadastrada.' : 'Cadastre uma chave de API para criar campanhas.'}</p>
          {canManage && overview.encryptionConfigured && <form className="flex flex-wrap items-end gap-3" onSubmit={saveIntegration}>
            <label className="text-sm">Chave de API<Input type="password" name="key" autoComplete="new-password" minLength={8} maxLength={256} required /></label>
            <Button disabled={busy}>Salvar chave</Button>
          </form>}
        </section>

        <section className="space-y-3 rounded-lg border p-4">
          <h2 className="font-semibold">Campanhas recorrentes</h2>
          {canWrite && overview.connected && overview.encryptionConfigured && <form className="grid gap-3 text-sm sm:grid-cols-2 lg:grid-cols-3" onSubmit={create}>
            <label>Nome<Input name="name" maxLength={120} required /></label>
            <label>UF<Input name="state" pattern="[A-Za-z]{2}" maxLength={2} required /></label>
            <label>Cidade<Input name="city" maxLength={120} /></label>
            <label>CNAE principal<Input name="cnae" pattern="[0-9]{7}" inputMode="numeric" maxLength={7} required /></label>
            <label>Empresas por consulta<Input name="dailyLimit" type="number" min={1} max={20} defaultValue={10} required /></label>
            <label>Primeira execução, se agendada<Input name="firstRunAt" type="datetime-local" /></label>
            <label className="flex items-center gap-2"><input type="checkbox" name="headquarters" /> Somente matrizes</label>
            <label className="sm:col-span-2">Rascunho de abordagem, opcional
              <textarea name="messageTemplate" maxLength={600} rows={3} className="mt-1 block w-full rounded border bg-background p-2"
                placeholder="Use {empresa} para incluir a razão social na mensagem." />
            </label>
            <div><Button disabled={busy}>Criar campanha</Button></div>
          </form>}
          {overview.campaigns.length === 0 && <p className="text-sm text-muted-foreground">Nenhuma campanha cadastrada.</p>}
          {overview.campaigns.map(campaign => <article key={campaign.id} className="flex flex-wrap items-center justify-between gap-3 border-t pt-3">
            <div>
              <h3 className="font-medium">{campaign.name}</h3>
              <p className="text-sm">{[campaign.city, campaign.state].filter(Boolean).join('/')} · CNAE {campaign.cnae} · até {campaign.dailyLimit} empresas a cada 24 h</p>
              <p className="text-sm text-muted-foreground">{campaign.active ? `Próxima consulta: ${new Date(campaign.nextRunAt).toLocaleString('pt-BR')}` : 'Pausada'}</p>
            </div>
            {canWrite && <div className="flex flex-wrap gap-2">
              <Button variant="outline" disabled={busy} onClick={() => void act(() => api.put(`${path}/campaigns/${campaign.id}/state`, { active: !campaign.active }),
                campaign.active ? 'Campanha pausada.' : 'Campanha ativada.')}>{campaign.active ? 'Pausar' : 'Ativar'}</Button>
              {campaign.active && <Button variant="outline" disabled={busy} onClick={() => void act(() => api.post(`${path}/campaigns/${campaign.id}/run`), 'Consulta enfileirada.')}>Executar agora</Button>}
            </div>}
          </article>)}
        </section>

        <section className="space-y-3 rounded-lg border p-4">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h2 className="font-semibold">Empresas para revisar</h2>
            <Button size="sm" variant="outline" disabled={busy} onClick={() => void act(refresh, 'Lista atualizada.')}>Atualizar</Button>
          </div>
          {canWrite && overview.review.length > 0 && <label className="block text-sm">Base legal declarada para aprovar
            <select className="ml-2 rounded border bg-background p-2" value={basis} onChange={event => setBasis(event.target.value)}>
              <option value="">Selecione</option><option value="consentimento">Consentimento</option>
              <option value="legitimo_interesse">Legítimo interesse</option><option value="contrato">Execução de contrato</option>
            </select>
          </label>}
          {overview.review.length === 0 && <p className="text-sm text-muted-foreground">Nenhuma empresa aguardando revisão.</p>}
          {overview.review.map(candidate => <article key={candidate.cnpj} className="flex flex-wrap items-center justify-between gap-3 border-t pt-3">
            <div>
              <h3 className="font-medium">{candidate.name}</h3>
              <p className="text-sm">{candidate.cnpj} · {candidate.city}/{candidate.state}</p>
              <p className="text-sm text-muted-foreground">{candidate.campaign} · CNAE {candidate.cnae} · Casa dos Dados</p>
              {candidate.draft && <p className="mt-1 whitespace-pre-wrap text-sm">{candidate.draft}</p>}
            </div>
            {canWrite && <div className="flex gap-2">
              <Button disabled={busy || !basis} onClick={() => void act(() => api.post(`${path}/review/${candidate.cnpj}/decision`, { approve: true, legalBasis: basis }), 'Empresa aprovada no CRM.')}>Aprovar para CRM</Button>
              <Button variant="outline" disabled={busy} onClick={() => void act(() => api.post(`${path}/review/${candidate.cnpj}/decision`, { approve: false }), 'Empresa descartada.')}>Descartar</Button>
            </div>}
          </article>)}
        </section>

        <section className="space-y-3 rounded-lg border p-4">
          <h2 className="font-semibold">Histórico de consultas</h2>
          {overview.runs.length === 0 && <p className="text-sm text-muted-foreground">Nenhuma consulta executada.</p>}
          {overview.runs.map(run => <article key={run.id} className="border-t pt-3 text-sm">
            <strong>{run.name}</strong> · {new Date(run.startedAt).toLocaleString('pt-BR')} · {run.status}
            <p>{run.found} retornadas · {run.queued} novas para revisar</p>
            {run.error && <p className="text-destructive">{run.error}</p>}
          </article>)}
        </section>
      </>}
    </section>
  )
}
