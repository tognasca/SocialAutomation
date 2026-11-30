'use client'

import { useState, type FormEvent } from 'react'
import { isAxiosError } from 'axios'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import api from '@/lib/api'

type ImportResult = { imported: number; duplicates: number }

export function LeadImport({ onImported }: { onImported: () => void }) {
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState('')
  const [result, setResult] = useState<ImportResult | null>(null)

  async function downloadTemplate() {
    setMessage('')
    try {
      const response = await api.get<Blob>('/api/leads/import/template', { responseType: 'blob' })
      const url = URL.createObjectURL(response.data)
      const link = document.createElement('a')
      link.href = url
      link.download = 'modelo-leads.csv'
      link.click()
      window.setTimeout(() => URL.revokeObjectURL(url), 1000)
    } catch {
      setMessage('Não foi possível baixar o modelo.')
    }
  }

  async function importLeads(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const form = event.currentTarget
    const data = new FormData(form)
    setBusy(true)
    setMessage('')
    setResult(null)
    try {
      const response = await api.post<{ data: ImportResult }>('/api/leads/import', data, {
        headers: { 'Content-Type': 'multipart/form-data' }
      })
      setResult(response.data.data)
      form.reset()
      onImported()
    } catch (error) {
      setMessage(isAxiosError(error) ? error.response?.data?.error ?? 'Erro ao importar os leads.' : 'Erro ao importar os leads.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <details className="rounded-lg border bg-card p-4">
      <summary className="cursor-pointer font-medium">Importar leads de CSV</summary>
      <form className="mt-4 space-y-3 text-sm" onSubmit={importLeads}>
        <p className="text-muted-foreground">Use o modelo e salve a planilha como CSV UTF-8 separado por ponto e vírgula. Até 500 contatos por arquivo.</p>
        <Button type="button" size="sm" variant="outline" onClick={downloadTemplate}>Baixar modelo</Button>
        <fieldset disabled={busy} className="grid gap-3 sm:grid-cols-2">
          <label>Origem dos contatos
            <Input name="origin" minLength={3} maxLength={255} placeholder="Ex. Formulário da feira de novembro" required />
          </label>
          <label>Base legal declarada
            <select name="legalBasis" className="block w-full rounded border bg-background p-2" required defaultValue="">
              <option value="" disabled>Selecione</option>
              <option value="consentimento">Consentimento</option>
              <option value="legitimo_interesse">Legítimo interesse</option>
              <option value="contrato">Execução de contrato</option>
            </select>
          </label>
          <label>Arquivo CSV
            <Input name="file" type="file" accept=".csv,text/csv" required />
          </label>
          <div className="self-end">
            <Button type="submit">{busy ? 'Importando…' : 'Importar contatos'}</Button>
          </div>
        </fieldset>
        {message && <p role="alert" className="text-destructive">{message}</p>}
        {result && <p role="status">{result.imported} importados · {result.duplicates} duplicados ignorados</p>}
      </form>
    </details>
  )
}
