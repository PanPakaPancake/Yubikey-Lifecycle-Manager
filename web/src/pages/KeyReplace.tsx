import { useState } from 'react';
import { Link } from 'react-router';
import { api, lockReasons, type Registration, type YubiKey } from '../api';
import { useCan } from '../auth';
import { useToast } from '../feedback';
import { Icon } from '../icons';
import { tr } from '../i18n';
import { ErrorBox, Field, Info, Modal, useAction } from '../ui';
import '../passkey.css';
import '../rollout.css';

interface TapResult { userId: string; upn: string; displayName?: string | null; pass?: string | null; lifetimeInMinutes?: number | null; isUsableOnce?: boolean | null; error?: string | null }

interface Outcome { locked: boolean; retired: boolean; retireError?: string; taps: TapResult[]; tapError?: string }

/**
 * Assistent „Key verloren oder defekt“: sperrt den Key (Passkeys in Entra weg), mustert ihn auf Wunsch gleich aus,
 * erzeugt auf Wunsch einen befristeten Zugriffspass (TAP) und führt danach zur Registrierung des Ersatz-Keys.
 * Alle Schritte nutzen die vorhandenen Endpunkte und stehen dadurch einzeln im Audit-Log.
 */
export function ReplaceKeyModal({ keyItem, approvalId, onClose, onChanged }: { keyItem: YubiKey; approvalId?: string; onClose: () => void; onChanged: () => void }) {
  const can = useCan();
  const toast = useToast();
  const { busy, error, run } = useAction();
  const people = uniquePeople(keyItem.registrations.filter((r) => !r.removedAt));
  const [reason, setReason] = useState<'Lost' | 'Defective' | 'Stolen'>('Lost');
  const [note, setNote] = useState('');
  const canRetire = can('RetireKeys');
  const canTap = can('IssueTemporaryAccessPass') && !!keyItem.tenantId && people.length > 0;
  const [retire, setRetire] = useState(canRetire);
  const [tap, setTap] = useState(canTap);
  const [outcome, setOutcome] = useState<Outcome>();

  const submit = () => run(async () => {
    await api.post<YubiKey>(`/api/keys/${keyItem.id}/lock`, { reason, note: note.trim() || null, approvalId });
    const result: Outcome = { locked: true, retired: false, taps: [] };
    // Sperren ist erledigt; spätere Fehler zeigen wir im Ergebnis an, statt den ganzen Ablauf als gescheitert zu melden.
    if (retire) {
      try {
        await api.post(`/api/keys/${keyItem.id}/retire`, { note: tr("Ersetzt ({n})", { n: lockReasons[reason] }), toPartnerStock: false });
        result.retired = true;
      } catch (e) { result.retireError = (e as Error).message; }
    }
    if (tap && canTap) {
      try {
        result.taps = await api.post<TapResult[]>(`/api/tenants/${keyItem.tenantId}/rollout/taps`, { userIds: people.map((p) => p.entraUserId), replaceExisting: true });
      } catch (e) { result.tapError = (e as Error).message; }
    }
    setOutcome(result);
    onChanged();
    toast.ok(tr("Key gesperrt."));
  });

  if (outcome) {
    const first = people[0];
    const registerLink = `/register?tenantId=${keyItem.tenantId}` + (first ? `&q=${encodeURIComponent(first.userPrincipalName)}` : '');
    return (
      <Modal title={tr("Ersatz-Key vorbereiten")} onClose={onClose} footer={<>
        <button type="button" onClick={onClose}>{tr("Schließen")}</button>
        {can('RegisterKeys') && keyItem.tenantId && <Link className="btn primary" to={registerLink} onClick={onClose}><Icon name="key" size={16} />{tr("Ersatz-Key registrieren")}</Link>}
      </>}>
        <ul className="replace-steps">
          <li className="done"><Icon name="check" size={16} />{tr("Key gesperrt, die Passkeys in Entra ID sind entfernt.")}</li>
          {retire && (outcome.retired
            ? <li className="done"><Icon name="check" size={16} />{tr("Alter Key ausgemustert.")}</li>
            : <li className="failed"><Icon name="alert" size={16} />{tr("Ausmustern fehlgeschlagen: {e}", { e: outcome.retireError ?? '' })}</li>)}
          {outcome.tapError && <li className="failed"><Icon name="alert" size={16} />{tr("TAP fehlgeschlagen: {e}", { e: outcome.tapError })}</li>}
        </ul>
        {outcome.taps.length > 0 && (
          <>
            <div className="pk-note"><Icon name="alert" size={18} /><div><strong>{tr("Die Codes werden nur jetzt angezeigt.")}</strong> {tr("Die Plattform speichert sie nicht. Bitte direkt weitergeben oder sicher ablegen.")}</div></div>
            <ul className="ro-taps">
              {outcome.taps.map((t) => (
                <li key={t.userId} className={t.pass ? '' : 'failed'}>
                  <div><strong>{t.displayName ?? t.upn}</strong><div className="small muted">{t.upn}</div></div>
                  {t.pass
                    ? <><code className="ro-tap-code">{t.pass}</code>
                      <button type="button" className="icon-btn" aria-label={tr("Kopieren")} onClick={async () => { await navigator.clipboard.writeText(t.pass!); toast.ok(tr("Kopiert.")); }}><Icon name="copy" size={16} /></button></>
                    : <span className="ro-tap-error">{t.error}</span>}
                </li>
              ))}
            </ul>
          </>
        )}
        <p className="muted">{people.length > 0
          ? tr("Nächster Schritt: Ersatz-Key für {name} registrieren. Mit dem TAP kann sich die Person bis dahin anmelden.", { name: people.map((p) => p.userDisplayName ?? p.userPrincipalName).join(', ') })
          : tr("Nächster Schritt: Ersatz-Key registrieren.")}</p>
      </Modal>
    );
  }

  return (
    <Modal title={tr("Key verloren oder defekt")} onClose={onClose} footer={<>
      <button type="button" onClick={onClose}>{tr("Abbrechen")}</button>
      <button type="button" className="danger" disabled={busy} onClick={submit}>{busy ? tr("Wird ausgeführt …") : tr("Sperren und weiter")}</button>
    </>}>
      <p className="muted">{tr("Der Assistent erledigt die nötigen Schritte nacheinander: Key sperren, alten Key ausmustern, Überbrückung per TAP und danach den Ersatz-Key registrieren.")}</p>
      {people.length > 0 && <p><strong>{tr("Betroffen:")}</strong> {people.map((p) => p.userDisplayName ? `${p.userDisplayName} (${p.userPrincipalName})` : p.userPrincipalName).join(', ')}</p>}
      <Field label={tr("Was ist passiert?")}>
        <div className="segmented">
          {(['Lost', 'Defective', 'Stolen'] as const).map((r) => <button key={r} type="button" className={reason === r ? 'on' : ''} onClick={() => setReason(r)}>{lockReasons[r]}</button>)}
        </div>
      </Field>
      <Field label={tr("Notiz (optional)")}><textarea value={note} onChange={(e) => setNote(e.target.value)} rows={2} /></Field>
      <Info tone="warn">{tr("Die Passkeys dieses Keys werden sofort in Entra ID entfernt.")}</Info>
      {canRetire && <label className="check"><input type="checkbox" checked={retire} onChange={(e) => setRetire(e.target.checked)} />
        <span>{tr("Alten Key gleich ausmustern")} <span className="muted small">{reason === 'Defective' ? tr("(nicht anhaken, wenn der Key noch geprüft oder zurückgesetzt werden soll)") : tr("(er taucht dann nicht mehr als offener Vorgang auf)")}</span></span></label>}
      {canTap && <label className="check"><input type="checkbox" checked={tap} onChange={(e) => setTap(e.target.checked)} />
        <span>{tr("Befristeten Zugriffspass (TAP) erzeugen")} <span className="muted small">{tr("(Standardlaufzeit laut Tenant-Richtlinie, damit sich die Person bis zum Ersatz-Key anmelden kann)")}</span></span></label>}
      <ErrorBox error={error} />
    </Modal>
  );
}

function uniquePeople(regs: Registration[]) {
  const seen = new Set<string>();
  return regs.filter((r) => !seen.has(r.entraUserId) && seen.add(r.entraUserId));
}
