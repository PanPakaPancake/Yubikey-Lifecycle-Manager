import { useState } from 'react';
import { Field, Info } from './ui';
import { tr } from './i18n';

/** Optional im Wizard: Der Admin legt die PIN selbst fest, statt die PIN aus dem Profil zu nehmen. Standard: aus. */
export interface FixedPinState { enabled: boolean; pin: string; confirm: string }

export const noFixedPin: FixedPinState = { enabled: false, pin: '', confirm: '' };

const MAX_BYTES = 63;

/** Wie PinGenerator.IsTrivial auf dem Server: Wiederholungen, Zahlenfolgen, kurze Muster. */
export function isTrivialPin(pin: string) {
  if (!pin) return true;
  if (new Set(pin).size <= 2) return true;
  let asc = true, desc = true;
  for (let i = 1; i < pin.length; i++) {
    if (pin.charCodeAt(i) !== pin.charCodeAt(i - 1) + 1) asc = false;
    if (pin.charCodeAt(i) !== pin.charCodeAt(i - 1) - 1) desc = false;
  }
  if (asc || desc) return true;
  for (let period = 1; period <= 3 && period < pin.length; period++) {
    let repeats = true;
    for (let i = period; i < pin.length; i++) if (pin[i] !== pin[i - period]) { repeats = false; break; }
    if (repeats) return true;
  }
  return false;
}

/** Was an der PIN noch fehlt, oder undefined, wenn sie passt (oder die Option aus ist). */
export function fixedPinProblem(s: FixedPinState, minLength = 4): string | undefined {
  if (!s.enabled) return undefined;
  const min = Math.max(4, minLength);
  if (s.pin.length < min) return tr("Die PIN muss mindestens {min} Zeichen haben.", { min });
  if (s.pin.length > MAX_BYTES || new TextEncoder().encode(s.pin).length > MAX_BYTES) return tr("Die PIN darf höchstens 63 Zeichen haben.");
  if (s.pin !== s.pin.trim()) return tr("Die PIN darf am Anfang oder Ende keine Leerzeichen enthalten.");
  if (isTrivialPin(s.pin)) return tr("Die PIN ist zu einfach (Wiederholungen oder Zahlenfolgen).");
  if (s.pin !== s.confirm) return tr("Die beiden PINs stimmen nicht überein.");
  return undefined;
}

/** Wert für die API: die PIN, wenn die Option an ist, sonst null. */
export const fixedPinValue = (s: FixedPinState) => (s.enabled && s.pin ? s.pin : null);

export function FixedPinOption({ value, onChange, minLength, forcePinChange, disabled, batch }: {
  value: FixedPinState; onChange: (v: FixedPinState) => void;
  /** Mindestlänge laut Key (FIDO2 minPinLength), falls bekannt. */
  minLength?: number;
  /** Ob der PIN-Wechsel erzwungen wird; undefined, wenn das erst am Key feststeht (Stapel). */
  forcePinChange?: boolean;
  disabled?: boolean;
  /** Stapel: eine PIN für alle Keys des Durchlaufs. */
  batch?: boolean;
}) {
  const [show, setShow] = useState(false);
  const problem = fixedPinProblem(value, minLength);
  const touched = value.pin.length > 0 || value.confirm.length > 0;
  return (
    <div className="fixed-pin">
      <label className="check">
        <input type="checkbox" checked={value.enabled} disabled={disabled}
          onChange={(e) => onChange(e.target.checked ? { ...value, enabled: true } : noFixedPin)} />
        <span>
          {batch ? tr("Alle Keys dieses Durchlaufs mit einer festgelegten PIN bereitstellen") : tr("Key mit einer festgelegten PIN bereitstellen")}
          <span className="small muted" style={{ display: 'block' }}>{tr("Statt der PIN aus dem Profil. Ohne Haken bleibt es bei der Profileinstellung (in der Regel eine zufällige PIN).")}</span>
        </span>
      </label>
      {value.enabled && (
        <div style={{ marginLeft: 26 }}>
          <div className="row" style={{ display: 'flex', gap: 12, flexWrap: 'wrap' }}>
            <Field label={tr("PIN")}>
              <input type={show ? 'text' : 'password'} autoComplete="off" spellCheck={false} value={value.pin} disabled={disabled} style={{ maxWidth: 220 }}
                aria-invalid={touched && !!problem} onChange={(e) => onChange({ ...value, pin: e.target.value })} autoFocus />
            </Field>
            <Field label={tr("PIN wiederholen")}>
              <input type={show ? 'text' : 'password'} autoComplete="off" spellCheck={false} value={value.confirm} disabled={disabled} style={{ maxWidth: 220 }}
                aria-invalid={touched && !!problem} onChange={(e) => onChange({ ...value, confirm: e.target.value })} />
            </Field>
          </div>
          <label className="check small">
            <input type="checkbox" checked={show} onChange={(e) => setShow(e.target.checked)} />
            {tr("PIN anzeigen")}
          </label>
          {touched && problem && <Info tone="error">{problem}</Info>}
          <p className="small muted">
            {tr("Mindestens {min} Zeichen, keine Wiederholungen oder Zahlenfolgen. Die PIN wird nicht gespeichert und nicht protokolliert; sie steht wie gewohnt im PIN-Brief. Das Audit-Log vermerkt nur, dass die PIN festgelegt wurde.", { min: Math.max(4, minLength ?? 4) })}
            {batch && <> {tr("Sie gilt nur in diesem Browserfenster; nach dem Neuladen bitte erneut eingeben.")}</>}
          </p>
          {forcePinChange === false && <Info tone="warn">{tr("Der PIN-Wechsel wird für diesen Key nicht erzwungen. Die Person behält die festgelegte PIN, bis sie sie selbst ändert.")}</Info>}
          {forcePinChange === undefined && <p className="small muted">{tr("Ist im Profil „PIN-Wechsel erzwingen“ aktiv und kann der Key das (ab Firmware 5.7), muss die Person die PIN bei der ersten Verwendung ändern.")}</p>}
        </div>
      )}
    </div>
  );
}
