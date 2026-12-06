import { useCallback, useEffect, useRef, useState } from 'react';
import { api, setReauthHandler, type LoginKind } from './api';
import { tr } from './i18n';
import { ErrorBox, Field, Modal, useAction } from './ui';
import { getPasskey, passkeyError } from './webauthn';

/**
 * Erneute Bestätigung vor kritischen Aktionen (Benutzer, Rollen, API-Schlüssel, Anmeldeverfahren …).
 * Liegt die Anmeldung länger als 15 Minuten zurück, fragt der Server nach; dieser Dialog bestätigt mit der
 * Anmeldemethode des Kontos und lässt die Aktion danach automatisch wiederholen.
 */
export function ReauthDialog({ loginKind }: { loginKind?: LoginKind }) {
  const [open, setOpen] = useState(false);
  const resolver = useRef<((ok: boolean) => void) | null>(null);
  const action = useAction();
  const [em, setEm] = useState({ password: '', code: '' });

  useEffect(() => {
    setReauthHandler(() => new Promise<boolean>((resolve) => {
      resolver.current?.(false);
      resolver.current = resolve;
      action.setError(undefined);
      setEm({ password: '', code: '' });
      setOpen(true);
    }));
    return () => setReauthHandler(null);
  }, []); // eslint-disable-line react-hooks/exhaustive-deps -- Handler nur einmal registrieren

  const finish = useCallback((ok: boolean) => {
    setOpen(false);
    resolver.current?.(ok);
    resolver.current = null;
  }, []);

  if (!open) return null;

  const passkey = () => action.run(async () => {
    const { requestId, options } = await api.post<{ requestId: string; options: Record<string, unknown> }>('/api/me/reauth/passkey/options');
    let response;
    try { response = await getPasskey(options); } catch (e) { throw new Error(passkeyError(e), { cause: e }); }
    await api.post('/api/me/reauth/passkey', { requestId, response });
    finish(true);
  });
  const emergency = () => action.run(async () => {
    await api.post('/api/me/reauth/emergency', em);
    finish(true);
  });
  // Microsoft-Anmeldung verlässt die Seite; die Aktion danach bitte noch einmal ausführen.
  const entraUrl = '/auth/login?reauth=true&returnUrl=' + encodeURIComponent(window.location.pathname + window.location.search);

  return (
    <Modal title={tr("Aktion bestätigen")} onClose={() => finish(false)}
      footer={<>
        <button onClick={() => finish(false)}>{tr("Abbrechen")}</button>
        {loginKind === 'Local' && <button className="primary" disabled={action.busy} onClick={passkey}>{tr("Mit Passkey bestätigen")}</button>}
        {loginKind === 'Emergency' && <button className="primary" disabled={action.busy || !em.password || !em.code} onClick={emergency}>{tr("Bestätigen")}</button>}
        {(loginKind === 'Entra' || !loginKind) && <a className="btn primary" href={entraUrl}>{tr("Mit Microsoft bestätigen")}</a>}
      </>}>
      <p>{tr("Für diese Aktion ist eine frische Anmeldung nötig, damit eine offen gelassene oder gestohlene Sitzung allein nicht reicht.")}</p>
      {loginKind === 'Entra' || !loginKind
        ? <p className="small muted">{tr("Sie werden zu Microsoft weitergeleitet und kommen danach auf diese Seite zurück. Führen Sie die Aktion dann bitte noch einmal aus.")}</p>
        : loginKind === 'Emergency'
          ? <form onSubmit={(e) => { e.preventDefault(); void emergency(); }}>
              <Field label={tr("Passwort")}><input type="password" autoComplete="current-password" value={em.password} onChange={(e) => setEm({ ...em, password: e.target.value })} autoFocus /></Field>
              <Field label={tr("Code aus der Authenticator-App")}><input inputMode="numeric" autoComplete="one-time-code" value={em.code} onChange={(e) => setEm({ ...em, code: e.target.value })} /></Field>
              <button type="submit" hidden />
            </form>
          : <p className="small muted">{tr("Bitte stecken Sie Ihren Sicherheitsschlüssel ein und berühren Sie ihn, wenn er blinkt.")}</p>}
      <ErrorBox error={action.error} />
    </Modal>
  );
}
