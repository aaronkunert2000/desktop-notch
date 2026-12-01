# Desktop Notch

Eine Dynamic Island für Windows: eine schwarze Insel oben mittig auf dem Bildschirm, die zeigt, was deine eigenen Systeme gerade tun. Gebaut mit WPF (.NET 8) für ein Galaxy Book3 Ultra, läuft auf jedem Windows-10/11-PC mit Intel/AMD.

## Was das Notch anzeigt

| Quelle | Anzeige |
|---|---|
| Claude Code (Hooks) | „Claude arbeitet", „Claude wartet" (Eingabe nötig), „Claude fertig". Klick holt das Terminal nach vorne |
| Claude Desktop (Chat/Cowork) | „Claude arbeitet“, „Claude fertig“ und „Claude braucht dich“ (Freigabe-Dialog). Erkennung per Stop-Button; liegt das Fenster im Hintergrund, entscheidet die CPU-Last der Claude-Prozesse |
| Kalender | 10 und 1 Minute vor einem Termin eine kurze Meldung, Klick öffnet den Meeting-Link (Meet, Zoom, Teams) |
| System | Netzteil verbunden/getrennt, „Akku niedrig“ (dezent, 3 s) |
| VaultPipeline | Läuft / fertig mit Zahlen / Fehler |
| Spotify | Cover und Titel während der Wiedergabe, beim Drüberfahren Zurück, Play/Pause, Weiter |
| WhatsApp (experimentell) | Absender und Nachricht, Klick öffnet WhatsApp |
| Fokus-Timer | 25 min Fokus + 5 min Pause mit Live-Countdown |
| Eigene Skripte | beliebige Events über `scripts/notch_send.py` |

**Ablage:** Abgeschlossene Meldungen (WhatsApp, Claude fertig/wartet, Pipeline, Timer-Ende) bleiben gespeichert, bis du sie liest: per Klick in der Insel, „Alle gelesen", in WhatsApp selbst oder wenn Claude in derselben Session weitermacht. Die Ablage übersteht Neustarts (`%APPDATA%\Notch\inbox.json`).

**Seiten:** Laufen mehrere Dinge gleichzeitig (Musik, Timer, Claude, Ablage), zeigt die aufgeklappte Insel unten Punkte. Die Uhr-Ansicht mit Quick Actions ist immer die letzte Seite. Wechseln per Klick auf einen Punkt oder Mausrad; nach 8 s ohne Bedienung zurück zur wichtigsten Seite. Kompakt zeigt eine kleine Zahl: so viele Vorgänge und Meldungen sind aktiv (Uhr-Ansicht und Ablage-Seite zählen nicht mit).

**Prioritäten:** Freigaben und Fehler werden nie verdrängt. Musik und Timer laufen im Hintergrund und kommen nach anderen Meldungen zurück. Kurze Meldungen verschwinden nach ein paar Sekunden.

## Datei aufs Notch ziehen

Eine Datei (auch Bild, PDF, Word, Text) oben mittig auf das Notch ziehen. Das Panel öffnet sich mit zwei Wahlmöglichkeiten:

- **Worum geht es?** Claude analysiert die Datei, die Antwort erscheint im Notch. „In Claude fortsetzen“ öffnet einen Chat mit der Frage.
- **E-Mail senden:** leeres Formular direkt im Notch (Empfänger mit Autofill aus bisherigen Empfängern, Betreff, Nachricht). Optional macht Claude auf Knopfdruck einen Entwurf. Ein grüner Balken zeigt den echten Upload-Fortschritt; gesendet wird erst nach deinem Klick.

Voraussetzungen: **Claude-API-Key** (Tray → „Claude-API-Key hinterlegen …“, alternativ Umgebungsvariable `ANTHROPIC_API_KEY`) und für die Mail das **Gmail-App-Passwort** (kein Google-Passwort, im Tray hinterlegt). Beides liegt per Windows-DPAPI verschlüsselt unter `%APPDATA%\Notch`. Maximale Anhangsgröße: 18 MB (Gmail erlaubt 25 MB inklusive Kodierung).

## Bedienung

