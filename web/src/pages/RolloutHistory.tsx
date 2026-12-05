import { useState, type MouseEvent } from 'react';
import { fmtDate } from '../api';
import { Empty, useApi } from '../ui';
import { tr } from '../i18n';

export interface RolloutDay {
  day: string; users: number; securityKey: number; otherPasskey: number; classicMfa: number; noMfa: number; activeKeys: number;
  targetDefined: boolean; phishingResistantPercent: number | null; securityKeyPercent: number | null;
}

const ranges = [{ days: 30, label: '30 T' }, { days: 90, label: '90 T' }, { days: 365, label: '1 J' }];

/**
 * Verlauf der Rollout-Übersicht aus den täglich gespeicherten Werten: eine Linie (Anteil phishingresistent),
 * mit Fadenkreuz und Wert beim Überfahren, umschaltbar auf eine Tabelle.
 */
export function RolloutHistory({ tenantId }: { tenantId: string }) {
  const [days, setDays] = useState(90);
  const [table, setTable] = useState(false);
  const { data } = useApi<RolloutDay[]>(`/api/tenants/${tenantId}/rollout/history?days=${days}`, [tenantId, days]);
  const points = (data ?? []).filter((d) => d.phishingResistantPercent !== null);
  return (
    <section className="card ro-history">
      <div className="card-head">
        <h2>{tr("Verlauf: Anteil mit Passkey")}</h2>
        <div className="segmented" role="group" aria-label={tr("Zeitraum")}>
          {ranges.map((r) => <button key={r.days} type="button" className={days === r.days ? 'on' : ''} onClick={() => setDays(r.days)}>{r.label}</button>)}
        </div>
      </div>
      {!data ? null : points.length < 2 ? (
        <Empty>{tr("Die Plattform speichert einmal am Tag den Stand. Ab dem zweiten Tag erscheint hier der Verlauf.")}</Empty>
      ) : table ? <HistoryTable rows={points} /> : <Chart rows={points} />}
      {points.length >= 2 && (
        <p className="small muted">
          {tr("Gezählt: aktive Mitglieder ohne Gäste, bei festgelegter Zielgruppe nur diese. Passkey heißt Sicherheitsschlüssel, Authenticator oder Windows Hello.")}{' '}
          <button type="button" className="link" onClick={() => setTable(!table)}>{table ? tr("Als Diagramm") : tr("Als Tabelle")}</button>
        </p>
      )}
    </section>
  );
}

function Chart({ rows }: { rows: RolloutDay[] }) {
  const [hover, setHover] = useState<number | null>(null);
  const W = 640, H = 180, left = 36, right = 8, top = 10, bottom = 22;
  const t0 = new Date(rows[0].day).getTime();
  const span = Math.max(1, new Date(rows[rows.length - 1].day).getTime() - t0);
  const x = (d: RolloutDay) => left + ((new Date(d.day).getTime() - t0) / span) * (W - left - right);
  const y = (p: number) => top + (1 - p / 100) * (H - top - bottom);
  const path = rows.map((d, i) => `${i ? 'L' : 'M'}${x(d).toFixed(1)},${y(d.phishingResistantPercent!).toFixed(1)}`).join(' ');
  const h = hover === null ? null : rows[hover];
  const onMove = (e: MouseEvent<SVGSVGElement>) => {
    const rect = e.currentTarget.getBoundingClientRect();
    const px = ((e.clientX - rect.left) / rect.width) * W;
    let best = 0;
    rows.forEach((d, i) => { if (Math.abs(x(d) - px) < Math.abs(x(rows[best]) - px)) best = i; });
    setHover(best);
  };
  const last = rows[rows.length - 1];
  return (
    <div className="ro-chart">
      <svg viewBox={`0 0 ${W} ${H}`} role="img" aria-label={tr("Anteil mit Passkey von {a} % auf {b} %", { a: rows[0].phishingResistantPercent ?? 0, b: last.phishingResistantPercent ?? 0 })}
        onMouseMove={onMove} onMouseLeave={() => setHover(null)}>
        {[0, 50, 100].map((p) => (
          <g key={p}>
            <line x1={left} x2={W - right} y1={y(p)} y2={y(p)} className="ro-chart-grid" />
            <text x={left - 6} y={y(p) + 4} textAnchor="end" className="ro-chart-axis">{p} %</text>
          </g>
        ))}
        <text x={left} y={H - 4} className="ro-chart-axis">{fmtDate(rows[0].day, false)}</text>
        <text x={W - right} y={H - 4} textAnchor="end" className="ro-chart-axis">{fmtDate(last.day, false)}</text>
        <path d={path} className="ro-chart-line" />
        {h && <>
          <line x1={x(h)} x2={x(h)} y1={top} y2={H - bottom} className="ro-chart-cross" />
          <circle cx={x(h)} cy={y(h.phishingResistantPercent!)} r={4.5} className="ro-chart-dot" />
        </>}
        {!h && <circle cx={x(last)} cy={y(last.phishingResistantPercent!)} r={4} className="ro-chart-dot" />}
      </svg>
      {h && (
        <div className="ro-chart-tip" style={{ left: `${(x(h) / W) * 100}%` }}>
          <strong>{fmtDate(h.day, false)}</strong>
          <div>{tr("{p} % mit Passkey ({n} von {t})", { p: h.phishingResistantPercent ?? 0, n: h.securityKey + h.otherPasskey, t: h.users })}</div>
          <div className="muted">{tr("davon {n} mit Sicherheitsschlüssel", { n: h.securityKey })}</div>
        </div>
      )}
    </div>
  );
}

function HistoryTable({ rows }: { rows: RolloutDay[] }) {
  return (
    <div className="table-wrap">
      <table>
        <thead><tr><th>{tr("Tag")}</th><th className="num">{tr("Personen")}</th><th className="num">{tr("Mit Passkey")}</th><th className="num">{tr("Sicherheitsschlüssel")}</th><th className="num">{tr("Nur klassische MFA")}</th><th className="num">{tr("Keine MFA")}</th></tr></thead>
        <tbody>
          {[...rows].reverse().map((d) => (
            <tr key={d.day}>
              <td>{fmtDate(d.day, false)}</td><td className="num">{d.users}</td>
              <td className="num">{d.phishingResistantPercent} %</td><td className="num">{d.securityKey}</td><td className="num">{d.classicMfa}</td><td className="num">{d.noMfa}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
