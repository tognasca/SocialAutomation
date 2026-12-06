import Link from 'next/link'
import type { Metadata } from 'next'
import { ArrowRight, CalendarCheck, MessageSquare, UsersRound } from 'lucide-react'
import SalesDemo from './sales-demo'

export const metadata: Metadata = {
  title: 'SocialAutomation | Atendimento e vendas pelas redes sociais',
  description: 'Capture leads, atenda no Instagram e no WhatsApp e acompanhe oportunidades em um só lugar.',
}

const capabilities = [
  { title: 'Atenda de um só lugar', icon: MessageSquare,
    text: 'Acompanhe conversas do Instagram e do WhatsApp no Inbox. Escolha quando a equipe assume o atendimento.' },
  { title: 'Organize seus leads', icon: UsersRound,
    text: 'Use campanhas para captar contatos e o CRM para registrar oportunidades e acompanhar a próxima ação.' },
  { title: 'Agende demonstrações', icon: CalendarCheck,
    text: 'Cadastre horários na campanha do Instagram e permita que o contato reserve uma demonstração.' },
]

export default function Home() {
  return (
    <main className="min-h-screen bg-[#0a161e] text-slate-100">
      <header className="mx-auto flex max-w-7xl items-center justify-between gap-4 px-6 py-6 sm:px-10">
        <Link href="/" className="text-lg font-bold tracking-tight text-white">Social<span className="text-emerald-300">Automation</span></Link>
        <Link href="/login" className="rounded-lg border border-slate-500 px-4 py-2 text-sm font-medium hover:bg-white/10">Entrar</Link>
      </header>
      <section className="border-y border-white/10 bg-[radial-gradient(ellipse_at_top_left,_#194c40,_transparent_64%)]">
        <div className="mx-auto grid max-w-7xl items-center gap-10 px-6 py-14 sm:px-10 sm:py-20 lg:grid-cols-[1.03fr_1fr] lg:gap-14">
          <div>
            <h1 className="max-w-2xl text-4xl font-bold leading-[1.08] tracking-tight text-white sm:text-6xl">
              Do primeiro direct à próxima oportunidade.
            </h1>
            <p className="mt-6 max-w-xl text-lg leading-8 text-slate-200">
              Capture leads, atenda no Instagram e no WhatsApp e acompanhe cada oportunidade em um só lugar.
            </p>
            <div className="mt-8 flex flex-wrap gap-3">
              <Link href="/cadastro" className="inline-flex items-center gap-2 rounded-xl bg-emerald-300 px-5 py-3 font-semibold text-slate-950 hover:bg-emerald-200">
                Criar conta gratuita <ArrowRight className="h-4 w-4" aria-hidden="true" />
              </Link>
              <a href="#demonstracao" className="rounded-xl border border-white/30 px-5 py-3 font-semibold hover:bg-white/10">
                Ver demonstração
              </a>
            </div>
          </div>
          <div id="demonstracao" className="scroll-mt-6"><SalesDemo /></div>
        </div>
      </section>
      <section className="mx-auto grid max-w-7xl gap-4 px-6 py-10 sm:px-10 md:grid-cols-3" aria-label="Recursos">
        {capabilities.map(({ title, icon: Icon, text }) => (
          <article key={title} className="rounded-2xl border border-white/10 bg-slate-900/40 p-6">
            <Icon className="mb-4 h-6 w-6 text-emerald-300" aria-hidden="true" />
            <h2 className="mb-2 text-xl font-semibold text-white">{title}</h2>
            <p className="leading-7 text-slate-300">{text}</p>
          </article>
        ))}
      </section>
    </main>
  )
}
