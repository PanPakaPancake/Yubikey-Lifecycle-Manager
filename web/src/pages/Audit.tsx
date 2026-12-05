import { useEffect, useState } from 'react';
import { Link } from 'react-router';
import { api, fmtDate, type AuditEntry } from '../api';
import { useAuth } from '../auth';
import { Card, download, Empty, ErrorBox, Info, LiveSearchInput, PageHeader, useAction, useApi } from '../ui';
import { useToast } from '../feedback';
import { useTenant } from '../tenant';
import { tr } from '../i18n';

type VerifyResult = { valid: boolean; checkedEntries: number; brokenAt?: number; anchorValid?: boolean | null; lastAnchorAt?: string | null };

/** Einträge des gewählten Tenants oder (ohne Auswahl) alle Einträge inkl. plattformweiter Ereignisse. */
export default function AuditPage() {
  const { me } = useAuth();
  const ctx = useTenant();
  const tenantId = ctx.tenantId;
  useEffect(() => setOlder([]), [tenantId]);
  const [action, setAction] = useState('');
  const [q, setQ] = useState('');
  const [older, setOlder] = useState<AuditEntry[]>([]);
  const [verify, setVerify] = useState<VerifyResult>();
  const [anchorSeq, setAnchorSeq] = useState('');
  const [anchorHash, setAnchorHash] = useState('');
  const act = useAction();
  const toast = useToast();

  const qs = new URLSearchParams();
  if (tenantId) qs.set('tenantId', tenantId);
  if (action) qs.set('action', action);
  if (q) qs.set('q', q);
  qs.set('take', '100');
  const { data, error, loading } = useApi<AuditEntry[]>('/api/audit?' + qs.toString(), [qs.toString()]);
  const rows = [...(data ?? []), ...older];

  const loadMore = () => act.run(async () => {
    const last = rows[rows.length - 1];
    const next = new URLSearchParams(qs);
    next.set('before', String(last.sequence));
    const more = await api.get<AuditEntry[]>('/api/audit?' + next.toString());
    setOlder((o) => [...o, ...more]);
  });
  const resetFilters = (fn: () => void) => { setOlder([]); fn(); };
  const doVerify = (withAnchor = false) => act.run(async () => {
    const p = new URLSearchParams();
    if (withAnchor) { p.set('anchorSequence', anchorSeq.trim().replace(/^#/, '')); p.set('anchorHash', anchorHash.trim()); }
    const r = await api.get<VerifyResult>('/api/audit/verify' + (withAnchor ? '?' + p.toString() : ''));
    setVerify(r);
    if (r.valid && r.anchorValid !== false) toast.ok(tr("Die Kette ist intakt ({checkedEntries} Einträge geprüft).", { checkedEntries: r.checkedEntries }));
  });
  const exportQs = tenantId ? '?tenantId=' + tenantId : '';

  return (
    <>
      <PageHeader
        title={tr("Audit-Log")}
        subtitle={tr("Jede Aktion wird unveränderbar protokolliert (Hash-Kette).")}
        actions={<>
          {me.user?.allTenants && <button disabled={act.busy} onClick={() => doVerify()}>{tr("Integrität prüfen")}</button>}
          <button onClick={() => download('/api/audit/export.csv' + exportQs)}>{tr("Export (CSV)")}</button>
        </>}
      />
      {verify && !verify.valid && (
        <Info tone="error">{tr("Die Kette ist ab Eintrag {brokenAt} verändert worden! ({checkedEntries} Einträge geprüft)", { brokenAt: verify.brokenAt, checkedEntries: verify.checkedEntries })}</Info>)}
      {verify?.anchorValid === false && (
        <Info tone="error">{tr("Der Anker passt nicht: Eintrag {sequence} hat heute einen anderen Hash als im aufbewahrten Anker oder fehlt. Das Audit-Log wurde nachträglich umgeschrieben.", { sequence: anchorSeq.trim() })}</Info>)}
      {verify?.anchorValid === true && verify.valid && <Info tone="ok">{tr("Der Anker passt: Eintrag {sequence} ist unverändert.", { sequence: anchorSeq.trim() })}</Info>}
      {me.user?.allTenants && (
        <details className="small" style={{ marginBottom: 12 }}>
          <summary>{tr("Mit einem Anker von außen prüfen")}</summary>
          <p className="muted">{tr("Die Prüfung oben erkennt Änderungen an einzelnen Einträgen. Wer Zugriff auf die Datenbank hat, könnte die ganze Kette aber neu berechnen. Dagegen hilft ein Anker: Einmal täglich hält die Plattform Nummer und Hash des letzten Eintrags fest und schickt sie als Ereignis „Audit-Log-Anker“ an Webhooks oder Mail-Alarme. Einen dort aufbewahrten Anker hier eintragen: Passt er nicht mehr, wurde das Log umgeschrieben.")}{verify?.lastAnchorAt && <> {tr("Letzter Anker: {at}.", { at: fmtDate(verify.lastAnchorAt) })}</>}</p>
          <div className="toolbar">
            <input value={anchorSeq} onChange={(e) => setAnchorSeq(e.target.value)} placeholder={tr("Eintrag (sequence)")} aria-label={tr("Eintrag (sequence)")} inputMode="numeric" style={{ width: 160 }} />
            <input value={anchorHash} onChange={(e) => setAnchorHash(e.target.value)} placeholder={tr("Hash")} aria-label={tr("Hash")} style={{ flex: 1, minWidth: 240 }} />
            <button disabled={act.busy || !/^#?\d+$/.test(anchorSeq.trim()) || anchorHash.trim().length < 16} onClick={() => doVerify(true)}>{tr("Anker prüfen")}</button>
          </div>
        </details>)}
      <div className="toolbar">
        <select value={action} onChange={(e) => resetFilters(() => setAction(e.target.value))} aria-label={tr("Aktion")}>
          <option value="">{tr("Alle Aktionen")}</option>
          <option value="key.">{tr("Keys")}</option>
          <option value="pin_letter.">{tr("PIN-Briefe")}</option>
          <option value="tenant.">{tr("Tenants")}</option>
          <option value="sync.">{tr("Synchronisation")}</option>
          <option value="profile.">{tr("Profile")}</option>
          <option value="auth.">{tr("Anmeldungen")}</option>
          <option value="user.">{tr("Benutzer")}</option>
          <option value="fields.">{tr("Zusatzfelder")}</option>
          <option value="agent.">{tr("Agents")}</option>
          <option value="apikey.">{tr("API-Schlüssel")}</option>
          <option value="export.">{tr("Exporte")}</option>
          <option value="setup.">{tr("Einrichtung")}</option>
          <option value="audit.">{tr("Audit-Log-Anker")}</option>
        </select>
        <LiveSearchInput value={q} onSearch={(v) => resetFilters(() => setQ(v))} placeholder={tr("Person oder Ziel …")} busy={loading} />
      </div>
      <ErrorBox error={error ?? act.error} />
      {data && rows.length === 0 && <Empty>{tr("Keine Einträge.")}</Empty>}
      {rows.length > 0 && (
        <Card className="table-wrap">
          <table>
            <thead><tr><th>#</th><th>{tr("Zeitpunkt")}</th><th>{tr("Wer")}</th><th>{tr("Aktion")}</th><th>{tr("Ziel")}</th><th>{tr("Details")}</th></tr></thead>
            <tbody>
              {rows.map((a) => (
                <tr key={a.sequence}>
                  <td className="small muted">{a.sequence}</td>
                  <td className="small" style={{ whiteSpace: 'nowrap' }}>{fmtDate(a.timestamp)}</td>
                  <td>{a.actorName ?? a.actorType}<div className="small muted">{a.actorType !== 'User' ? a.actorType : a.ipAddress}</div></td>
                  <td><code>{a.action}</code></td>
                  <td>{a.keyId ? <Link to={'/keys/' + a.keyId}>{a.target ?? 'Key'}</Link> : a.target}</td>
                  <td className="small mono" style={{ maxWidth: 420, wordBreak: 'break-word' }}>{a.details}</td>
                </tr>
              ))}
            </tbody>
          </table>
          {data && data.length === 100 && <div style={{ textAlign: 'center', marginTop: 12 }}><button disabled={act.busy} onClick={loadMore}>{tr("Ältere laden")}</button></div>}
        </Card>
      )}
    </>
  );
}
