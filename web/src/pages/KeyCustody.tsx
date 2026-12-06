import { useState } from 'react';
import { api, fmtDate, type YubiKey } from '../api';
import { useToast } from '../feedback';
import { Icon } from '../icons';
import { tr } from '../i18n';
import { Badge, ErrorBox, Field, Modal, useAction, useApi } from '../ui';

interface Confirmation { id: string; createdAt: string; expiresAt: string; createdByName?: string; answeredAt?: string; present?: boolean; comment?: string }

/** Bestandsbestätigung eines geteilten oder Breakglass-Keys: Link für den Verwahrer erzeugen oder selbst bestätigen. */
export function CustodyModal({ keyItem, onClose, onChanged }: { keyItem: YubiKey; onClose: () => void; onChanged: () => void }) {
  const toast = useToast();
  const { busy, error, run } = useAction();
  const { data: history, reload } = useApi<Confirmation[]>(`/api/keys/${keyItem.id}/confirmations`, [keyItem.id]);
  const looksLikeMail = /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(keyItem.custodian?.trim() ?? '');
  const [sendTo, setSendTo] = useState(looksLikeMail ? keyItem.custodian!.trim() : '');
  const [link, setLink] = useState<{ url: string; expiresAt: string; mailed: boolean }>();
  const [note, setNote] = useState('');

  const createLink = (mail: boolean) => run(async () => {
    const r = await api.post<{ url: string; expiresAt: string; mailed: boolean }>(`/api/keys/${keyItem.id}/confirmations`, { sendTo: mail ? sendTo.trim() : null });
    setLink(r);
    reload();
    if (r.mailed) toast.ok(tr("Link an {to} geschickt.", { to: sendTo.trim() }));
  });
  const confirmSelf = () => run(async () => {
    await api.post(`/api/keys/${keyItem.id}/custody-confirmed`, { note: note.trim() || null });
    toast.ok(tr("Bestand bestätigt."));
    onChanged();
    onClose();
  });

  return (
    <Modal title={tr("Bestand bestätigen")} onClose={onClose} footer={<button type="button" onClick={onClose}>{tr("Schließen")}</button>}>
      <p className="muted">{keyItem.custodianConfirmedAt
        ? tr("Zuletzt bestätigt am {d}.", { d: fmtDate(keyItem.custodianConfirmedAt) })
        : tr("Für diesen Key gibt es noch keine Bestätigung.")}</p>

      <h4>{tr("Verwahrer fragen")}</h4>
      <p className="small muted">{tr("Der Verwahrer öffnet den Link ohne Anmeldung und bestätigt, dass der Key noch da ist, oder meldet ihn als fehlend. Der Link gilt 14 Tage; ein neuer Link ersetzt den alten. Er funktioniert nur dort, wo die Plattform erreichbar ist.")}</p>
      <Field label={tr("E-Mail des Verwahrers (optional)")} hint={tr("Mit Adresse schickt die Plattform den Link per Mail (Mailserver aus „Benachrichtigungen“). Ohne Adresse den Link kopieren und selbst weitergeben.")}>
        <input type="email" value={sendTo} onChange={(e) => setSendTo(e.target.value)} placeholder="name@firma.de" />
      </Field>
      <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
        <button type="button" disabled={busy} onClick={() => createLink(false)}><Icon name="share" size={16} />{tr("Link erzeugen")}</button>
        <button type="button" className="primary" disabled={busy || !sendTo.trim()} onClick={() => createLink(true)}><Icon name="bell" size={16} />{tr("Per Mail senden")}</button>
      </div>
      {link && (
        <div className="alert ok" style={{ marginTop: 12 }}>
          <div className="small">{tr("Gültig bis {d}", { d: fmtDate(link.expiresAt) })}</div>
          <div style={{ display: 'flex', gap: 8, alignItems: 'center' }}>
            <code style={{ wordBreak: 'break-all' }}>{link.url}</code>
            <button type="button" className="icon-btn" aria-label={tr("Kopieren")} onClick={async () => { await navigator.clipboard.writeText(link.url); toast.ok(tr("Kopiert.")); }}><Icon name="copy" size={16} /></button>
          </div>
        </div>
      )}

      <h4 style={{ marginTop: 20 }}>{tr("Selbst gesehen")}</h4>
      <Field label={tr("Notiz (optional)")}><input value={note} onChange={(e) => setNote(e.target.value)} placeholder={tr("z. B. beim Tresor-Rundgang geprüft")} /></Field>
      <button type="button" disabled={busy} onClick={confirmSelf}><Icon name="check" size={16} />{tr("Key ist vorhanden")}</button>
      <ErrorBox error={error} />

      {history && history.length > 0 && (
        <>
          <h4 style={{ marginTop: 20 }}>{tr("Bisherige Links")}</h4>
          <table className="small"><tbody>
            {history.map((c) => (
              <tr key={c.id}>
                <td>{fmtDate(c.createdAt)}{c.createdByName && <span className="muted"> · {c.createdByName}</span>}</td>
                <td>{c.answeredAt
                  ? (c.present ? <Badge tone="ok">{tr("vorhanden")}</Badge> : <Badge tone="error">{tr("fehlt")}</Badge>)
                  : new Date(c.expiresAt) < new Date() ? <Badge>{tr("abgelaufen")}</Badge> : <Badge tone="info">{tr("offen")}</Badge>}
                  {c.comment && <div className="muted">{c.comment}</div>}</td>
              </tr>
            ))}
          </tbody></table>
        </>
      )}
    </Modal>
  );
}
