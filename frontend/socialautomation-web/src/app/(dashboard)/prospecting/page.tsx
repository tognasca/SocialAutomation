'use client'

import Link from 'next/link'
import { useState, type FormEvent } from 'react'
import { isAxiosError } from 'axios'
import api from '@/lib/api'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import { useAuthStore } from '@/stores/authStore'

type Company = {
  cnpj: string; name: string; state: string; city: string; district?: string; postalCode?: string
  cnae: string; activity: string; status: string; headquarters: boolean; phone?: string; email?: string; origin: string
}
type Results = { items: Company[]; total: number; pageSize: number }
const endpoint = '/api/prospecting/companies'
const fields = [
  ['term', 'Nome ou atividade', 120], ['state', 'UF', 2], ['city', 'Cidade', 120],
  ['district', 'Bairro', 120], ['postalCode', 'Prefixo do CEP', 8], ['cnae', 'CNAE ou prefixo', 7],
  ['status', 'Situação cadastral', 40]
] as const

export default function ProspectingPage() {
  const canWrite = useAuthStore(s => s.user?.permissions.includes('leads.create') || s.user?.roles.includes('SuperAdmin'))
  const [filters, setFilters] = useState<Record<string, string>>({})
  const [results, setResults] = useState<Results | null>(null)
  const [page, setPage] = useState(1)
  const [selection, setSelection] = useState<string[]>([])
  const [basis, setBasis] = useState('')
  const [message, setMessage] = useState('')
  const [error, setError] = useState('')
  const [busy, setBusy] = useState(false)

  async function run(action: () => Promise<void>) {
    setBusy(true)
    setMessage('')
    setError('')
    try {
      await action()
    } catch (failure) {
      setError(isAxiosError(failure) ? failure.response?.data?.error ?? 'Não foi possível concluir a operação.' : 'Não foi possível concluir a operação.')
    } finally {
      setBusy(false)
    }
  }

  function download(blob: Blob, filename: string) {
    const url = URL.createObjectURL(blob)
    const anchor = document.createElement('a')
    anchor.href = url
    anchor.download = filename
    anchor.click()
    window.setTimeout(() => URL.revokeObjectURL(url), 1000)
  }

  async function search(next: number, criteria: Record<string, string>) {
    const response = await api.get<{ data: Results }>(endpoint, { params: { ...criteria, page: next } })
    setResults(response.data.data)
    setFilters(criteria)
    setPage(next)
  }

  function submitSearch(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const data = new FormData(event.currentTarget)
    const criteria = Object.fromEntries(Array.from(data, ([name, value]) => [name, String(value).trim()])
      .filter(([, value]) => value))
    void run(async () => {
      await search(1, criteria)
      setSelection([])
    })
  }

  function importDirectory(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    const data = new FormData(form)
    void run(async () => {
      const response = await api.post<{ data: { count: number } }>(endpoint + '/directory', data, {
        headers: { 'Content-Type': 'multipart/form-data' }
      })
      form.reset()
      setResults(null)
      setSelection([])
      setMessage(`${response.data.data.count} empresas gravadas. Pesquise para ver os resultados.`)
    })
  }

  return (
    <section className="space-y-5">
      <header>
        <h1 className="text-3xl font-bold">Prospecção B2B</h1>
        <Link href="/prospecting/automation" className="text-sm text-primary underline">Campanhas automáticas</Link>
        <p className="text-sm text-muted-foreground">Pesquise as empresas da sua base, selecione as relevantes e exporte ou encaminhe ao CRM.</p>
      </header>
      {canWrite && <details className="rounded-lg border p-4">
        <summary className="cursor-pointer font-medium">Carregar base empresarial</summary>
        <form onSubmit={importDirectory} className="mt-3 grid gap-3 md:grid-cols-2">
          <label className="text-sm">Fonte autorizada<Input name="origin" minLength={3} maxLength={255} required /></label>
          <label className="text-sm">CSV até 5 MB<Input name="file" type="file" accept=".csv,text/csv" required /></label>
          <div className="flex flex-wrap gap-2">
            <Button type="submit" disabled={busy}>Carregar empresas</Button>
            <Button type="button" variant="outline" disabled={busy} onClick={() => void run(async () => {
              const response = await api.get<Blob>(endpoint + '/template', { responseType: 'blob' })
              download(response.data, 'modelo-prospeccao.csv')
            })}>Baixar modelo</Button>
          </div>
        </form>
      </details>}

      <form onSubmit={submitSearch} className="rounded-lg border p-4">
        <div className="grid gap-3 sm:grid-cols-2 xl:grid-cols-4">
          {fields.map(([name, label, maxLength]) => <label className="text-sm" key={name}>{label}
            <Input name={name} maxLength={maxLength} pattern={name === 'postalCode' || name === 'cnae' ? '[0-9]+' : undefined} />
          </label>)}
          <label className="flex items-center gap-2 text-sm"><input name="headquarters" type="checkbox" value="true" /> Somente matrizes</label>
        </div>
        <Button type="submit" className="mt-3" disabled={busy}>Buscar empresas</Button>
      </form>

      {error && <p role="alert" className="text-sm text-destructive">{error}</p>}
      {message && <p role="status" className="text-sm">{message}</p>}
      {busy && <p role="status" className="text-sm text-muted-foreground">Processando…</p>}

      {results && <section className="space-y-3 rounded-lg border p-4">
        <p className="text-sm font-medium">{results.total} empresas encontradas · {selection.length} selecionadas</p>
        {selection.length > 0 && <div className="flex flex-wrap items-center gap-2">
          <Button variant="outline" disabled={busy} onClick={() => void run(async () => {
            const response = await api.post<Blob>(endpoint + '/export', { cnpjs: selection }, { responseType: 'blob' })
            download(response.data, 'empresas-selecionadas.csv')
          })}>Exportar selecionadas</Button>
          <Button variant="ghost" disabled={busy} onClick={() => setSelection([])}>Limpar seleção</Button>
          {canWrite && <>
            <select aria-label="Base legal declarada" value={basis} onChange={event => setBasis(event.target.value)} className="rounded border bg-background p-2 text-sm">
              <option value="">Base legal declarada</option>
              <option value="consentimento">Consentimento</option>
              <option value="legitimo_interesse">Legítimo interesse</option>
              <option value="contrato">Execução de contrato</option>
            </select>
            <Button disabled={busy || !basis} onClick={() => void run(async () => {
              const { data: { data } } = await api.post(endpoint + '/leads', { cnpjs: selection, legalBasis: basis })
              setMessage(`${data.imported} adicionadas ao CRM · ${data.duplicates} duplicadas · ${data.skipped} sem contato disponível`)
            })}>Adicionar ao CRM</Button>
          </>}
        </div>}
        {results.items.length > 0 ? <div className="overflow-x-auto">
          <table className="w-full text-left text-sm">
            <thead><tr className="border-b">{['Selecionar', 'Empresa', 'Localização', 'Atividade', 'Situação', 'Contato', 'Fonte'].map(label =>
              <th key={label} className="p-2" scope="col">{label}</th>)}</tr></thead>
            <tbody>{results.items.map(company => <tr key={company.cnpj} className="border-b align-top">
              <td className="p-2"><input type="checkbox" aria-label={`Selecionar ${company.name} ${company.cnpj}`}
                checked={selection.includes(company.cnpj)} disabled={busy || (selection.length >= 500 && !selection.includes(company.cnpj))}
                onChange={event => {
                  const checked = event.target.checked
                  setSelection(current => checked ? [...current, company.cnpj] : current.filter(cnpj => cnpj !== company.cnpj))
                }} /></td>
              <td className="p-2 font-medium">{company.name}<span className="block font-normal text-muted-foreground">{company.cnpj}</span></td>
              <td className="p-2">{company.city}/{company.state}{company.district && <span className="block">{company.district}</span>}</td>
              <td className="p-2">{company.activity}<span className="block text-muted-foreground">{company.cnae}</span></td>
              <td className="p-2">{company.status}<span className="block">{company.headquarters ? 'Matriz' : 'Filial'}</span></td>
              <td className="p-2">{company.phone}<span className="block">{company.email}</span>{!company.phone && !company.email && 'Sem contato'}</td>
              <td className="p-2">{company.origin}</td>
            </tr>)}</tbody>
          </table>
        </div> : <p className="text-sm text-muted-foreground">Nenhuma empresa encontrada. Confira a base carregada e os filtros.</p>}
        <div className="flex flex-wrap items-center gap-2">
          <Button variant="outline" disabled={busy || page === 1} onClick={() => void run(() => search(page - 1, filters))}>Anterior</Button>
          <span className="text-sm">Página {page}</span>
          <Button variant="outline" disabled={busy || page * results.pageSize >= results.total}
            onClick={() => void run(() => search(page + 1, filters))}>Próxima</Button>
        </div>
      </section>}
    </section>
  )
}
