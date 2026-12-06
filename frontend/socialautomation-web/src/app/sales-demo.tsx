'use client'

import { useState } from 'react'
import { CalendarCheck, Check, Inbox, Target } from 'lucide-react'

const stages = [
  { title: 'Captar', icon: Inbox, action: 'Ver atendimento',
    label: 'Novo contato', subject: 'Interesse na demonstração',
    detail: 'O contato chega por uma campanha no Instagram ou inicia uma conversa no WhatsApp.',
    evidence: 'Canal e histórico disponíveis no Inbox' },
  { title: 'Qualificar', icon: Target, action: 'Ver agendamento',
    label: 'Em qualificação', subject: 'Necessidade identificada',
    detail: 'No Instagram, as perguntas da campanha ajudam a levantar o contexto comercial. A equipe acompanha no CRM.',
    evidence: 'Respostas da campanha registradas no lead' },
  { title: 'Agendar', icon: CalendarCheck, action: 'Reiniciar demonstração',
    label: 'Reunião agendada', subject: 'Demonstração na agenda',
    detail: 'O lead escolhe entre os horários disponíveis da campanha. O CRM registra a reserva e cria a tarefa de acompanhamento.',
    evidence: 'Reserva e próxima ação registradas' },
]

export default function SalesDemo() {
  const [step, setStep] = useState(0)
  const stage = stages[step]

  return (
    <div className="rounded-3xl border border-white/15 bg-slate-950/75 p-5 shadow-2xl shadow-black/30 sm:p-7">
      <div className="flex items-center justify-between border-b border-white/10 pb-5">
        <h2 className="text-lg font-semibold text-white">Demonstração interativa</h2>
        <span className="text-xs text-slate-300">Dados de exemplo</span>
      </div>
      <div className="my-5 grid grid-cols-3 gap-2" aria-label="Etapas da demonstração">
        {stages.map(({ title, icon: Icon }, index) => (
          <button key={title} type="button" aria-pressed={step === index} onClick={() => setStep(index)}
            className={`flex flex-col items-center gap-2 rounded-xl border px-2 py-3 text-xs font-medium transition sm:flex-row sm:justify-center sm:text-sm ${step === index ? 'border-emerald-400/50 bg-emerald-400/15 text-emerald-100' : 'border-white/10 text-slate-300 hover:bg-white/10'}`}>
            <Icon className="h-4 w-4" aria-hidden="true" /> {title}
          </button>
        ))}
      </div>
      <div className="min-h-56 rounded-2xl border border-white/10 bg-slate-900 p-5" aria-live="polite">
        <p className="text-sm font-medium text-emerald-300">{stage.label}</p>
        <h3 className="my-3 text-2xl font-semibold text-white">{stage.subject}</h3>
        <p className="text-sm leading-6 text-slate-300">{stage.detail}</p>
        <p className="mt-5 flex items-center gap-2 text-sm text-emerald-100"><Check className="h-4 w-4 shrink-0" />{stage.evidence}</p>
      </div>
      <button type="button" className="mt-5 rounded-lg px-2 py-1 text-sm font-semibold text-emerald-200 hover:bg-white/10"
        onClick={() => setStep((step + 1) % stages.length)}>{stage.action} <span aria-hidden="true">→</span></button>
    </div>
  )
}
