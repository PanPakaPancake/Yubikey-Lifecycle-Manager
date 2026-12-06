using System.Runtime.InteropServices;

// Native Windows-DLLs (user32, wtsapi32, wintrust …) nur aus System32 laden, nie aus dem Programm- oder
// Arbeitsordner: schützt den Agent-Dienst, der mit Systemrechten läuft, vor untergeschobenen DLLs (DLL-Hijacking).
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
