import { useEffect, useState } from 'react';
import { api, fmtDate } from '../api';
import { ErrorBox, Field, Spinner, useAction } from '../ui';
import { LanguageToggle } from '../language';
import { tr } from '../i18n';

type Info = {
  organization?: string; tenantName?: string; serialNumber?: number; model?: string; formFactor?: string; usage: string; custodian?: string;
  expiresAt: string; answeredAt?: string; present?: boolean;
};

/** Öffentliche Seite für Verwahrer: bestätigen, dass ein geteilter oder Breakglass-Key noch vorhanden ist (Link aus der Plattform). */
export default function CustodyConfirmPage() {
  const token = window.location.hash.slice(1);
  const [info, setInfo] = useState<Info>();
  const [loadError, setLoadError] = useState<string>();
  const [comment, setComment] = useState('');
  const { busy, error, run } = useAction();
  useEffect(() => {
    if (!token) return;
    api.get<Info>(`/api/key-confirmations/${encodeURIComponent(token)}`).then(setInfo)
      .catch(() => setLoadError(tr("Der Link ist ungültig oder abgelaufen. Bitte wenden Sie sich an Ihre IT.")));
  }, [token]);

  const answer = (present: boolean) => run(async () => {
    const r = await api.post<{ answeredAt: string; present: boolean }>(`/api/key-confirmations/${encodeURIComponent(token)}`, { present, comment: comment.trim() || null });
    setInfo((i) => i && { ...i, answeredAt: r.answeredAt, present: r.present });
  });

  const usage = info?.usage === 'Breakglass' ? tr("Notfall-Key (Breakglass)") : tr("geteilter Key");
  return (
    <div className="center-page">
      <div className="login-card card" style={{ maxWidth: 520 }}>
        <div className="brand" style={{ justifyContent: 'space-between' }}>
          <span style={{ display: 'flex', alignItems: 'center', gap: 10 }}>
            <svg width="36" height="36" viewBox="0 0 32 32" aria-hidden><rect x="21" y="12" width="9" height="8" fill="#b8bec7" /><rect className="brand-body" x="2" y="8" width="22" height="16" rx="6" /><circle cx="11" cy="16" r="5" fill="#d4a52a" /></svg>
            <span>{tr("Bestand bestätigen")}</span>
          </span>
          <LanguageToggle />
        </div>
        {!token && <ErrorBox error={tr("Im Link fehlt der Code. Bitte den vollständigen Link aus der Nachricht öffnen.")} />}
        <ErrorBox error={loadError} />
        {token && !info && !loadError && <Spinner />}
        {info && (
          <>
            <p>{tr("Sie verwahren für {tenant} einen YubiKey ({usage}):", { tenant: info.tenantName ?? info.organization ?? '', usage })}</p>
            <table><tbody>
              <tr><th>{tr("Seriennummer")}</th><td><strong>{info.serialNumber ?? '–'}</strong></td></tr>
              <tr><th>{tr("Modell")}</th><td>{info.model ?? '–'}</td></tr>
              {info.custodian && <tr><th>{tr("Verwahrer")}</th><td>{info.custodian}</td></tr>}
            </tbody></table>
            {info.answeredAt ? (
              <div className={'alert ' + (info.present ? 'ok' : 'warn')} style={{ marginTop: 16 }}>
                {info.present
                  ? tr("Danke, Sie haben am {d} bestätigt, dass der Key vorhanden ist.", { d: fmtDate(info.answeredAt) })
                  : tr("Sie haben am {d} gemeldet, dass der Key fehlt. Die IT kümmert sich darum und meldet sich bei Ihnen.", { d: fmtDate(info.answeredAt) })}
              </div>
            ) : (
              <>
                <p className="muted">{tr("Bitte prüfen Sie, ob der Key mit dieser Seriennummer noch an seinem Aufbewahrungsort liegt. Die Seriennummer steht auf der Rückseite des Keys.")}</p>
                <Field label={tr("Anmerkung (optional)")}><textarea rows={2} maxLength={500} value={comment} onChange={(e) => setComment(e.target.value)} /></Field>
                <div style={{ display: 'flex', gap: 10, flexWrap: 'wrap' }}>
                  <button className="primary" disabled={busy} onClick={() => answer(true)}>{tr("Ja, der Key ist vorhanden")}</button>
                  <button className="danger" disabled={busy} onClick={() => answer(false)}>{tr("Nein, der Key fehlt")}</button>
                </div>
                <p className="small muted" style={{ marginTop: 12 }}>{tr("Der Link gilt bis {d}.", { d: fmtDate(info.expiresAt, false) })}</p>
                <ErrorBox error={error} />
              </>
            )}
          </>
        )}
      </div>
    </div>
  );
}
