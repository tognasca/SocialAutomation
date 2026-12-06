'use client'

import { useEffect, useRef, useState } from 'react'
import Link from 'next/link'
import { isAxiosError } from 'axios'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import api from '@/lib/api'
import { useAuthStore } from '@/stores/authStore'

type Conversation = { id: string; contact: string; lastInboundAt: string; lastActivityAt: string }
type Message = { id: string; text: string; direction: 'inbound' | 'outbound'; status: string; createdAt: string }
const statuses: Record<string, string> = {
  sent: 'Aceita pela Meta', failed: 'Falha no envio', pending: 'Aguardando confirmação', uncertain: 'Envio incerto',
}

export default function WhatsAppInbox() {
  const canReply = useAuthStore(state => state.user?.permissions.includes('conversations.reply'))
  const [conversations, setConversations] = useState<Conversation[]>([])
  const [active, setActive] = useState<string>()
  const [messages, setMessages] = useState<Message[]>([])
  const [text, setText] = useState('')
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState('')
  const [listError, setListError] = useState(false)
  const request = useRef<{ id: string; text: string; conversationId: string } | undefined>(undefined)
  const selected = conversations.find(item => item.id === active)
  const windowOpen = selected && Date.now() - Date.parse(selected.lastInboundAt) < 86_400_000

  useEffect(() => {
    const controller = new AbortController()
    const refresh = async () => {
      try {
        const { data } = await api.get<Conversation[]>('/api/inbox/whatsapp', { signal: controller.signal })
        if (!controller.signal.aborted) { setConversations(data); setListError(false) }
      } catch {
        if (!controller.signal.aborted) setListError(true)
      }
    }
    void refresh()
    const timer = window.setInterval(refresh, 5000)
    return () => { controller.abort(); window.clearInterval(timer) }
  }, [])

  useEffect(() => {
    if (!active) return
    const controller = new AbortController()
    const refresh = async () => {
      try {
        const { data } = await api.get<Message[]>(`/api/inbox/whatsapp/${active}/messages`, { signal: controller.signal })
        if (!controller.signal.aborted) setMessages(data)
      } catch {
        // A próxima consulta pode restaurar a conexão.
      }
    }
    void refresh()
    const timer = window.setInterval(refresh, 3000)
    return () => { controller.abort(); window.clearInterval(timer) }
  }, [active])

  async function reply(event: React.FormEvent) {
    event.preventDefault()
    const content = text.trim()
    if (!active || !windowOpen || !content || busy) return
    if (!request.current || request.current.text !== content || request.current.conversationId !== active)
      request.current = { id: crypto.randomUUID(), text: content, conversationId: active }

    setBusy(true)
    setError('')
    try {
      const { data } = await api.post<{ status: string }>(`/api/inbox/whatsapp/${active}/messages`,
        { requestId: request.current.id, text: content })
      if (data.status === 'sent') {
        setText('')
        request.current = undefined
      } else {
        setError(statuses[data.status] ?? 'Confira o estado da mensagem.')
      }
    } catch (err) {
      const status = isAxiosError(err) ? err.response?.data?.status : undefined
      setError(statuses[status] ?? 'Não foi possível confirmar o envio. Confira o histórico.')
    } finally {
      setBusy(false)
    }
  }

  return (
    <section className="grid min-h-[32rem] rounded-xl border md:grid-cols-[minmax(12rem,20rem)_1fr]">
      <div className="border-b p-4 md:border-b-0 md:border-r">
        <h2 className="font-semibold">Conversas do WhatsApp</h2>
        {listError && <p role="alert" className="mt-3 text-sm">Não foi possível carregar as conversas.</p>}
        {!listError && conversations.length === 0 && <p className="mt-3 text-sm text-muted-foreground">
          As conversas aparecem quando um contato envia uma mensagem ao número conectado.
        </p>}
        <ul className="mt-3 space-y-2">
          {conversations.map(item => <li key={item.id}>
            <button type="button" aria-pressed={active === item.id} disabled={busy}
              className="w-full rounded-md border p-3 text-left text-sm aria-pressed:bg-primary/10"
              onClick={() => {
                if (active === item.id) return
                setMessages([]); setActive(item.id); setText(''); setError(''); request.current = undefined
              }}>
              +{item.contact}
            </button>
          </li>)}
        </ul>
      </div>
      <div className="flex min-w-0 flex-col gap-4 p-4">
        {!selected ? <p className="text-sm text-muted-foreground">Selecione uma conversa para ver o histórico.</p> : <>
          <h3 className="font-semibold">+{selected.contact}</h3>
          <ol aria-label="Mensagens" className="max-h-[55vh] min-h-52 flex-1 space-y-3 overflow-y-auto">
            {messages.map(message => <li key={message.id}
              className={`w-fit max-w-[90%] rounded-lg p-3 text-sm ${message.direction === 'outbound' ? 'ml-auto bg-emerald-100 text-slate-950' : 'bg-muted'}`}>
              <p className="whitespace-pre-wrap break-words">{message.text}</p>
              <p className="mt-1 text-xs opacity-75">{new Date(message.createdAt).toLocaleString('pt-BR')}
                {statuses[message.status] && ` · ${statuses[message.status]}`}</p>
            </li>)}
          </ol>
          {!windowOpen && <p className="text-sm text-muted-foreground">A janela de 24 horas para responder encerrou.</p>}
          {canReply && windowOpen && <form onSubmit={reply} className="flex gap-2">
            <Input aria-label="Resposta do WhatsApp" value={text} maxLength={4096} onChange={event => setText(event.target.value)} />
            <Button type="submit" disabled={busy || !text.trim()}>Enviar resposta</Button>
          </form>}
          {error && <p role="alert" className="text-sm">{error}</p>}
        </>}
        {conversations.length === 0 && <Link href="/settings/meta" className="w-fit text-sm underline">Configurar WhatsApp</Link>}
      </div>
    </section>
  )
}
