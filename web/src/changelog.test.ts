import { describe, expect, it } from 'vitest';
import raw from './changelog.md?raw';
import { changelog, parseChangelog } from './changelog';
import { isNewer } from './api';

describe('Versionsverlauf', () => {
  it('liest Abschnitte, Datum und Art der Einträge', () => {
    const md = '<!-- Kommentar\n- kein Eintrag -->\n## 1.2.0 · 2026-12-05\n- Neu: Etwas Neues\n- Behoben: Ein Fehler\n- Ohne Präfix\n\n## v1.1.0\n* Sicherheit: Härter\n';
    expect(parseChangelog(md)).toEqual([
      { version: '1.2.0', date: '2026-12-05', changes: [
        { kind: 'new', text: 'Etwas Neues' }, { kind: 'fixed', text: 'Ein Fehler' }, { kind: 'other', text: 'Ohne Präfix' }] },
      { version: '1.1.0', date: undefined, changes: [{ kind: 'security', text: 'Härter' }] },
    ]);
  });

  it('kürzt automatisch erzeugte GitHub-Notizen', () => {
    const md = '## 0.1.0\n- Fix by @someone in https://github.com/x/y/pull/1\n- @someone made their first contribution in https://github.com/x/y/pull/1\n';
    expect(parseChangelog(md)[0].changes).toEqual([{ kind: 'other', text: 'Fix' }]);
  });

  // Die Release-Pipeline übernimmt nur Abschnitte im Format "## X.Y.Z · Datum" (sonst fallen die Notizen auf GitHub-Automatik zurück).
  it('jeder Abschnitt in changelog.md hat Version und Datum, neueste zuerst', () => {
    const headers = raw.replace(/<!--[\s\S]*?-->/g, '').split('\n').filter((l) => l.startsWith('## '));
    expect(headers.length).toBeGreaterThan(0);
    for (const h of headers) expect(h).toMatch(/^## \d+\.\d+\.\d+ · \d{4}-\d{2}-\d{2}$/);
    expect(changelog.length).toBe(headers.length);
    for (let i = 1; i < changelog.length; i++) expect(isNewer(changelog[i - 1].version, changelog[i].version)).toBe(true);
  });
});

describe('Versionsvergleich', () => {
  it.each([
    ['0.14.4', '0.14.3', true],
    ['v1.0.0', '0.99.9', true],
    ['0.14.3', '0.14.3', false],
    ['0.14.3', '0.14.10', false],
    ['1.0.0-beta', '0.9.0', true],
    ['abc', '0.1.0', false],
    [null, '0.1.0', false],
  ])('%s neuer als %s: %s', (a, b, expected) => expect(isNewer(a, b)).toBe(expected));
});
