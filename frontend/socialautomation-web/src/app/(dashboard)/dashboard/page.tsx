'use client'

import { useEffect, useState } from 'react'
import Link from 'next/link'
import { ArrowRight, MessageSquare, Target, TrendingUp, Users } from 'lucide-react'
import { useAuthStore } from '@/stores/authStore'
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card'
import api from '@/lib/api'

type Metrics = { newLeads: number; conversations: number; hotLeads: number; opportunities: number }
const stats = [
  { label: 'Novos leads', key: 'newLeads', icon: Users },
  { label: 'Conversas no Instagram', key: 'conversations', icon: MessageSquare },
  { label: 'Leads quentes', key: 'hotLeads', icon: TrendingUp },
  { label: 'Oportunidades', key: 'opportunities', icon: Target },
] as const
const steps = [
  { href: '/instagram', permission: 'instagram.connect', title: 'Conectar Instagram', description: 'Vincule o perfil profissional da empresa.' },
  { href: '/settings/meta', permission: 'settings.manage', title: 'Conectar WhatsApp', description: 'Vincule um número e confira a inscrição do webhook.' },
  { href: '/automation/campaigns', permission: 'campaigns.create', title: 'Criar campanha', description: 'Configure a captação e os horários para demonstração.' },
  { href: '/inbox', permission: 'conversations.read', title: 'Abrir Inbox', description: 'Acompanhe quem iniciou uma conversa.' },
]

export default function DashboardPage() {
  const user = useAuthStore(state => state.user)
  const canReadAnalytics = user?.permissions.includes('analytics.read')
  const canManageSettings = user?.permissions.includes('settings.manage')
  const [metrics, setMetrics] = useState<Metrics>()
  const [failed, setFailed] = useState(false)
  const [tokenAlert, setTokenAlert] = useState(false)

  useEffect(() => {
    const controller = new AbortController()
    if (canReadAnalytics)
      api.get<{ data: Metrics }>('/api/analytics/dashboard', { signal: controller.signal }).then(({ data }) => {
        if (!controller.signal.aborted) setMetrics(data.data)
      }).catch(() => { if (!controller.signal.aborted) setFailed(true) })
    if (canManageSettings)
      api.get<{ accounts: { expiresSoon: boolean; tokenValid: boolean | null }[] }>('/api/meta', { signal: controller.signal }).then(({ data }) => {
        if (!controller.signal.aborted) setTokenAlert(data.accounts.some(account => account.expiresSoon || account.tokenValid === false))
      }).catch(() => {})
    return () => controller.abort()
  }, [canReadAnalytics, canManageSettings])

  return (
    <div className="space-y-6">
      <div>
        <h1 className="text-3xl font-bold">Dashboard</h1>
        {user?.name && <p className="text-muted-foreground">Bem-vindo, {user.name}!</p>}
      </div>
      {tokenAlert && <p role="alert" className="rounded-lg border border-amber-400 bg-amber-50 p-4 text-amber-950">
        Há um token do WhatsApp inválido ou próximo do vencimento. <Link href="/settings/meta" className="underline">Revisar conexão</Link>
      </p>}
      {canReadAnalytics && <section className="space-y-3" aria-label="Indicadores dos últimos 30 dias">
        <h2 className="text-sm font-medium text-muted-foreground">Últimos 30 dias</h2>
        {failed && <p role="alert" className="text-sm">Não foi possível carregar os indicadores.</p>}
        <div className="grid gap-4 md:grid-cols-2 lg:grid-cols-4">
          {stats.map(({ label, key, icon: Icon }) => <Card key={key}>
            <CardHeader className="flex flex-row items-center justify-between space-y-0 pb-2">
              <CardTitle className="text-sm font-medium">{label}</CardTitle>
              <Icon className="h-4 w-4 text-primary" aria-hidden="true" />
            </CardHeader>
            <CardContent><div className="text-2xl font-bold">{metrics?.[key] ?? '—'}</div></CardContent>
          </Card>)}
        </div>
      </section>}
      <Card>
        <CardHeader><CardTitle>Comece a atender e captar leads</CardTitle></CardHeader>
        <CardContent className="grid gap-3 md:grid-cols-2">
          {steps.filter(step => user?.permissions.includes(step.permission)).map(step => <Link key={step.href} href={step.href}
            className="flex items-center justify-between gap-3 rounded-lg border p-4 hover:bg-muted">
            <div><p className="font-medium">{step.title}</p><p className="text-sm text-muted-foreground">{step.description}</p></div>
            <ArrowRight className="h-4 w-4 shrink-0 text-primary" aria-hidden="true" />
          </Link>)}
        </CardContent>
      </Card>
    </div>
  )
}
