'use client'

import { useCallback, useEffect, useState, type FormEvent } from 'react'
import Link from 'next/link'
import { isAxiosError } from 'axios'
import api from '@/lib/api'
import { useAuthStore } from '@/stores/authStore'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'

const path = '/api/prospecting/sales'
type Candidate = {
  cnpj: string; name: string; city: string; state: string; campaign: string; score: number; attempts: number
  decision?: string; status: string; website?: string; email?: string; phone?: string; source?: string
  suggestedEmail?: string; suggestedPhone?: string; suggestedSource?: string
  verifiedAt?: string; draft?: string; nextFollowUpAt?: string
}
type Metrics = {
  id: string; name: string; returned: number; discovered: number; verified: number
  contacted: number; replied: number; meetings: number; sales: number
}
type Overview = { items: Candidate[]; campaigns: Metrics[]; hasMore: boolean }
const labels: Record<string, string> = {
  pending: 'Aguardando abordagem', contacted: 'Abordagem registrada', replied: 'Respondeu', meeting: 'Reunião marcada'
}

export default function ProspectingSalesPage() {
  const canWrite = useAuthStore(state => state.user?.roles.includes('SuperAdmin') || state.user?.permissions.includes('leads.update'))
  const [overview, setOverview] = useState<Overview>()
  const [campaignId, setCampaignId] = useState('')
  const [page, setPage] = useState(1)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [message, setMessage] = useState('')

  const refresh = useCallback(async () => {
    const response = await api.get<{ data: Overview }>(path, { params: { campaignId: campaignId || undefined, page } })
    setOverview(response.data.data)
  }, [campaignId, page])

  useEffect(() => {
    void refresh().catch(() => setError('Não foi possível carregar a fila comercial.'))
  }, [refresh])

  async function act(action: () => Promise<unknown>, message: string) {
    setBusy(true)
    setError('')
    setMessage('')
    try {
      await action()
      setMessage(message)
      await refresh()
    } catch (failure) {
      setError(isAxiosError(failure) ? failure.response?.data?.error ?? 'Não foi possível salvar a alteração.' : 'Não foi possível salvar a alteração.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <main className="space-y-5">
      <header>
        <Link href="/prospecting/automation" className="text-sm text-primary underline">Campanhas automáticas</Link>
        <h1 className="text-3xl font-bold">Fila comercial B2B</h1>
      </header>
      {error && <p role="alert" className="text-destructive">{error}</p>}
      {message && <p role="status">{message}</p>}
      {!overview && !error && <p role="status">Carregando…</p>}
      {overview && <>
        <section className="space-y-3 rounded-lg border p-4">
          <h2 className="font-semibold">Conversão por campanha</h2>
          {overview.campaigns.length === 0 ? <p className="text-sm text-muted-foreground">Nenhuma campanha cadastrada.</p> :
            <div className="overflow-x-auto">
              <table className="w-full text-left text-sm">
                <thead><tr className="border-b">{['Campanha', 'Retornos da API', 'Empresas novas', 'Verificadas', 'Abordadas', 'Respostas', 'Reuniões', 'Vendas'].map(label =>
                  <th key={label} scope="col" className="p-2">{label}</th>)}</tr></thead>
                <tbody>{overview.campaigns.map(campaign => <tr key={campaign.id} className="border-b">
                  <th scope="row" className="p-2">{campaign.name}</th>
                  {[campaign.returned, campaign.discovered, campaign.verified, campaign.contacted, campaign.replied, campaign.meetings, campaign.sales].map((value, index) =>
                    <td key={index} className="p-2">{value}</td>)}
                </tr>)}</tbody>
              </table>
            </div>}
        </section>
        <section className="space-y-3">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <h2 className="font-semibold">Empresas e próximos contatos</h2>
            <label className="text-sm">Campanha
              <select className="ml-2 rounded border bg-background p-2" value={campaignId} disabled={busy} onChange={event => {
                setPage(1)
                setCampaignId(event.target.value)
              }}>
                <option value="">Todas</option>
                {overview.campaigns.map(campaign => <option key={campaign.id} value={campaign.id}>{campaign.name}</option>)}
              </select>
            </label>
          </div>
          {overview.items.length === 0 && <p className="text-sm text-muted-foreground">Nenhuma empresa nesta página.</p>}
          {overview.items.map(candidate => <CandidateCard key={candidate.cnpj} candidate={candidate} canWrite={Boolean(canWrite)} busy={busy} act={act} />)}
          <div className="flex items-center gap-2">
            <Button variant="outline" disabled={busy || page === 1} onClick={() => setPage(page - 1)}>Anterior</Button>
            <span className="text-sm">Página {page}</span>
            <Button variant="outline" disabled={busy || !overview.hasMore} onClick={() => setPage(page + 1)}>Próxima</Button>
          </div>
        </section>
      </>}
    </main>
  )
}

function CandidateCard({ candidate, canWrite, busy, act }: {
  candidate: Candidate; canWrite: boolean; busy: boolean
  act: (action: () => Promise<unknown>, message: string) => Promise<void>
}) {
  const [event, setEvent] = useState('')
  const url = `${path}/${candidate.cnpj}`
  const canContact = Boolean(candidate.verifiedAt) && ['pending', 'contacted'].includes(candidate.status) && candidate.attempts < 3
  const hasConversation = ['contacted', 'replied', 'meeting'].includes(candidate.status)

  function submitContact(formEvent: FormEvent<HTMLFormElement>) {
    formEvent.preventDefault()
    const data = Object.fromEntries(new FormData(formEvent.currentTarget))
    void act(() => api.put(url + '/contact', data), 'Verificação registrada.')
  }

  function submitEvent(formEvent: FormEvent<HTMLFormElement>) {
    formEvent.preventDefault()
    const notes = new FormData(formEvent.currentTarget).get('notes')
    void act(async () => {
      await api.post(url + '/event', { event, notes, expectedAttempts: candidate.attempts })
      setEvent('')
    }, 'Etapa registrada no CRM.')
  }

  return (
    <article className="space-y-3 rounded-lg border p-4">
      <div className="flex flex-wrap justify-between gap-2">
        <div>
          <h3 className="font-semibold">{candidate.name}</h3>
          <p className="text-sm text-muted-foreground">{candidate.cnpj} · {candidate.city}/{candidate.state} · {candidate.campaign}</p>
        </div>
        <p className="text-sm font-semibold">{candidate.score}/100</p>
      </div>
      <p className="text-sm">{candidate.decision === 'Aprovada' ? labels[candidate.status] : 'Aguardando aprovação na campanha'} · {candidate.attempts}/3 abordagens</p>
      {candidate.nextFollowUpAt && <p className="text-sm">Próximo follow-up: {new Date(candidate.nextFollowUpAt).toLocaleString('pt-BR')}</p>}
      {candidate.verifiedAt ? <p className="text-sm">Verificado em {new Date(candidate.verifiedAt).toLocaleDateString('pt-BR')} · {candidate.source}
        <span className="block">{[candidate.website, candidate.email, candidate.phone].filter(Boolean).join(' · ')}</span>
      </p> : candidate.suggestedSource ? <p className="text-sm text-muted-foreground">Sugestão da base autorizada: {[candidate.suggestedEmail, candidate.suggestedPhone].filter(Boolean).join(' · ')} · {candidate.suggestedSource}</p>
        : <p className="text-sm text-muted-foreground">Nenhum contato conferido.</p>}
      {canWrite && <details className="rounded border p-3">
        <summary className="cursor-pointer text-sm font-medium">Conferir contato e editar abordagem</summary>
        <form onSubmit={submitContact} className="mt-3 grid gap-2 text-sm sm:grid-cols-2">
          <label>Site comercial<Input name="website" type="url" maxLength={500} defaultValue={candidate.website} /></label>
          <label>E-mail comercial<Input name="email" type="email" maxLength={255} defaultValue={candidate.email ?? candidate.suggestedEmail} /></label>
          <label>Telefone comercial<Input name="phone" type="tel" maxLength={30} defaultValue={candidate.phone ?? candidate.suggestedPhone} /></label>
          <label>Fonte conferida<Input name="source" maxLength={500} required defaultValue={candidate.source ?? candidate.suggestedSource} /></label>
          <div><Button size="sm" disabled={busy}>Confirmar contato verificado</Button></div>
        </form>
        <form className="mt-3 space-y-2" onSubmit={formEvent => {
          formEvent.preventDefault()
          const text = new FormData(formEvent.currentTarget).get('draft')
          void act(() => api.put(url + '/draft', { text }), 'Rascunho salvo.')
        }}>
          <label className="block text-sm">Abordagem
            <textarea name="draft" maxLength={1000} rows={3} defaultValue={candidate.draft}
              className="mt-1 block w-full rounded border bg-background p-2" />
          </label>
          <Button size="sm" variant="outline" disabled={busy}>Salvar rascunho</Button>
        </form>
      </details>}
      {canWrite && candidate.decision === 'Aprovada' && <form className="flex flex-wrap items-end gap-2" onSubmit={submitEvent}>
        <label className="text-sm">Registrar etapa
          <select required value={event} onChange={item => setEvent(item.target.value)} className="block rounded border bg-background p-2">
            <option value="">Selecione</option>
            {canContact && <option value="contacted">Contato realizado</option>}
            {candidate.status === 'contacted' && <option value="replied">Resposta recebida</option>}
            {['contacted', 'replied'].includes(candidate.status) && <option value="meeting">Reunião marcada</option>}
            {hasConversation && <option value="sold">Venda concluída</option>}
            <option value="refused">Recusa</option><option value="opt_out">Descadastramento</option>
          </select>
        </label>
        <label className="text-sm">Observação<Input name="notes" maxLength={1000} /></label>
        <Button disabled={busy || !event}>Registrar</Button>
      </form>}
    </article>
  )
}
