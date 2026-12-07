import { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useParams } from 'react-router';
import { api, ApiError, batchItemLabels, fmtDate, type AgentInfo, type Batch, type BatchItem, type BatchItemStatus, type Job, type KeyInfo, type Profile } from '../api';
import { Badge, Card, download, ErrorBox, Field, Info, Modal, PageHeader, Spinner, useAction, useApi, usePolling } from '../ui';
import { useTenant } from '../tenant';
import { JobProgress } from './KeyDetail';
import { canStartPreview, PreviewDetails, type Preview } from './Wizard';
import { BatchProgress, BatchStatusBadge, PersonSearch } from './Batches';
import { useConfirm } from '../feedback';
import { locale, tr } from '../i18n';
import { FixedPinOption, fixedPinProblem, fixedPinValue, noFixedPin, type FixedPinState } from '../fixedPin';

type NextResult =
  | { state: 'ready'; item: BatchItem; profileId: string; preview: Preview; key: KeyInfo }
  | { state: 'already_done'; item: BatchItem; key: KeyInfo }
  | { state: 'finished'; key: KeyInfo }
  | { state: 'no_match'; key: KeyInfo; message: string };

/**
 * Ablauf am Agent:
 *  waiting  – wartet auf einen (neuen) Key; sobald einer steckt, fragt der Server, für wen er ist
 *  confirm  – Prüfergebnis braucht eine Entscheidung (Profilabweichung, Reset, Key schon benutzt …)
 *  running  – Registrierung läuft
 *  blocked  – Key passt zu niemandem oder Fehler; wartet, bis ein anderer Key steckt
 */
type Phase = 'paused' | 'waiting' | 'confirm' | 'running' | 'blocked';

const itemTone: Record<BatchItemStatus, 'neutral' | 'info' | 'ok' | 'error' | 'warn'> = { Pending: 'neutral', Running: 'info', Done: 'ok', Failed: 'error', Skipped: 'warn' };

/** Auto-Start nur, wenn es nichts zu entscheiden gibt: Werkszustand, Profil passt, Person hat noch keinen Key. */
const canAutoStart = (p: Preview) =>
  p.violations.length === 0 && !p.resetPlanned && !p.key.pinIsSet && !p.inventoryKey?.activeRegistrations.length && p.userActiveKeys === 0;

