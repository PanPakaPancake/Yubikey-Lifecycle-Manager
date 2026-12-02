import { useEffect, useState } from 'react';
import { Link, useSearchParams } from 'react-router';
import { api, ApiError, fmtDate, type AgentInfo, type YubiKey } from '../api';
import { Badge, Card, Empty, ErrorBox, Field, Info, PageHeader, Spinner, useAction, useApi, usePolling } from '../ui';
import { useToast } from '../feedback';
import { ChooseTenant, useTenant } from '../tenant';
import { tr } from '../i18n';

/**
 * Nacherfassen (V1.1): Keys, die Nutzer selbst registriert haben, kennt die Plattform nur aus Entra, ohne Seriennummer und Firmware.
 * Key einstecken, Eintrag wählen, der Agent liest den Key aus und ergänzt das Inventar.
 * Optional manuell: Seriennummer, Firmware und Modell von Hand eintragen, ohne Agent (Firmware gilt dann als unbestätigt,
 * ein späteres Auslesen per Agent bestätigt den Eintrag).
 */

/** Vorschläge für das Modellfeld beim manuellen Nacherfassen (freie Eingabe bleibt möglich). */
const MODELS = ['YubiKey 5 NFC', 'YubiKey 5C NFC', 'YubiKey 5C', 'YubiKey 5 Nano', 'YubiKey 5C Nano', 'YubiKey 5Ci',
  'YubiKey 5 NFC FIPS', 'YubiKey 5C NFC FIPS', 'YubiKey 5C FIPS', 'YubiKey 5 Nano FIPS', 'YubiKey 5C Nano FIPS', 'YubiKey 5Ci FIPS',
  'YubiKey Bio', 'YubiKey C Bio', 'Security Key NFC', 'Security Key C NFC'];

