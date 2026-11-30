'use client'

import { useState, type FormEvent } from 'react'
import { isAxiosError } from 'axios'
import api from '@/lib/api'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'

export function ScheduleActions({ id, onChanged }: { id: string; onChanged: () => void }) {
  const [date, setDate] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')

  async function change(cancel: boolean, event?: FormEvent) {
    event?.preventDefault()
    if (cancel && !window.confirm('Cancelar esta publicação agendada?')) return

    const scheduledAt = cancel ? null : new Date(date).toISOString()
    setBusy(true)
    setError('')
    try {
      await api.put(`/api/content/${id}/schedule`, { cancel, scheduledAt })
      setDate('')
      onChanged()
    } catch (error) {
      setError(isAxiosError(error) ? error.response?.data?.error ?? 'Erro ao alterar o agendamento.' : 'Erro ao alterar o agendamento.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <details className="text-xs">
      <summary className="cursor-pointer font-medium">Gerenciar agendamento</summary>
      <form className="mt-2 space-y-2" onSubmit={event => void change(false, event)}>
        <label className="block">Nova data e hora
          <Input type="datetime-local" value={date} onChange={event => setDate(event.target.value)} required />
        </label>
        <div className="flex flex-wrap gap-2">
          <Button size="sm" type="submit" disabled={busy || !date}>Reagendar</Button>
          <Button size="sm" type="button" variant="outline" disabled={busy} onClick={() => void change(true)}>Cancelar publicação</Button>
        </div>
        {error && <p role="alert" className="text-destructive">{error}</p>}
      </form>
    </details>
  )
}