- **`Ctrl+Alt+N`:** Ist etwas zu sehen → alles ausblenden. Ist nichts zu sehen → ausgeblendete Musik/Timer zurückholen, sonst Ablage (falls Ungelesenes) bzw. Uhr mit Quick Actions (Fokus-Timer, Neue Notiz, Claude).
- **Maus oben mittig an den Rand:** Ungelesenes aus der Ablage, sonst Uhrzeit; beim Drüberfahren Quick Actions.
- **Tray-Icon:** Linksklick wie der Hotkey. Rechtsklick: Nicht stören, Timer, Test-Event, Log, Autostart, Claude-API-Key, Beenden.
- **`Ctrl+Alt+Shift+N`:** Notch komplett an/aus (Startmenü-Verknüpfung, wird von `update-notch.ps1` angelegt). Ein erneuter Start der exe beendet ein laufendes Notch.
- **Autostart:** startet bei der Windows-Anmeldung. Abschalten im Tray („Mit Windows starten"), das bleibt dann auch nach Updates aus.

## Download (ohne Entwicklungsumgebung)

Fertige `Notch.exe` unter [Releases](../../releases/latest). Läuft ohne installiertes .NET auf Windows 10 (2004) oder 11 mit Intel/AMD. Die Datei ist nicht signiert: Bei „Der Computer wurde durch Windows geschützt" auf **Weitere Informationen → Trotzdem ausführen** klicken.

## Installation aus dem Code

Voraussetzung: [.NET 8 SDK](https://dotnet.microsoft.com/download).

```powershell
dotnet publish src\Notch.App -c Release -o "$env:LOCALAPPDATA\Programs\Notch"
Start-Process "$env:LOCALAPPDATA\Programs\Notch\Notch.exe"
```

Danach im Tray „Mit Windows starten" aktivieren.

**Update:** `powershell -ExecutionPolicy Bypass -File scripts\update-notch.ps1` holt Änderungen von GitHub, baut neu und startet das Notch neu. Schlägt der Build fehl, läuft die alte Version weiter.

**Neues Release:** Version in `src/Notch.App/Notch.App.csproj` erhöhen, dann Tag pushen (`git tag v1.2.0` + `git push origin v1.2.0`) oder den Workflow „Release“ auf GitHub manuell mit Versionsangabe starten. GitHub baut die eigenständige exe und hängt sie ans Release (`.github/workflows/release.yml`).

## Konfiguration

Drei Schichten, spätere überschreiben einzelne Werte der früheren:

1. `config.json` im Repo: Standardwerte, ohne persönliche Pfade
2. `config.local.json` im Projektordner: persönlich, nicht im Repo, wird beim Build mitkopiert
3. `%APPDATA%\Notch\config.json`: persönlich, unabhängig vom Installationsordner

Beispiel `config.local.json`:

```json
{ "vaultInbox": "C:\\Pfad\\zum\\Vault\\Inbox" }
```

| Schlüssel | Bedeutung |
|---|---|
| `port` | Port des lokalen Endpunkts (Standard 47321, nur localhost) |
| `hotkey` | Globaler Hotkey (Standard `Ctrl+Alt+N`) |
| `spotify`, `whatsApp`, `whatsAppPreview` | Quellen an/aus, WhatsApp-Text anzeigen |
| `focusMinutes`, `breakMinutes` | Fokus-Timer |
| `claudeDesktop` | Claude-Desktop-Status (arbeitet/fertig/braucht dich) an/aus |
| `dropMail` | Datei-Drop (Analyse, Mail) an/aus |
| `claudeModel` | Modell für Analyse und Mail-Entwurf (Standard `claude-sonnet-5-5`) |
| `maxAttachmentMb` | Größte Datei als Mail-Anhang (Standard 18) |
| `systemStatus`, `batteryLowPercent` | Netzteil-/Akku-Meldungen an/aus, Warnschwelle (Standard 20) |
| `calendarIcsUrl` | Private iCal-Adresse des Google-Kalenders (Einstellungen → Kalender integrieren → „Geheime Adresse im iCal-Format“). Leer = Kalender aus. Gehört in `config.local.json`, die Adresse wie ein Passwort behandeln |
| `vaultInbox` | Zielordner für „Neue Notiz" (leer = Button aus) |
| `claudeCommand` | Fallback, wenn keine Claude-Code-Session bekannt ist |

Log: `%APPDATA%\Notch\notch.log`

## Events senden

Lokaler HTTP-Endpunkt `http://localhost:47321`, geschützt mit einem Token in `%APPDATA%\Notch\token` (oder Umgebungsvariable `NOTCH_TOKEN`).

```powershell
python scripts\notch_send.py --source meinskript --kind running --title "Import" --subtitle "läuft …"
python scripts\notch_send.py --source meinskript --kind done --title "Import fertig" --subtitle "42 Dateien"
python scripts\notch_send.py --source meinskript --dismiss
```

Arten: `running`, `input_needed`, `error`, `done`, `timer`, `info`. Mit `--action id:Label[:primary]` und `--wait 30` lassen sich Buttons anzeigen und die Auswahl abwarten. Läuft das Notch nicht, endet das Skript nach max. 1 s still.

**Claude-Code-Hooks:** Block aus `scripts/claude-hooks.json` in `%USERPROFILE%\.claude\settings.json` übernehmen, am besten mit vollem Pfad zu `python.exe`.

## Entwicklung

```
src/Notch.App/
├─ Views/IslandWindow.xaml(.cs)   Insel, Animationen
├─ ViewModels/IslandViewModel.cs  Zustände (Idle/Compact/Expanded/Large)
├─ Services/EventServer.cs        HTTP-Endpunkt
├─ Services/EventResolver.cs      Prioritäten, Queue, Ausblenden
├─ Services/*Service.cs           Hotkey, Tray, Timer, Spotify, WhatsApp, Peek, Kalender, Systemstatus
├─ Services/DropMailController.cs Datei-Drop, Panel-Ablauf (Views/DropPanelWindow)
├─ Services/ClaudeClient.cs       Anthropic-API (Analyse, Mail-Entwurf)
├─ Services/ClaudeDesktopMonitor.cs  Claude-Desktop-Status
scripts/
├─ notch_send.py      Client für eigene Skripte
├─ claude_hook.py     Claude-Code-Hook
├─ test-notch.ps1     Smoke-Test mit Screenshots → test-results/ (Doppelklick: test.cmd)
└─ update-notch.ps1   Pull + Build + Neustart
```

## Lizenz

[MIT](LICENSE)