type Mode = 'agent' | 'manual';
const FIRMWARE = /^\d{1,2}\.\d{1,3}(\.\d{1,3})?$/;
export default function IdentifyPage() {
  const [params] = useSearchParams();
  const { tenantId, tenant } = useTenant();
  const toast = useToast();
  const { data, error, loading, reload } = useApi<{ total: number; items: YubiKey[] }>(tenantId ? `/api/keys?tenantId=${tenantId}&needsDetails=true&pageSize=500` : null, [tenantId]);
  const { data: agents, reload: reloadAgents } = useApi<AgentInfo[]>('/api/agents');
  usePolling(reloadAgents, 2000);
  const online = agents?.filter((a) => a.online) ?? [];
  const [agentId, setAgentId] = useState('');
  const agent = online.find((a) => a.id === agentId) ?? online[0];
  const [keyId, setKeyId] = useState(params.get('keyId') ?? '');
  const [mode, setMode] = useState<Mode>(params.get('mode') === 'manual' ? 'manual' : 'agent');
  const [serial, setSerial] = useState('');
  const [firmware, setFirmware] = useState('');
  const [model, setModel] = useState('');
  const [filter, setFilter] = useState('');
  const [custodianNeeded, setCustodianNeeded] = useState<string>();
  const [custodian, setCustodian] = useState('');
  const [mismatch, setMismatch] = useState<string>();
  const { busy, error: actionError, run, setError } = useAction();
  useEffect(() => { if (agent && agent.id !== agentId) setAgentId(agent.id); }, [agent, agentId]);
  const waitingFor = mode === 'agent' && agent && !agent.key ? agent.id : undefined;
  useEffect(() => { if (waitingFor) void api.post(`/api/agents/${waitingFor}/request-key`, {}).catch(() => undefined); }, [waitingFor]);

  const items = (data?.items ?? []).filter((k) => {
    const t = filter.trim().toLowerCase();
    return !t || k.registrations.some((r) => r.userPrincipalName.toLowerCase().includes(t) || (r.userDisplayName ?? '').toLowerCase().includes(t));
  });
  const listed = data?.items.find((k) => k.id === keyId);
  // Von Hand nacherfasste Keys haben schon eine Seriennummer und stehen nicht in der Liste; per Link (keyId) lassen sie sich per Agent bestätigen.
  const { data: extra } = useApi<{ key: YubiKey }>(data && keyId && !listed ? `/api/keys/${keyId}` : null, [keyId, !!listed, !!data]);
  const selected = listed ?? (extra?.key.identifiedManually && extra.key.tenantId === tenantId ? extra.key : undefined);
  const confirming = !!selected?.identifiedManually;
  const serialNo = Number(serial.trim());
  const serialOk = /^\d{1,8}$/.test(serial.trim()) && serialNo > 0;
  const firmwareOk = FIRMWARE.test(firmware.trim());

  const pick = (k: YubiKey) => {
    setKeyId(k.id); setError(undefined); setCustodianNeeded(undefined); setMismatch(undefined);
    setSerial(''); setFirmware('');
  };
  // Modell mit dem Wert aus Entra vorbelegen, auch wenn der Eintrag per Link (keyId) gewählt ist.
  useEffect(() => { setModel(selected?.model ?? ''); }, [selected?.id]); // eslint-disable-line react-hooks/exhaustive-deps

  const done = (r: { key: YubiKey; merged: boolean }, text: string) => {
    toast.ok(<>{text}{r.merged ? tr(" und mit dem vorhandenen Lager-Eintrag zusammengeführt") : ''}. <Link to={'/keys/' + r.key.id}>{tr("Ansehen")}</Link></>);
    setKeyId(''); setCustodian(''); setSerial(''); setFirmware(''); setModel('');
    reload();
  };

  const handle = (e: unknown) => {
    if (e instanceof ApiError && e.code === 'custodian_required') { setCustodianNeeded(e.message); return; }
    if (e instanceof ApiError && e.code === 'model_mismatch') { setMismatch(e.message); return; }
    throw e;
  };

  const identify = (ignoreModelMismatch = false) => run(async () => {
    setCustodianNeeded(undefined);
    setMismatch(undefined);
    try {
      const r = await api.post<{ key: YubiKey; merged: boolean }>(`/api/keys/${keyId}/identify`, { agentId: agent!.id, custodian: custodian || null, ignoreModelMismatch });
      done(r, confirming ? tr("Key {serialNumber} per Agent bestätigt", { serialNumber: r.key.serialNumber }) : tr("Key {serialNumber} nacherfasst", { serialNumber: r.key.serialNumber }));
    } catch (e) { handle(e); }
  });

  const identifyManually = () => run(async () => {
    setCustodianNeeded(undefined);
    try {
      const r = await api.post<{ key: YubiKey; merged: boolean }>(`/api/keys/${keyId}/identify-manual`, { serialNumber: serialNo, firmwareVersion: firmware.trim(), model: model.trim() || null, custodian: custodian || null });
      done(r, tr("Key {serialNumber} manuell nacherfasst", { serialNumber: r.key.serialNumber }));
    } catch (e) { handle(e); }
  });

  return (
    <>
      <PageHeader title={tr("Nacherfassen")} subtitle={tr("Selbst registrierte Keys: Seriennummer und Firmware per Einstecken ergänzen, notfalls von Hand.")} actions={<Link className="btn" to="/keys?needsDetails=1">{tr("Im Inventar zeigen")}</Link>} />
      {!tenantId && <ChooseTenant purpose={tr("Zum Nacherfassen")} />}
      <ErrorBox error={error} />
      {tenantId && (
        <div className="grid cols-2">
          <Card title={tr("1. Eintrag wählen{n}", { n: data ? tr(" ({total} offen)", { total: data.total }) : '' })}>
            <Field label={tr("Person suchen")}><input type="search" value={filter} onChange={(e) => setFilter(e.target.value)} placeholder={tr("Name oder UPN")} /></Field>
            {loading && !data && <Spinner />}
            {data && data.total === 0 && <Empty>{tr("In {displayName} gibt es keine Keys ohne Seriennummer.", { displayName: tenant?.displayName })}</Empty>}
            <div className="pick" style={{ maxHeight: 460, overflow: 'auto' }}>
              {items.map((k) => {
                const r = k.registrations.find((x) => !x.removedAt) ?? k.registrations[0];
                return (
                  <button key={k.id} className={k.id === keyId ? 'selected' : ''} onClick={() => pick(k)}>
                    <span><strong>{r?.userDisplayName ?? r?.userPrincipalName ?? tr("Unbekannt")}</strong><br /><span className="small muted">{r?.userPrincipalName} · „{r?.displayName ?? '–'}“ · {k.model ?? tr("Modell unbekannt")}</span></span>
                    <span className="small muted">{fmtDate(r?.registeredAt, false)}</span>
                  </button>
                );
              })}
            </div>
          </Card>
          <Card title={mode === 'agent' ? tr("2. Key einstecken und zuordnen") : tr("2. Angaben von Hand eintragen")}>
            <div className="segmented" role="group" aria-label={tr("Art der Erfassung")} style={{ marginBottom: 12 }}>
              <button type="button" className={mode === 'agent' ? 'on' : ''} aria-pressed={mode === 'agent'} onClick={() => { setMode('agent'); setError(undefined); }}>{tr("Per Agent (empfohlen)")}</button>
              <button type="button" className={mode === 'manual' ? 'on' : ''} aria-pressed={mode === 'manual'} onClick={() => { setMode('manual'); setError(undefined); setMismatch(undefined); }}>{tr("Manuell eintragen")}</button>
            </div>
            {selected && (
              <p>
                {tr("Zuordnen zu")} <strong>{selected.registrations.map((r) => r.userPrincipalName).join(', ')}</strong>
                {selected.model && <> {tr("· Entra meldet")} <Badge>{selected.model}</Badge></>}
              </p>
            )}
            {confirming && (
              <Info tone="warn">{tr("Dieser Key wurde von Hand nacherfasst (Seriennummer {serialNumber}, Firmware {firmwareVersion}). Stecken Sie ihn ein, um die Angaben per Agent zu bestätigen.", { serialNumber: selected!.serialNumber, firmwareVersion: selected!.firmwareVersion ?? '–' })}</Info>
            )}
            {mode === 'agent' ? (
              <>
                {agents && online.length === 0 && <Info tone="warn">{tr("Auf Ihrem PC ist kein Agent verbunden.")} <Link to="/agents">{tr("Agent koppeln")}</Link> {tr("oder")} <button className="link" onClick={() => setMode('manual')}>{tr("Angaben manuell eintragen")}</button></Info>}
                {online.length > 1 && (
                  <Field label={tr("Agent")}><select value={agent?.id} onChange={(e) => setAgentId(e.target.value)}>{online.map((a) => <option key={a.id} value={a.id}>{a.machineName}</option>)}</select></Field>
                )}
                {agent && (agent.key ? (
                  <div className="keycard">
                    <div className="keyglyph"><span /></div>
                    <div>
                      <strong>{agent.key.model ?? 'YubiKey'}</strong>
                      <div>{tr("Seriennummer")} <span className="mono">{agent.key.serialNumber ?? '–'}</span> {tr("· Firmware")} <span className="mono">{agent.key.firmwareVersion}</span></div>
                    </div>
                  </div>
                ) : (
                  <div className="waiting-key"><Spinner /><div><strong>{tr("Bitte den Key der Person an {machineName} einstecken.", { machineName: agent.machineName })}</strong><div className="small muted">{tr("Die PIN wird nicht gebraucht, der Key wird nur ausgelesen.")}</div></div></div>
                ))}
                <Info>{tr("Bitte nur den Key einstecken, der zu diesem Eintrag gehört. Die Plattform kann ohne PIN nicht prüfen, welcher Passkey auf dem Key liegt; sie vergleicht nur das Modell.")}</Info>
                {mismatch && (
                  <div className="alert warn">{mismatch}
                    <div className="actions" style={{ marginTop: 8 }}><button className="small" disabled={busy} onClick={() => identify(true)}>{tr("Trotzdem zuordnen")}</button></div>
                  </div>
                )}
              </>
            ) : confirming ? (
              <Info>{tr("Der Key ist bereits manuell erfasst. Bestätigen lässt er sich nur per Agent.")}</Info>
            ) : (
              <>
                <Info>{tr("Für Keys, die Sie nicht am PC haben, z. B. an einem anderen Standort. Die Seriennummer steht auf dem Key, Seriennummer und Firmware zeigt Yubico Authenticator (oder ykman info) beim Nutzer an. Die Angaben werden nicht geprüft; der Key gilt als „manuell erfasst“, bis ihn ein Agent ausliest.")}</Info>
                <div className="grid cols-2">
                  <Field label={tr("Seriennummer *")} hint={serial && !serialOk ? tr("Nur Ziffern, höchstens 8 Stellen.") : undefined}>
                    <input inputMode="numeric" autoComplete="off" value={serial} onChange={(e) => setSerial(e.target.value.replace(/\s/g, ''))} placeholder="12345678" />
                  </Field>
                  <Field label={tr("Firmware *")} hint={firmware && !firmwareOk ? tr("Format 5.7.1") : undefined}>
                    <input autoComplete="off" value={firmware} onChange={(e) => setFirmware(e.target.value)} placeholder="5.7.1" />
                  </Field>
                </div>
                <Field label={tr("Modell")} hint={tr("Vorgabe ist das Modell, das Entra meldet.")}>
                  <input list="ylm-models" value={model} onChange={(e) => setModel(e.target.value)} maxLength={80} placeholder="YubiKey 5 NFC" />
                  <datalist id="ylm-models">{MODELS.map((m) => <option key={m} value={m} />)}</datalist>
                </Field>
              </>
            )}
            {custodianNeeded && (
              <div className="alert warn">{custodianNeeded}
                <Field label={tr("Verwahrer *")}><input value={custodian} onChange={(e) => setCustodian(e.target.value)} /></Field>
              </div>
            )}
            <ErrorBox error={actionError} />
            <div className="actions" style={{ marginTop: 12 }}>
              {mode === 'agent'
                ? <button className="primary" disabled={!selected || !agent?.key || busy || (!!custodianNeeded && !custodian.trim())} onClick={() => identify(false)}>{confirming ? tr("Per Agent bestätigen") : tr("Nacherfassen")}</button>
                : <button className="primary" disabled={!selected || confirming || !serialOk || !firmwareOk || busy || (!!custodianNeeded && !custodian.trim())} onClick={identifyManually}>{tr("Manuell nacherfassen")}</button>}
            </div>
          </Card>
        </div>
      )}
    </>
  );
}
