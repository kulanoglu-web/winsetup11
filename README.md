# FlottPC

Windows-Optimierungstool im Stil von CCleaner: aufräumen, Autostarts zähmen, Programme entfernen, Laufwerke optimieren, Windows reparieren und Treiber aktualisieren.
Gebaut mit C# / .NET 8 / WPF, für Windows 10 (1809+) und Windows 11, x64.

## Funktionen

| Seite | Was passiert | Wie |
|---|---|---|
| **Übersicht** | Ein-Klick-Analyse ohne Änderungen | ruft Bereinigung-Scan, Autostart und Diagnose auf |
| **Bereinigung** | Temp-Dateien, Papierkorb, Windows-Update-Downloads, Übermittlungsoptimierung, Fehlerberichte, Speicherabbilder, Miniaturansichten, alte Logs, Browser-Caches (Chrome, Edge, Brave, Opera, Firefox) | eigene Dateilogik; Junctions werden nie verfolgt; Temp nur > 24 h; Browser nur wenn geschlossen |
| **Registry** | Verwaiste Einträge: Reste deinstallierter Programme, Programmpfade, Autostarts ins Leere, SharedDLLs, Installer-Ordner, MuiCache | nur Verweise auf fehlende Dateien auf festen Laufwerken; vor dem Löschen `reg export`-Sicherung, Wiederherstellen mit einem Klick |
| **Autostart** | Registry-Run (HKCU/HKLM/32-Bit), Autostart-Ordner, geplante Aufgaben bei Anmeldung/Start, Drittanbieter-Dienste | Schalten wie im Task-Manager über `StartupApproved`, Aufgaben über die Task-Scheduler-API, Dienste „Automatisch“ ↔ „Manuell“. **Nichts wird gelöscht.** |
| **Programme** | Desktop-Programme + Store-Apps auflisten, suchen, deinstallieren | Uninstall-Registry, MSI über `msiexec /x`, Store-Apps über `Remove-AppxPackage` |
| **Internet** | Geschwindigkeitstest, DNS-Test (aktuell, Cloudflare, Google, Quad9, DNS4EU) und Umstellen per Klick, TCP-Autotuning prüfen, Update-Uploads ins Internet abschalten, Netzwerk zurücksetzen | eigene DNS-Messung per UDP, `netsh`, Richtlinie `DODownloadMode=1` |
| **Laufwerke** | Belegung, HDD/SSD-Erkennung, Gesundheit, Fragmentierung, Optimieren | WMI (`MSFT_PhysicalDisk`, `Win32_Volume.DefragAnalysis`), `defrag /O` (HDD: defragmentieren, SSD: TRIM) |
| **Reparatur** | Probleme finden: Speicherplatz, ausstehender Neustart, Laufzeit, Laufwerksgesundheit, Gerätefehler, Abstürze (30 Tage), Windows Update aus, Virenschutz, Firewall | Werkzeuge: DISM + SFC, SFC allein, chkdsk /scan, Komponentenspeicher aufräumen, Netzwerk zurücksetzen, Windows Update reparieren |
| **Treiber** | Geräte mit Fehlern anzeigen, Treiber-Updates suchen und installieren | ausschließlich über die Windows-Update-API (signierte Treiber) |

Vor der ersten Systemänderung einer Sitzung legt FlottPC einen **Wiederherstellungspunkt** an (in der Seitenleiste abschaltbar).
Protokolle: `%LocalAppData%\FlottPC\logs`.

## Bewusste Entscheidungen

- **Registry nur vorsichtig.** Gelöscht werden ausschließlich Einträge, die auf nicht mehr vorhandene Dateien zeigen. Jede Bereinigung wird vorher gesichert und lässt sich zurückspielen.
- **Internet ohne Placebo-Tweaks.** Nur Dinge, die messbar wirken (DNS, Autotuning, Update-Uploads).
- **Keine Treiber-Datenbanken von Drittanbietern.** Nur Windows Update. Fremde Treiberquellen liefern oft falsche oder unsignierte Treiber.
- **SSDs werden nie defragmentiert.** `defrag /O` macht bei SSDs TRIM.
- **Keine Cookies, Verläufe oder Passwörter löschen.** Sonst sind Nutzer überall abgemeldet. Kann später als Option kommen.
- **Windows-eigene geplante Aufgaben (`\Microsoft\…`) und Dienste aus `C:\Windows` werden nicht angeboten.**
- **Autostarts werden deaktiviert, nicht gelöscht.** Alles ist umkehrbar.

## Projektaufbau

```
FlottPC.sln
src/
  FlottPC.Core/            Logik, ohne UI
    Infrastructure/        ProcessRunner (Konsolen-Ausgabe inkl. OEM-Codepage/UTF-16), Log, RestorePoint, SystemInfo
    Cleaning/              CleanTarget, FolderCleanTarget, RecycleBin, SafetyGuard, CleanerCatalog
    Startup/               StartupService, CommandLine
    Programs/              ProgramsService
    Drives/                DriveService
    Repair/                DiagnosticsService, RepairService
    Drivers/               DriverService (Windows Update Agent COM)
  FlottPC.App/             WPF-Oberfläche (MVVM ohne Fremdpakete)
    ViewModels/  Views/  App.xaml  MainWindow.xaml  app.manifest (requireAdministrator)
installer/FlottPC.iss      Inno-Setup-Skript
build.ps1                  Publish + Setup bauen
```

## Bauen (ohne Visual Studio)

**Variante A – auf dem eigenen PC:** Doppelklick auf `bauen.cmd`.
Fehlen das .NET 8 SDK oder Inno Setup, installiert das Skript sie beim ersten Mal per `winget` (Administrator-Bestätigung nötig).
Ergebnis: `dist\FlottPC-Setup-0.1.0.exe` (Installer) bzw. `publish\FlottPC.exe` (portabel, ohne .NET lauffähig).

**Variante B – in der Cloud:** Projekt in ein GitHub-Repository laden. Der Workflow `.github/workflows/build.yml` baut bei jedem Push auf einem Windows-Server.
Das fertige Setup liegt dann unter *Actions → letzter Lauf → Artifacts → FlottPC-Setup*.

Zum Entwickeln reicht jeder Editor, z. B. VS Code mit der Erweiterung „C# Dev Kit“. Kommandozeile: `dotnet build FlottPC.sln`.

## Testen – Checkliste für den ersten Lauf

Am besten zuerst in einer VM oder Windows Sandbox:

1. Übersicht → *Analyse starten* (ändert nichts).
2. Bereinigung → Analysieren, Zahlen mit der Windows-Datenträgerbereinigung vergleichen.
3. Autostart → Eintrag aus- und wieder einschalten, im Task-Manager (Reiter Autostart) gegenprüfen.
4. Reparatur → *Probleme suchen*; danach *Nur Systemdateien prüfen*. Läuft die Ausgabe sichtbar mit?
5. Laufwerke → bei HDD *Analysieren*, bei SSD *TRIM ausführen*.
6. Treiber → *Nach Updates suchen* (kann einige Minuten dauern).

## Offene Punkte

- App-Icon (`flottpc.ico`) fehlt noch; in `FlottPC.App.csproj` ist die Zeile vorbereitet.
- Store-Apps zeigen den technischen Paketnamen leicht aufbereitet, nicht den echten Anzeigenamen.
- Code signieren (sonst SmartScreen-Warnung beim Setup).
- Ideen für später: Zeitplan (wöchentlich bereinigen), Duplikat-/Große-Dateien-Finder, Browser-Datenschutz-Optionen, Energieplan.
