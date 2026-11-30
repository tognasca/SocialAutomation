'use client'

import { useState, type FormEvent } from 'react'
import { isAxiosError } from 'axios'
import { Button } from '@/components/ui/button'
import { Input } from '@/components/ui/input'
import api from '@/lib/api'
import type { ReelScene } from '@/types/content'

type ExportedVideo = { url: string; reelUrl: string | null }

function scriptToSrt(scenes: ReelScene[]) {
  let elapsed = 0
  const timestamp = (seconds: number) => new Date(seconds * 1000).toISOString().slice(11, 23).replace('.', ',')
  return [...scenes].sort((a, b) => a.sceneOrder - b.sceneOrder)
    .filter(scene => scene.scriptText.trim() && Number.isFinite(scene.durationSeconds) && scene.durationSeconds > 0)
    .map((scene, index) => {
      const start = elapsed
      elapsed += Math.min(scene.durationSeconds, 90)
      return [index + 1, `${timestamp(start)} --> ${timestamp(elapsed)}`, scene.scriptText.trim()].join('\n')
    }).join('\n\n').slice(0, 16000)
}

export function VideoEditor({ scenes, onUseInReel }: { scenes: ReelScene[]; onUseInReel: (url: string) => void }) {
  const [video, setVideo] = useState<ExportedVideo | null>(null)
  const [subtitles, setSubtitles] = useState('')
  const [rendering, setRendering] = useState(false)
  const [error, setError] = useState('')

  async function render(event: FormEvent<HTMLFormElement>) {
    event.preventDefault()
    const data = new FormData(event.currentTarget)
    if ((data.get('file') as File).size > 64 * 1024 * 1024) {
      setError('Selecione um arquivo MP4 ou MOV de até 64 MB.')
      return
    }
    data.set('normalizeAudio', String(data.has('normalizeAudio')))
    setError('')
    setRendering(true)
    try {
      const response = await api.post<{ data: { url: string; publicUrl: string | null } }>('/api/content/videos', data, {
        headers: { 'Content-Type': 'multipart/form-data' },
        timeout: 115000
      })
      const { url, publicUrl } = response.data.data
      setVideo({ url, reelUrl: data.get('format') === 'vertical' ? publicUrl : null })
    } catch (error) {
      setError(isAxiosError(error) ? error.response?.data?.error ?? 'Erro ao exportar vídeo.' : 'Erro ao exportar vídeo.')
    } finally {
      setRendering(false)
    }
  }

  return (
    <div className="mt-6 space-y-3 rounded-xl border p-4 text-sm">
      <h2 className="font-semibold">Editor de vídeo</h2>
      <form onSubmit={render}>
        <fieldset disabled={rendering} className="space-y-3">
          <label className="block">Arquivo MP4 ou MOV
            <Input type="file" name="file" accept="video/mp4,video/quicktime,.mp4,.mov" required />
          </label>
          <div className="grid grid-cols-2 gap-3">
            <label>Início do corte (s)
              <Input type="number" name="startSeconds" min={0} max={3600} defaultValue={0} required />
            </label>
            <label>Duração máxima (s)
              <Input type="number" name="durationSeconds" min={1} max={90} defaultValue={30} required />
            </label>
          </div>
          <label className="block">Formato
            <select name="format" className="block w-full rounded border p-2">
              <option value="vertical">Vertical · Instagram e TikTok</option>
              <option value="landscape">16:9 · Site</option>
              <option value="square">1:1 · Feed quadrado</option>
              <option value="portrait">4:5 · Feed vertical</option>
            </select>
          </label>
          <label className="flex items-center gap-2">
            <input name="normalizeAudio" type="checkbox" />
            Normalizar volume do áudio
          </label>
          <label className="block">Legendas SRT (opcional, tempo relativo ao corte)
            <textarea name="subtitles" className="block min-h-24 w-full rounded border p-2" maxLength={16000}
              value={subtitles} onChange={event => setSubtitles(event.target.value)}
              placeholder={'1\n00:00:00,000 --> 00:00:03,000\nTexto da legenda'} />
          </label>
          {scenes.length > 0 && <Button type="button" variant="outline" onClick={() => setSubtitles(scriptToSrt(scenes))}>
            Preencher legendas com o roteiro
          </Button>}
          <p className="text-muted-foreground">O MP4 exportado fica acessível a quem tiver o link.</p>
          <Button type="submit">{rendering ? 'Exportando…' : 'Exportar MP4'}</Button>
        </fieldset>
      </form>
      {error && <p role="alert" className="text-destructive">{error}</p>}
      {video && <div className="space-y-2">
        <video className="max-h-80 w-full rounded bg-black" controls src={video.url} />
        <div className="flex flex-wrap items-center gap-3">
          <a href={video.url} target="_blank" rel="noreferrer" className="underline">Abrir MP4</a>
          {video.reelUrl && <Button type="button" variant="outline" onClick={() => {
            if (video.reelUrl) onUseInReel(video.reelUrl)
          }}>Usar em um Reel</Button>}
        </div>
      </div>}
    </div>
  )
}
