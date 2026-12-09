import { useEffect, useState } from 'react'
import type { NewsItemDto, NewsSnapshotDto, NewsStoryDto } from '../types/world'
import { fetchNews } from '../api/client'

// The desk publishes at most once a beat (300 s by default); polling at a fraction of that keeps a new
// headline visible within a minute without hammering the file.
const POLL_MS = 30_000

function formatWhen(utc: string | null) {
  if (!utc) return '-'
  return new Date(utc).toLocaleString(undefined, {
    month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit',
  })
}

function formatLevel(value: number | null) {
  return value === null ? '-' : value.toFixed(2)
}

function SourceCell({ item }: { item: NewsItemDto }) {
  const tag = item.sourceTag ? ` (${item.sourceTag})` : ''
  return (
    <span title={`voice ${item.voice}`}>
      {item.source}{tag}
    </span>
  )
}

function Marks({ item }: { item: NewsItemDto }) {
  return (
    <span className="news-marks">
      {item.major && <span className="news-mark news-mark-major" title="Major: priority 1 on the wire">MAJOR</span>}
      {item.claim && <span className="news-mark news-mark-claim" title="Claim: the source's statement, not the wire's">CLAIM</span>}
    </span>
  )
}

function ItemRow({ item }: { item: NewsItemDto }) {
  return (
    <div className={`event-row news-row${item.major ? ' news-row-major' : ''}`}>
      <div className="event-head">
        <span className="news-headline">{item.headline}</span>
        <Marks item={item} />
      </div>
      <div className="event-meta">
        <span>{formatWhen(item.utc)}</span>
        <SourceCell item={item} />
        <span>#{item.id}</span>
      </div>
      <div className="event-meta news-operator">
        <span className="news-key">{item.storyKey}</span>
        <span>{item.kind}{item.stage > 0 ? ` stage ${item.stage}` : ''}</span>
        <span>score {item.score.toFixed(2)}</span>
        {item.fact && <span className="news-fact">{item.fact}</span>}
      </div>
    </div>
  )
}

function StoriesTable({ stories }: { stories: NewsStoryDto[] }) {
  if (stories.length === 0)
    return <div className="empty-msg">No open stories.</div>
  return (
    <table className="data-table">
      <thead>
        <tr>
          <th>Story</th>
          <th>Stage</th>
          <th>Opened</th>
          <th>Last published</th>
          <th>Momentum</th>
        </tr>
      </thead>
      <tbody>
        {stories.map(s => (
          <tr key={s.key}>
            <td className="news-key">{s.key}</td>
            <td>{s.stage}</td>
            <td>{formatWhen(s.openedUtc)}</td>
            <td>{formatWhen(s.lastPublishedUtc)}</td>
            <td>{s.lastMomentumClass ?? '-'}</td>
          </tr>
        ))}
      </tbody>
    </table>
  )
}

export default function NewsView() {
  const [news, setNews] = useState<NewsSnapshotDto | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let live = true
    const load = () => fetchNews()
      .then(n => { if (live) { setNews(n); setError(null) } })
      .catch(e => { if (live) setError(String(e?.message ?? e)) })
    load()
    const t = setInterval(load, POLL_MS)
    return () => { live = false; clearInterval(t) }
  }, [])

  if (!news) {
    return <div className="bank-view-empty">{error ? `News unavailable: ${error}` : 'Loading news...'}</div>
  }

  return (
    <div className="bank-view">
      {error && <div className="news-error">Last poll failed: {error}</div>}
      {news.readError && <div className="news-error">{news.readError}</div>}

      <div className="bank-grid">
        <section className="bank-section">
          <div className="section-title">Broadcast Budget</div>
          <div className="kv-list">
            <div className="kv-row">
              <span className="kv-label">Tokens now</span>
              <span className="kv-value">{formatLevel(news.bucketLevelNow)} / {news.bucketCapacity}</span>
            </div>
            <div className="kv-row">
              <span className="kv-label">Stored level</span>
              <span className="kv-value">
                {formatLevel(news.bucketLevel)}
                <span className="kv-sub"> at {formatWhen(news.bucketRefillUtc)}</span>
              </span>
            </div>
            <div className="kv-row">
              <span className="kv-label">Refill</span>
              <span className="kv-value">{news.bucketPerHour} / hour</span>
            </div>
            <div className="kv-row">
              <span className="kv-label">Published (seq)</span>
              <span className="kv-value">{news.seq}</span>
            </div>
          </div>
        </section>

        <section className="bank-section">
          <div className="section-title">Open Stories ({news.openStories.length})</div>
          <StoriesTable stories={news.openStories} />
        </section>
      </div>

      <section className="bank-section">
        <div className="section-title">Broadcasts ({news.items.length}, newest first)</div>
        {news.items.length === 0 ? (
          <div className="empty-msg">
            {news.filePresent ? 'Nothing published yet.' : 'No news.json yet: the desk has not saved.'}
          </div>
        ) : (
          <div className="event-log">
            {news.items.map(item => <ItemRow key={item.id} item={item} />)}
          </div>
        )}
      </section>
    </div>
  )
}
