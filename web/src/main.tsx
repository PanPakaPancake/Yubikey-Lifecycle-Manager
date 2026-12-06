// Einstieg: erst das Wörterbuch der Sprache laden, dann die App. Viele Module erzeugen Texte schon beim Import
// (tr() auf oberster Ebene), deshalb kommt der Rest erst danach per dynamischem Import.
import { loadDictionary } from './i18n';

await loadDictionary();
await import('./bootstrap');