export default function BatchRunPage() {
  const { id } = useParams();
  const { setTenantId } = useTenant();
  const { data: batch, error: loadError, reload, setData: setBatch } = useApi<Batch>('/api/batches/' + id, [id]);
  useEffect(() => { if (batch?.tenantId) setTenantId(batch.tenantId); }, [batch?.tenantId, setTenantId]);
  const { data: profiles } = useApi<Profile[]>(batch ? '/api/profiles?tenantId=' + batch.tenantId : null, [batch?.tenantId]);
  const { data: agents, reload: reloadAgents } = useApi<AgentInfo[]>('/api/agents');
  usePolling(reloadAgents, 1500);
  usePolling(reload, 5000, !!batch && batch.status === 'Open');

  const [agentId, setAgentId] = useState('');
  const online = agents?.filter((a) => a.online) ?? [];
  const agent = online.find((a) => a.id === agentId) ?? online[0];
  useEffect(() => { if (agent && agent.id !== agentId) setAgentId(agent.id); }, [agent, agentId]);

  const [phase, setPhase] = useState<Phase>('paused');
  const [auto, setAuto] = useState(true);
  const [current, setCurrent] = useState<Extract<NextResult, { state: 'ready' }>>();
  const [message, setMessage] = useState<{ tone: 'ok' | 'warn' | 'error' | 'info'; text: string; item?: BatchItem }>();
  const [overrides, setOverrides] = useState<string[]>([]);
  const [performReset, setPerformReset] = useState(false);
  // Feste PIN für den ganzen Durchlauf: bleibt nur im Browser und geht mit jeder Registrierung an den Server.
  const [fixedPin, setFixedPin] = useState<FixedPinState>(noFixedPin);
  const [job, setJob] = useState<Job>();
  const [forcedItem, setForcedItem] = useState<string>();
  const [adding, setAdding] = useState(false);
  const { busy, error, run, setError } = useAction();
  const confirm = useConfirm();
  // Serial of the key we already acted on; a new check starts only for another key or after re-plugging.
  const handled = useRef<number | null | undefined>(undefined);
  const checking = useRef(false);

  const pluggedSerial = agent?.key ? agent.key.serialNumber ?? null : undefined;
  useEffect(() => {
    if (pluggedSerial === undefined) handled.current = undefined;
  }, [pluggedSerial]);

  const register = useCallback(async (next: Extract<NextResult, { state: 'ready' }>, ov: string[], reset: boolean) => {
    const j = await api.post<Job>(`/api/batches/${id}/items/${next.item.id}/register`, {
      agentId: agent!.id, overrides: ov, performReset: reset, expectedSerialNumber: next.preview.key.serialNumber ?? null,
      fixedPin: fixedPinValue(fixedPin),
    });
    setJob(j);
    setPhase('running');
  }, [id, agent, fixedPin]);

  const check = useCallback(async (itemId?: string) => {
    if (!agent?.key || checking.current) return;
    checking.current = true;
    handled.current = agent.key.serialNumber ?? null;
    setError(undefined);
    setMessage(undefined);
    try {
      const next = await api.post<NextResult>(`/api/batches/${id}/next`, { agentId: agent.id, itemId: itemId ?? null });
      setForcedItem(undefined);
      if (next.state === 'ready') {
        setCurrent(next);
        setOverrides([]);
        setPerformReset(next.preview.resetPlanned);
        if (auto && canAutoStart(next.preview) && !fixedPinProblem(fixedPin, next.preview.key.minimumPinLength)) await register(next, [], false);
        else setPhase('confirm');
      } else if (next.state === 'already_done') {
        setMessage({ tone: 'ok', text: tr("Dieser Key ist bereits für {n} registriert. Bitte abziehen und den nächsten Key einstecken.", { n: next.item.userDisplayName ?? next.item.userPrincipalName }), item: next.item });
        setPhase('waiting');
      } else if (next.state === 'finished') {
        setMessage({ tone: 'ok', text: tr("Alle Personen im Stapel sind erledigt.") });
        setPhase('paused');
      } else {
        setMessage({ tone: 'warn', text: next.message });
        setPhase('blocked');
      }
    } catch (e) {
      setMessage({ tone: 'error', text: e instanceof ApiError || e instanceof Error ? e.message : String(e) });
      setPhase('blocked');
    } finally {
      checking.current = false;
    }
  }, [agent, id, auto, register, setError, fixedPin]);

  // Waiting: as soon as a key we have not handled yet is plugged in, find its person.
  useEffect(() => {
    if ((phase === 'waiting' || phase === 'blocked') && pluggedSerial !== undefined && pluggedSerial !== handled.current && !agent?.busy) void check(forcedItem);
  }, [phase, pluggedSerial, agent?.busy, check, forcedItem]);

  // Ask the tray app to show "insert key" while we wait.
  useEffect(() => {
    if (phase === 'waiting' && agent && !agent.key) void api.post(`/api/agents/${agent.id}/request-key`, {}).catch(() => undefined);
  }, [phase, agent?.id, agent?.key]); // eslint-disable-line react-hooks/exhaustive-deps

  usePolling(async () => {
    if (!job) return;
    const j = await api.get<Job>('/api/jobs/' + job.id);
    setJob(j);
    if (j.state === 'Running') return;
    const fresh = await api.get<Batch>('/api/batches/' + id);
    setBatch(fresh);
    const item = fresh.items.find((i) => i.id === current?.item.id);
    if (j.state === 'Succeeded') {
      setMessage({ tone: 'ok', text: tr("{n} ist registriert. Key abziehen, mit dem PIN-Brief zur Seite legen und den nächsten Key einstecken.", { n: item?.userDisplayName ?? item?.userPrincipalName }), item });
      setJob(undefined);
      setCurrent(undefined);
      setPhase(fresh.status === 'Open' ? 'waiting' : 'paused');
    } else {
      setPhase('confirm');
    }
  }, 1000, phase === 'running' && job?.state === 'Running');

  const itemAction = (item: BatchItem, action: 'skip' | 'requeue' | 'remove') => run(async () => {
    const url = `/api/batches/${id}/items/${item.id}` + (action === 'remove' ? '' : '/' + action);
    setBatch(action === 'remove' ? await api.del<Batch>(url) : await api.post<Batch>(url));
    if (current?.item.id === item.id && action === 'skip') { setCurrent(undefined); setJob(undefined); setPhase('waiting'); handled.current = undefined; }
  });

  const patchItem = (item: BatchItem, body: object) => run(async () => setBatch(await api.patch<Batch>(`/api/batches/${id}/items/${item.id}`, body)));

  const setStatus = (status: 'Completed' | 'Cancelled' | 'Open') => run(async () => {
    setBatch(await api.post<Batch>(`/api/batches/${id}/status`, { status }));
    setPhase('paused');
  });

  const registerNow = (item: BatchItem) => {
    setForcedItem(item.id);
    handled.current = undefined;
    setCurrent(undefined);
    setJob(undefined);
    setMessage({ tone: 'info', text: tr("Als Nächstes: {n}. Bitte den Key einstecken.", { n: item.userDisplayName ?? item.userPrincipalName }) });
    setPhase('waiting');
  };

  if (loadError) return <ErrorBox error={loadError} />;
  if (!batch) return <Spinner label={tr("Stapel wird geladen …")} />;

  const profileName = (pid?: string | null) => profiles?.find((p) => p.id === (pid ?? batch.defaultProfileId))?.name ?? '–';
  const nextUp = batch.items.find((i) => i.id === forcedItem) ?? batch.items.find((i) => i.status === 'Pending' && !i.expectedSerialNumber);
  const lettersReady = batch.items.filter((i) => i.pinLetterAvailable).length;
  const open = batch.status === 'Open';
  const running = phase === 'running' || batch.items.some((i) => i.status === 'Running');

  return (
    <>
      <PageHeader
        title={batch.name}
        subtitle={<>{tr("{n}angelegt {createdAt} von {createdByName} · Standardprofil {defaultProfileId} ·", { n: batch.source ? batch.source + ' · ' : '', createdAt: fmtDate(batch.createdAt), createdByName: batch.createdByName, defaultProfileId: profileName(batch.defaultProfileId) })} <BatchStatusBadge status={batch.status} /></>}
        actions={<>
          <Link className="btn" to="/batches">{tr("Alle Stapel")}</Link>
          <button disabled={lettersReady === 0} title={lettersReady === 0 ? tr("Keine PIN-Briefe mehr im Speicher") : undefined}
            onClick={() => download(`/api/batches/${id}/pin-letters`)}>{tr("Alle PIN-Briefe ({lettersReady})", { lettersReady })}</button>
        </>}
      />
      {batch.isRequest && (
        <Info>
          <strong>{batch.ticketId ? <>{tr("Anfrage aus Ticket")} {batch.ticketUrl ? <a href={batch.ticketUrl} target="_blank" rel="noreferrer">{batch.ticketId}</a> : batch.ticketId}</> : tr("Anfrage")}</strong>
          {batch.dueDate && <> · {tr("fällig {n}", { n: new Date(batch.dueDate).toLocaleDateString(locale()) })}</>}
          {batch.note && <div>{batch.note}</div>}
          <div className="small muted">{tr("Bekommt eine Person ihren Key auf anderem Weg (z. B. Einzelregistrierung), ist sie hier automatisch erledigt.")}</div>
        </Info>
      )}
      <Card>
        <BatchProgress counts={batch.counts} />
        <p className="small muted" style={{ marginBottom: 0 }}>
          {tr("PIN-Briefe liegen nur im Arbeitsspeicher, höchstens 4 Stunden und nur für den Admin, der registriert hat. Bitte zwischendurch oder am Ende alle zusammen herunterladen.")}
        </p>
      </Card>

      {open && (
        <Card title={tr("Keys registrieren")}>
          {agents && online.length === 0 && <Info tone="warn">{tr("Auf Ihrem PC ist kein Agent verbunden. Starten Sie die Tray-App oder")} <Link to="/agents">{tr("koppeln Sie einen Agent")}</Link>.</Info>}
          {online.length > 1 && (
            <Field label={tr("Agent")}>
              <select value={agent?.id} onChange={(e) => setAgentId(e.target.value)} disabled={phase !== 'paused'}>
                {online.map((a) => <option key={a.id} value={a.id}>{a.machineName}</option>)}
              </select>
            </Field>
          )}
          <label className="check" style={{ marginBottom: 12 }}>
            <input type="checkbox" checked={auto} onChange={(e) => setAuto(e.target.checked)} />
            {tr("Automatisch starten, wenn ein neuer Key ohne Rückfrage passt (Werkszustand, Profil erfüllt, Person hat noch keinen Key)")}
          </label>

          <FixedPinOption value={fixedPin} onChange={setFixedPin} disabled={phase === 'running'} batch />
          {phase === 'paused' && (
            <div className="actions">
              <button className="primary" disabled={!agent || batch.counts.pending + batch.counts.failed === 0 || !!fixedPinProblem(fixedPin)}
                onClick={() => { handled.current = undefined; setMessage(undefined); setPhase('waiting'); }}>
                {tr("Abarbeiten starten")}
              </button>
              {batch.counts.pending + batch.counts.failed === 0 && <span className="muted small">{tr("Keine offenen Personen.")}</span>}
            </div>
          )}

          {message && (
            <Info tone={message.tone}>
              {message.text}
              {message.item?.pinLetterAvailable && message.item.pinLetterId && (
                <> <button className="link" onClick={() => download('/api/pin-letters/' + message.item!.pinLetterId)}>{tr("PIN-Brief einzeln öffnen")}</button></>
              )}
            </Info>
          )}

          {(phase === 'waiting' || phase === 'blocked') && agent && (
            agent.key && pluggedSerial === handled.current ? (
              <div className="waiting-key"><Spinner /><div><strong>{tr("Bitte den Key abziehen und den nächsten einstecken.")}</strong></div></div>
            ) : !agent.key ? (
              <div className="waiting-key">
                <Spinner />
                <div>
                  <strong>{tr("Bitte den nächsten YubiKey an {machineName} einstecken.", { machineName: agent.machineName })}</strong>
                  <div className="small muted">
                    {nextUp ? <>{tr("Ein Key ohne feste Zuordnung geht an")} <strong>{nextUp.userDisplayName ?? nextUp.userPrincipalName}</strong>{nextUp.expectedSerialNumber ? tr(" (Key {expectedSerialNumber})", { expectedSerialNumber: nextUp.expectedSerialNumber }) : ''}.</> : tr("Offen sind nur noch Personen mit fester Seriennummer.")}
                    {tr(" Bitte immer nur einen Key einstecken.")}
                  </div>
                </div>
              </div>
            ) : <Spinner label={tr("Key wird geprüft …")} />
          )}

          {phase === 'confirm' && current && (
            <div>
              <h3 style={{ marginTop: 0 }}>{tr("Für {n} · Profil {profileId}", { n: current.item.userDisplayName ?? current.item.userPrincipalName, profileId: profileName(current.profileId) })}</h3>
              {job?.state === 'Failed' && <ErrorBox error={job.error ?? tr("Registrierung fehlgeschlagen.")} />}
              <PreviewDetails preview={current.preview} overrides={overrides} setOverrides={setOverrides} performReset={performReset} setPerformReset={setPerformReset} />
              {fixedPin.enabled && fixedPinProblem(fixedPin, current.preview.key.minimumPinLength) && <Info tone="error">{fixedPinProblem(fixedPin, current.preview.key.minimumPinLength)}</Info>}
              {fixedPin.enabled && !current.preview.willForcePinChange && <Info tone="warn">{tr("Der PIN-Wechsel wird für diesen Key nicht erzwungen. Die Person behält die festgelegte PIN, bis sie sie selbst ändert.")}</Info>}
              <div className="actions">
                <button className="primary" disabled={busy || !canStartPreview(current.preview, overrides, performReset) || !!fixedPinProblem(fixedPin, current.preview.key.minimumPinLength)}
                  onClick={() => run(() => register(current, overrides, performReset))}>{tr("Registrieren")}</button>
                <button disabled={busy} onClick={() => { setJob(undefined); void check(current.item.id); }}>{tr("Erneut prüfen")}</button>
                <button disabled={busy} onClick={() => itemAction(current.item, 'skip')}>{tr("Person überspringen")}</button>
              </div>
            </div>
          )}

          {phase === 'running' && job && <JobProgress job={job} />}

          <ErrorBox error={error} />
          {phase !== 'paused' && phase !== 'running' && (
            <div className="actions" style={{ marginTop: 12 }}>
              <button onClick={() => { setPhase('paused'); setCurrent(undefined); setMessage(undefined); setForcedItem(undefined); }}>{tr("Pause")}</button>
            </div>
          )}
        </Card>
      )}

      <Card
        title={tr("Personen ({length})", { length: batch.items.length })}
        actions={<>
          {open && <button onClick={() => setAdding(true)}>{tr("Personen hinzufügen")}</button>}
          {open && !running && <button onClick={() => setStatus('Completed')}>{tr("Stapel abschließen")}</button>}
          {open && !running && <button className="danger" onClick={async () => { if (await confirm({ title: tr("Stapel abbrechen?"), message: tr("Bereits registrierte Keys bleiben registriert."), confirmLabel: tr("Stapel abbrechen"), danger: true })) void setStatus('Cancelled'); }}>{tr("Abbrechen")}</button>}
          {batch.status !== 'Open' && <button onClick={() => setStatus('Open')}>{tr("Wieder öffnen")}</button>}
        </>}
      >
        <div className="table-wrap">
          <table>
            <thead><tr><th>#</th><th>{tr("Person")}</th><th>{tr("Profil")}</th><th>{tr("Key")}</th><th>{tr("Status")}</th><th /></tr></thead>
            <tbody>
              {batch.items.map((i, n) => (
                <tr key={i.id} className={current?.item.id === i.id ? 'selected-row' : ''}>
                  <td className="muted">{n + 1}</td>
                  <td><strong>{i.userDisplayName ?? i.userPrincipalName}</strong><br /><span className="small muted">{i.userPrincipalName}{i.department ? ' · ' + i.department : ''}</span></td>
                  <td>
                    {open && (i.status === 'Pending' || i.status === 'Failed' || i.status === 'Skipped') ? (
                      <select value={i.profileId ?? ''} aria-label={tr("Profil")} onChange={(e) => patchItem(i, e.target.value ? { profileId: e.target.value } : { clearProfile: true })}>
                        <option value="">{tr("Stapel-Standard: {n}", { n: profileName(null) })}</option>
                        {profiles?.map((p) => <option key={p.id} value={p.id}>{p.name}</option>)}
                      </select>
                    ) : profileName(i.profileId)}
                    {i.profileId && i.profileGroupName && <div className="small muted">{i.profileGroupName === 'CSV' ? tr("aus CSV") : tr("Gruppe {profileGroupName}", { profileGroupName: i.profileGroupName })}</div>}
                  </td>
                  <td>
                    {i.serialNumber ? <span className="mono">{i.serialNumber}</span> : i.expectedSerialNumber ? <span title={tr("Fester Key aus der Liste")}><span className="mono">{i.expectedSerialNumber}</span> <Badge>{tr("fest")}</Badge></span> : <span className="muted">{tr("beliebig")}</span>}
                    {open && i.status === 'Pending' && !i.expectedSerialNumber && <SerialEdit onSave={(s) => patchItem(i, { expectedSerialNumber: s })} />}
                    {open && i.status === 'Pending' && i.expectedSerialNumber && <button className="link small" onClick={() => patchItem(i, { clearSerial: true })}>{tr("lösen")}</button>}
                  </td>
                  <td>
                    <Badge tone={itemTone[i.status]}>{batchItemLabels[i.status]}</Badge>
                    {i.completedAt && i.status === 'Done' && <div className="small muted">{fmtDate(i.completedAt)}{i.completedByName ? ' · ' + i.completedByName : ''}</div>}
                    {i.error && i.status === 'Failed' && <div className="small tone-warn" style={{ maxWidth: 360 }}>{i.error}</div>}
                    {i.note && <div className="small muted" style={{ maxWidth: 360 }}>{i.note}</div>}
                  </td>
                  <td><div className="actions" style={{ flexWrap: 'wrap', justifyContent: 'flex-end', margin: 0 }}>
                    {i.status === 'Done' && i.keyId && <Link className="small" to={'/keys/' + i.keyId}>{tr("Key")}</Link>}
                    {i.status === 'Done' && i.pinLetterAvailable && <button className="link small" onClick={() => download('/api/pin-letters/' + i.pinLetterId)}>{tr("PIN-Brief")}</button>}
                    {open && (i.status === 'Pending' || i.status === 'Failed') && phase !== 'running' && <button className="link small" disabled={!agent} onClick={() => registerNow(i)}>{tr("Als Nächstes")}</button>}
                    {open && (i.status === 'Pending' || i.status === 'Failed') && <button className="link small" onClick={() => itemAction(i, 'skip')}>{tr("Überspringen")}</button>}
                    {open && (i.status === 'Skipped' || i.status === 'Failed') && <button className="link small" onClick={() => itemAction(i, 'requeue')}>{tr("Wieder einreihen")}</button>}
                    {open && (i.status === 'Pending' || i.status === 'Skipped') && <button className="link small" onClick={() => itemAction(i, 'remove')}>{tr("Entfernen")}</button>}
                  </div></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </Card>

      {adding && (
        <AddPeopleModal batch={batch} onClose={() => setAdding(false)} onDone={(b) => setBatch(b)} />
      )}
    </>
  );
}

function SerialEdit({ onSave }: { onSave: (serial: number) => void }) {
  const [editing, setEditing] = useState(false);
  const [value, setValue] = useState('');
  if (!editing) return <> <button className="link small" onClick={() => setEditing(true)}>{tr("festlegen")}</button></>;
  return (
    <form style={{ display: 'inline-flex', gap: 4, marginLeft: 6 }} onSubmit={(e) => { e.preventDefault(); if (/^\d+$/.test(value.trim())) { onSave(Number(value.trim())); setEditing(false); } }}>
      <input className="mono" style={{ width: 110 }} inputMode="numeric" autoFocus value={value} onChange={(e) => setValue(e.target.value)} placeholder={tr("Seriennummer")} />
      <button type="submit" className="small">{tr("OK")}</button>
    </form>
  );
}

function AddPeopleModal({ batch, onClose, onDone }: { batch: Batch; onClose: () => void; onDone: (b: Batch) => void }) {
  const { busy, error, run } = useAction();
  const [added, setAdded] = useState<string[]>([]);
  const add = (userId: string) => run(async () => {
    const r = await api.post<{ candidates: { entraUserId: string; userPrincipalName: string; displayName?: string; department?: string; profileId?: string | null; profileGroupName?: string | null }[] }>(
      `/api/tenants/${batch.tenantId}/batches/candidates`, { userIds: [userId] });
    const c = r.candidates[0];
    if (!c) return;
    onDone(await api.post<Batch>(`/api/batches/${batch.id}/items`, {
      items: [{ entraUserId: c.entraUserId, userPrincipalName: c.userPrincipalName, userDisplayName: c.displayName, department: c.department, profileId: c.profileId ?? null, profileGroupName: c.profileGroupName }],
    }));
    setAdded((a) => [...a, c.displayName ?? c.userPrincipalName]);
  });
  return (
    <Modal title={tr("Personen hinzufügen")} onClose={onClose} footer={<button onClick={onClose}>{tr("Fertig")}</button>}>
      <p className="small muted">{tr("Neue Personen kommen ans Ende der Liste.")}</p>
      <PersonSearch tenantId={batch.tenantId} exclude={batch.items.map((i) => i.entraUserId)} onPick={(uid) => void add(uid)} />
      {busy && <Spinner />}
      <ErrorBox error={error} />
      {added.length > 0 && <Info tone="ok">{tr("Hinzugefügt: {n}", { n: added.join(', ') })}</Info>}
    </Modal>
  );
}
