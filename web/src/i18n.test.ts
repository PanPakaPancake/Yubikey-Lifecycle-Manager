import { describe, expect, it } from 'vitest';
import en from './locales/en';
import { tr } from './i18n';

describe('Übersetzungen', () => {
  it('setzt Platzhalter ein und lässt unbekannte stehen', () => {
    expect(tr('Noch {n} Tage für {who}', { n: 3, who: 'Anna' })).toBe('Noch 3 Tage für Anna');
    expect(tr('Ohne {x}')).toBe('Ohne {x}');
    expect(tr('Leer {x}', { x: null })).toBe('Leer ');
  });

  // Ein vergessener oder umbenannter Platzhalter fällt sonst erst in der englischen Oberfläche auf.
  it('englische Texte haben dieselben Platzhalter wie die deutschen', () => {
    const names = (s: string) => [...s.matchAll(/\{(\w+)\}/g)].map((m) => m[1]).sort();
    const wrong = Object.entries(en).filter(([de, text]) => names(de).join() !== names(text).join()).map(([de]) => de);
    expect(wrong).toEqual([]);
  });

  it('keine leeren Übersetzungen', () => {
    expect(Object.entries(en).filter(([, text]) => !text.trim()).map(([de]) => de)).toEqual([]);
  });
});
