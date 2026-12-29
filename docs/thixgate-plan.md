# ThixGate – Plan

**ThixGate ist ein eigener Remote-Manager** aus der Reihe der Thix-Apps (Avalonia, Windows und macOS, eine Codebasis,
verteilt über MatLauncher) – so wie Royal TS oder mRemoteNG: eigene Bibliothek, eigener Tresor für Zugangsdaten,
eigene Verbindungen. **Er braucht Matgate nicht.**

**Matgate ist optional** – ein Zusatz, den man in ThixGate einrichten kann:

1. **Bibliothek holen:** Ordner und Verbindungen aus einem Matgate-Konto übernehmen und aktuell halten.
2. **Über Matgate verbinden:** für Ziele, die man von hier aus nicht erreicht (anderes Netz, nur über das Gateway
   offen), geht die Verbindung durch Matgate.

---

## Aufbau

```
Mat.Remote            gemeinsame Bibliothek (aus Matgate herausgelöst): RDP, VNC, Zwischenablage, Ton, Kanäle
                      - genutzt von Matgate (Server, Bild als H.264 in den Browser)
                      - und von ThixGate (Bild direkt auf den Bildschirm, kein Video-Umweg)

ThixGate/             eigenes Repo, Aufbau wie ThixTunnel/ThixClip
  src/ThixGate.Core   Bibliothek, Tresor, Import/Export, Verbindungs-Logik, Matgate-Anbindung (optional)
  src/ThixGate        Avalonia-App: Baum, Tabs, Sitzungsansichten, Terminal, Einstellungen
  tests/
```

Warum das gut geht:

- Die Engine in `Matgate/Display` (~19.000 Zeilen C#) hängt nicht an ASP.NET; sie spricht nur mit einer kleinen
  Schnittstelle (`IScreenHost`: geänderte Bildbereiche, Mauszeiger, Ton, Zwischenablage, Anmeldedaten nachfragen).
  ThixGate implementiert diese Schnittstelle und zeichnet das Bild direkt – einfacher und schneller als im Browser.
- SSH gibt es mit SSH.NET schon in Matgate; Sprungserver und Tunnel hat ThixTunnel – dessen Kern kann mitgenutzt werden.
- Design, Verteilung, Updates: wie bei den anderen Thix-Apps.

---

## Was geteilt wird – und was nicht

Geteilt wird alles **ohne Oberfläche und ohne Server-Eigenheiten**, in drei Paketen:

| Paket | Inhalt | Nutzen |
|---|---|---|
| `Mat.Remote` | RDP, VNC (Engines, Kanäle, Zwischenablage, Ton); Datei-Clients SFTP/SMB/FTP/WebDAV; Datenbanken (SQL Server, MySQL, PostgreSQL) | eine Engine, Fehler werden einmal behoben |
| `Mat.Remote.Connections` | das **Verbindungsmodell** (Art, Host, Port, Optionen je Protokoll: Tastatur, Farbtiefe, Laufwerke, Gateway …), Ordner, „gespeicherte Zugangsdaten“ als Verweis; Prüfung und Normalisierung; daraus die Engine-Optionen bauen; **Import/Export** (`.rdp`, RDCMan, mRemoteNG) | eine Verbindung bedeutet in beiden dasselbe; Import gibt es dann auch in Matgate |
| `Mat.Remote.Contracts` | die Typen der App-Schnittstelle (Bibliothek, Ereignisse, Durchleitung) | Matgate und ThixGate können nicht auseinanderlaufen |

**Nicht** geteilt wird: Speicherung (Matgates JSON-Store mit Benutzern, Gruppen, Rechten vs. ThixGates Datei),
Verschlüsselung (Matgates SecretProtector vs. DPAPI/Schlüsselbund), Rechte-Logik (bleibt auf dem Server, die App
bekommt nur das Ergebnis) und natürlich jede Oberfläche.

Dafür muss Matgates `ServerEndpoint` aufgeteilt werden: der Teil „was ist die Verbindung“ wandert ins gemeinsame Modell,
der Teil „wem gehört sie, wer darf was, wie wird sie gespeichert“ bleibt in Matgate. Das ist der heikelste Umbau –
Matgates gespeicherte Daten müssen unverändert lesbar bleiben.

## Stufe 0 – Engine herauslösen (in Matgate) – **erledigt (0.55.1)**

- `Rdp`, `Vnc`, `Video`, `RdpBackend`, `VncBackend`, `ScreenBackend`, `ScreenAudio` liegen jetzt im Projekt
  `Mat.Remote/` (net10.0, ohne ASP.NET); Matgate verweist darauf. In Matgate bleibt nur `ScreenSession` (Bild als H.264
  in den Browser). Der H.264-Encoder (`Video`) ist mit umgezogen, weil `ScreenQuality` (das auch RDP steuert) an ihm hängt –
  so musste keine Zeile Engine-Code geändert werden.
- Die Namespaces bleiben `Matgate.Display.*`: nichts an Matgates Code oder Daten ändert sich.
- Neu: `ScreenBackends.Create(target, host)` – der öffentliche Weg in die Engine (Matgates `DisplayBridge` nutzt ihn auch).
- Unit-Tests, Agent, Dockerfile und Workflows zeigen auf die neuen Pfade; alle Tests grün, das Docker-Image baut.
- Weitergabe an ThixGate: **Git-Submodul** (`external/Matgate` in ThixGate, Projektverweis auf `Mat.Remote`).

**Größe:** 1–2 Releases für `Mat.Remote`; 2–3 weitere für `Mat.Remote.Connections` (Modell aus `ServerEndpoint`
herauslösen, Daten bleiben kompatibel, Import/Export) – das kann auch parallel zu Stufe 1 laufen.

## Stufe 1 – ThixGate für sich (ohne Matgate)

- **Bibliothek:** Ordner, Unterordner, Verbindungen (RDP, VNC, SSH; Name, Adresse, Port, Optionen, Notiz, Farbe),
  Favoriten, zuletzt benutzt, Suche, Reihenfolge per Ziehen. Gespeichert als Datei im Benutzerprofil.
- **Tresor:** Zugangsdaten zentral, mehrfach verwendbar („gespeicherte Zugangsdaten“ wie in Matgate), verschlüsselt mit
  DPAPI (Windows) bzw. Schlüsselbund (macOS), optional zusätzlich mit Master-Passwort.
- **Sitzungen direkt:** RDP und VNC über `Mat.Remote`, Bild nativ gezeichnet; Maus, Tastatur (Scancodes, Win-Taste,
  Alt+Tab im Vollbild), Rad, Auflösung folgt dem Fenster, mehrere Monitore später. **Zwischenablage mit echten Dateien in
  beide Richtungen** (nativ möglich, im Browser nicht). Ton.
- **SSH-Terminal** (SSH.NET + Terminal-Steuerelement), Schlüssel, Sprungserver über ThixTunnel-Kern.
- **Oberfläche wie Matgate:** Seitenleiste, Tabs (auch als eigene Fenster), Statusleiste (Zustand, Bilder/s, Latenz),
  Rechtsklick-Menüs, eigene Dialoge.
- **Import:** `.rdp`-Dateien, RDCMan, mRemoteNG (CSV/XML); **Export** der eigenen Bibliothek.
- Verpackung, Signierung, MatLauncher-Eintrag.

**Größe:** der größte Brocken, etwa 8–12 Releases.

## Stufe 2 – Matgate als Zusatz – **erledigt (Matgate 0.56.0, ThixGate 0.2)**

So ist es gebaut (`Matgate/Web/EndpointMapping.App.cs`, `Services/AppDeviceStore.cs`, `AppLibrary.cs`, `AppRelay.cs`):

| Weg | Was |
|---|---|
| `GET /app/authorize?client_id=thixgate&redirect_uri=http://127.0.0.1:<port>/…&code_challenge=…&code_challenge_method=S256&state=…&device=<Name>` | „ThixGate auf *Gerät* zulassen?“ für den im Browser Angemeldeten (sonst erst `/login`, auch SSO und TOTP); nur Rücksprung auf Loopback mit Port |
| `POST /app/authorize` | Zulassen → Einmal-Code (2 Minuten) an die Rücksprungadresse; Abbrechen → `error=access_denied` |
| `POST /app/api/token` `{code, codeVerifier, redirectUri}` | Code + PKCE-Verifier → Geräte-Token `mgd_…` (nur sein SHA-256 in `app-devices.json`); Ratenbremse wie die Anmeldung |
| `GET /app/api/me`, `GET /app/api/library` | Benutzer; RDP/VNC/SSH mit mindestens „Verbinden“, Ordner, **ohne** Passwort/Schlüssel; `ETag` = Revision (304) |
| `GET /app/api/relay/{id}` (WebSocket) | eine TCP-Verbindung zu Host/Port genau dieser Verbindung (auch durch ihren Tunnel), binär in beide Richtungen; protokolliert |
| `GET /app/api/relay/{id}/latency` | wie weit der Host von Matgate ist, auf der offenen Durchleitung dieses Geräts: `{"hostMs": 12.3}` (null: keine offen oder durch einen Tunnel); bei einer Sitzung auf Matgate steht dasselbe als `hostRtt` in `screen.stats` |
| `POST /app/api/logout`, Einstellungen → Sicherheit → Geräte | Gerät abmelden; mit dem Benutzer gehen auch seine Geräte |

Alles unter `/app/api` gilt nur mit `Authorization: Bearer` – das Cookie des Browsers zählt dort nicht. „Nur lesen“-Verbindungen
gehen nicht durch die Durchleitung: eine App mit eigener Engine könnte sie nicht schreibgeschützt halten (seit Stufe 3: als Sitzung auf Matgate). Die Bibliothek wird abgefragt
(alle 5 Minuten und auf Knopfdruck, dank ETag billig), einen Ereignis-Strom gibt es noch nicht.

In ThixGate: Matgate › Anmelden (Browser, Rückkehr auf 127.0.0.1), Tab „Verbindungen“ (Verbinden, In Bibliothek übernehmen),
je eigener Verbindung „Verbinden über“ ein Matgate **und** die Verbindung dort, über die durchgeleitet wird – die
Durchleitung ist kein offener Proxy. Die Anmeldung und das Passwort kommen von ThixGate.

**Ursprünglicher Plan – auf Matgate-Seite (2–3 Releases):**

- **App-Anmeldung:** ThixGate öffnet den Browser, Anmeldung wie gewohnt (Passwort, TOTP, MatIdentity, Entra),
  „ThixGate auf *Gerät* zulassen“ → Geräte-Token (PKCE, Rückkehr über 127.0.0.1). Token nur als Hash in Matgate; in
  ThixGate im Tresor. **Konto → Geräte** zum Abmelden je Gerät.
- **Bibliothek:** `GET /app/api/library` – Ordner und Verbindungen, die der Benutzer sehen darf, mit seinen Rechten,
  **ohne Passwörter**; Änderungen per Ereignis-Strom.
- **Durchleitung (Gateway):** `/app/api/relay/{verbindung}` – ein WebSocket, über den Matgate eine TCP-Verbindung zum
  Host/Port **genau dieser Verbindung** öffnet (kein offener Proxy; Rechte „verbinden“ geprüft; protokolliert). ThixGate
  fährt darüber seine eigene Engine – volle Qualität, Zugangsdaten aus dem eigenen Tresor.

**In ThixGate (1–2 Releases):**

- Einstellungen → **Matgate-Konten** (mehrere möglich): verbinden, abmelden.
- Die Matgate-Bibliothek erscheint als eigener Bereich im Baum („Aus Matgate: *Server*“), schreibgeschützt und
  aktuell gehalten; einzelne Verbindungen lassen sich in die eigene Bibliothek **kopieren**.
- Je Verbindung **„Verbinden über“: direkt / Matgate *X*** – auch für eigene Verbindungen.

## Stufe 3 – Sitzung auf Matgate, Zurückschreiben – **erledigt (Matgate 0.58.0, ThixGate 0.3)**

So ist es gebaut (`Matgate/Web/EndpointMapping.AppScreen.cs`, `Services/AppLibrary.cs`, `Display/ScreenSession.cs`):

| Weg | Was |
|---|---|
| `GET /app/api/screen/{id}?quality=&resolution=&fitWidth=&fitHeight=&picture=` (WebSocket) | eine Sitzung von Matgates eigener Engine (RDP, VNC; auch durch den Tunnel) mit **Matgates** Anmeldung – fehlt sie, fragt Matgate (`screen.auth`) und die Antwort geht an Matgate. Dasselbe Bildschirm-Protokoll wie die Bildschirm-Seite des Browsers, nur das Bild kommt als `screen.tiles`: das geänderte Rechteck als BGRX-Zeilen in zlib, je Stück mit `screen.ack` quittiert (dieselbe Taktung wie H.264). Mit `picture=h264` (0.104.1) kommt stattdessen `screen.video` wie im Browser (Annex B, je Bild `seq`, `key`, `width`, `height`, quittiert nach dem Dekodieren); `picture` in `screen.ready` sagt, was es wurde – ohne OpenH264 auf Matgate und bei älteren Matgates bleiben es Kacheln. Mit „Nur lesen“ kommt das Bild, aber keine Taste und kein Zeiger geht durch. Noch ohne Zwischenablage und Ton; endet mit dem Socket; protokolliert |
| `GET /app/api/screen/{id}/clip?session=&token=&index=` (0.100.0) | eine am entfernten Rechner kopierte Datei, solange sie dort in der Zwischenablage liegt: `session` aus `screen.ready` (`clipFetch` sagt, dass es geht), `token` und Nummer aus `screen.clip` (`kind: files`). Nur für den Benutzer dieser Sitzung, nicht mit „Nur lesen“ |
| `GET /app/api/ssh/{id}/terminal?cols=&rows=&session=` (WebSocket, 0.75.0) | eine SSH-Verbindung als Terminal auf Matgate für eine App (MatGate auf iPhone/iPad): derselbe Terminal-Draht wie die Browserseite (`/api/ssh/{id}/terminal-socket`) – Binärnachrichten sind die Bytes des Terminals in beide Richtungen, Text-JSON von der App `resize` {cols, rows} und `kill` (Trennen), von Matgate `ready` {attached}, `error` {message}, `exit` {code}. **Matgates** Anmeldung: die gespeicherte, sonst fragt Matgate IM Terminal („login as:“, Passwort). Mit „Nur lesen“ geht keine Taste durch. Die Shell bleibt so lange wie „Weiterlaufen lassen“ des Benutzers, dieselbe `session` holt sie zurück (`attached`, dann das zuletzt Ausgegebene). Geräte-Token statt Cookie, daher ohne Origin-Prüfung; ab „Nur lesen“ (`AppLibrary.CanOpenTerminal`); protokolliert. `GET /app/api/me` nennt dazu `features` (`screen`, `terminal`) |
| `GET /app/api/db/{id}/databases\|objects\|rows\|table`, `POST …/query\|cancel` (0.80.0) | die Endpunkte des Datenbank-Browsers (`/api/db/{id}/…`) für eine App mit Geräte-Token statt Cookie (ohne CSRF): **Matgates** gespeicherte Anmeldung; ohne eine antwortet Matgate 401 mit `needsLogin` – die App fragt und schickt sie bei jeder Anfrage als `X-Matgate-Db-User`/`X-Matgate-Db-Password` (nie in der Adresse, nirgends gespeichert). Jede andere 401 = abgemeldet. „Nur lesen“ gilt wie im Browser; Abfragen werden protokolliert (`EndpointMapping.AppData.cs`). `features` nennt `database` |
| `POST /app/api/website/{id}/open` (0.80.0) | eine Website für die Web-Ansicht einer App: `{available, url, address}` oder `{available: false, reason: "remoteBrowser"\|"noAddress"}`. Mit Hostnamen für Websites (`MATGATE_WEBSITE_HOST`) die eigene Adresse mit Ticket wie für einen Browser-Tab; sonst `/app/website/enter?t=…`: ein Ticket für eine Minute und einen Aufruf, das DIESE Web-Ansicht mit einem Cookie anmeldet, dessen Sitzung nur `/website/{id}/…` erreicht (`UseAppWebsiteScope`, alles andere 403) und mit dem Gerät, dem Benutzer oder nach acht Stunden endet; weiter direkt auf einen eigenen Tab (`/website/{id}/{guid}/proxy/`). `features` nennt `website` |
| `GET /app/api/files/{id}/list\|download?path=`, `POST …/upload\|mkdir\|rename\|move\|copy\|delete` (0.102.0) | die Endpunkte des Dateimanagers (`/api/files/{id}/…`) für eine App mit Geräte-Token statt Cookie (ohne CSRF), für die Dateiverbindungen der Bibliothek (SFTP, FTP, SMB, WebDAV; ab „Verbinden“): **Matgates** gespeicherte Anmeldung. Ordnerbeschränkung und „Nur lesen“ gelten wie im Browser (`RequireFileServerAsync`). **Anfragen:** `upload` als multipart mit `path` (Ordner), `overwrite` (`true`/`false`, fehlt = `false`) und `file` (auch leer, Name als UTF-8, ohne Größengrenze); sonst JSON: `mkdir` {path, name}, `rename` {path, name}, `move` {paths, destinationPath}, `copy` {paths, destinationPath, overwrite}, `delete` {paths}. **Antworten:** `list` nennt neben `path`, `parentPath`, `entries` {name, path, isDirectory, size, modifiedAt} auch `readOnly`; `download` kommt mit Länge (WebDAV nicht immer) und bricht ab, wenn der Server abbricht; sonst {ok: true}. **Fehler** immer mit `error` (Worte) und, wo es klar ist, `code`: 404 `notFound` (auch die Verbindung selbst), 409 `exists`, 403 `readOnly`, 400 `signIn` (der Server hinter der Verbindung lehnt die Anmeldung ab) und `unreachable`; alles andere 400 ohne `code`. 401 heißt nur: das Gerät ist abgemeldet. Geprüft wird alles, was eine Anfrage nennt, vor der ersten Änderung; Ordner und Datei ersetzen einander nie. `move` und `rename` nehmen das Umbenennen des Servers (SFTP, FTP, SMB, WebDAV `MOVE`); nur wo das nicht geht, wird kopiert und das Original erst gelöscht, wenn die Kopie geprüft ist. Ein Ordner, in dem eine Verknüpfung auf einen Ordner liegt, wird nicht kopiert (400). Schreibendes wird protokolliert (`EndpointMapping.AppFiles.cs`). `features` nennt `files` |
| `GET /app/api/library` | zusätzlich RDP/VNC mit „Nur lesen“ (Level `ReadOnly`: nur als Sitzung auf Matgate), je Verbindung `canDelete`, beim Benutzer `canCreatePrivate`/`canCreateShared`. Seit 0.103.0 je Verbindung `hasPassword` und `hasPrivateKey`: ob sie selbst ein Passwort oder einen Schlüssel hat (bei gespeicherten Zugangsdaten beide `false`; `hasStoredLogin` zählt diese mit) |
| `POST /app/api/connections` | neue Verbindung (alle Arten der Bibliothek), auf Wunsch mit `password` und `privateKey` (0.103.0): eigene mit „Verbindungen anlegen“, geteilte mit „Verbindungen verwalten“ |
| `PUT /app/api/connections/{id}` | ändern mit „Bearbeiten“ – nur was die Verbindung ist (Name, Adresse, Port, Benutzer, Domäne, Ordner, Notiz, Tastatur, Zertifikat, je nach Art `url`, `rootPath`, `database`) und seit 0.103.0 ihre eigene Anmeldung: `password` (höchstens 1024 Zeichen, nicht gekürzt) und `privateKey` (nur SSH/SFTP). Fehlt ein Feld oder ist es `null`, bleibt es; `""` entfernt Passwort oder Schlüssel. Sie werden verschlüsselt gespeichert wie im Formular und **nie** zurückgegeben, protokolliert oder in einem Fehler genannt. Nutzt die Verbindung gespeicherte Zugangsdaten, lehnt Matgate beide ab (400 `credential`). Protokoll, Zugangsdaten, Tunnel, Besitzer und Rechte bleiben; der Ordner ist frei wählbar wie im Formular – kommt das eigene Recht vom alten Ordner, nennt die Antwort das neue `level`. Fehler: `{error, field}` mit 400 `required`, `too_long`, `invalid`, `protocol`, `protocol_fixed`, `credential`, `invalid_request`, dazu 403 `forbidden`, 404 `not_found`. `features` nennt `connectionLogin` |
| `DELETE /app/api/connections/{id}` | löschen mit „Verwalten“ (oder als Verwalter einer geteilten, außer einem Gerät aus MatDesk), wie im Formular |

**Warum Kacheln statt H.264:** ThixGate läuft auf Windows und macOS; ein H.264-Decoder wäre je Plattform eigener
nativer Code (Media Foundation, VideoToolbox), auf dem Mac von hier aus nicht prüfbar. Die Kacheln sind verlustfrei
(Text sofort scharf), brauchen auf Matgate keine OpenH264-Bibliothek und auf dem Gerät nur .NET. Mehr Daten bei
bewegten Bildern – für ein Telefon unterwegs zu viele: MatGate auf iPhone und iPad fragt deshalb seit 0.104.1 nach H.264 (`picture=h264`).

In ThixGate: je Verbindung über Matgate (RDP/VNC) **„Sitzung auf Matgate“** (Gateway-Tab); aus der Matgate-Bibliothek
gehen Verbindungen mit in Matgate gespeichertem Passwort und „Nur lesen“ von selbst so. Im Tab „Verbindungen“ eines
Matgate: **Neu in Matgate, Bearbeiten, Löschen** – soweit Matgate es erlaubt.

## Stufe 4 – Dateien, Datenbanken, Websites – **erledigt (Matgate 0.59.0, ThixGate 0.4)**

**In Matgate:** die Datei-Clients (SFTP, FTP, SMB, WebDAV) stehen jetzt in `Mat.Remote/Files` (`RemoteFiles` mit
`FileTarget`, dazu `FileOperations`: kopieren auch zwischen zwei Verbindungen, verschieben, umbenennen, ZIP, entpacken,
einen Ordner hochladen), die Datenbank-Anbindung (SQL Server, MySQL, PostgreSQL: Katalog, Abfragen mit mehreren Ergebnissen,
Abbrechen, Zeilen bearbeiten, Tabellen entwerfen, Plan, Export, Nur-lesen-Schutz) in `Mat.Remote/Database` (`DatabaseGateway`
mit `DatabaseTarget`). Matgates `FileGatewayService` behält nur seine eigenen Ablagen (lokal, Agent) und die Prüfung auf
Nur lesen; `FileTargets` / `DatabaseTargets` machen aus einem `ServerEndpoint` das Ziel.

**App-Schnittstelle:** die Bibliothek enthält auch Dateien (`sftp`, `ftp`, `smb`, `webdav`), Websites (`website`) und
Datenbanken (`mssql`, `mysql`, `postgres`) mit „Verbinden“ – dazu `url`, `rootPath` und `database`; Zurückschreiben
kennt dieselben Arten und Felder. Die Durchleitung trägt alle außer FTP (das öffnet weitere Verbindungen für seine Daten); für
eine Website geht sie zu Host und Port ihrer Adresse.

**In ThixGate:** Dateimanager, SQL-Browser und Website als Tabs – mit ThixGates eigener Anmeldung (Matgate gibt kein Passwort
heraus).

## Stufe 4b – was nur ein Programm auf dem eigenen Computer kann ✅

In `Mat.Remote` (`ScreenLocal.cs`), nur von ThixGate gesetzt – Matgates Server nutzt nichts davon:

- **Mehrere Monitore** (`ScreenTarget.Monitors`): der Desktop über zwei oder mehr Monitore des Computers (Client Monitor Data,
  der primäre bei 0,0); die Größe folgt dann nicht dem Fenster.
- **Laufwerke** (`ScreenTarget.Drives`): Ordner des Computers als Laufwerke der Sitzung (MS-RDPEFS, `DriveDevice` im
  Gerätekanal `rdpdr`): öffnen, lesen, schreiben, auflisten, umbenennen, löschen, Datenträger-Angaben; nichts außerhalb des Ordners.
- **Zwischenablage mit Dateipfaden** (`IScreenLocalClipboard.ClipLocalFiles`): Dateien und Ordner ohne vorheriges Kopieren.
- **Messwerte** (`IScreenMeter`): empfangene Bytes und die Laufzeit der TCP-Verbindung, wie das Betriebssystem sie misst
  (`TcpRoundTrip`: Windows SIO_TCP_INFO, macOS TCP_CONNECTION_INFO, Linux TCP_INFO).

## Stufe 5 – später

- H.264 auch für ThixGate (die Sitzung auf Matgate nimmt dort weiter Kacheln).
- Ereignis-Strom statt Abfragen der Bibliothek.
- Matgates Datei-Endpunkte auf `FileOperations` umstellen (heute noch eigener Code für Kopieren, ZIP, Entpacken).
- Websites mit Matgates Anmeldung (Browser-Farm, Proxmox), weitere Protokolle, iPhone/Android über Avalonia.

## Stufe 6 – MatGate Agent in der App (Matgate 0.107.0)

Anlass (29.12.2026): „Warum kann ich über die Desktop App nicht drauf zugreifen? Und warum kann ich da mit einem Button nicht die
Installation starten von dem Agent?“

**Öffnen.** Verbindungen vom Typ „Agent“ stehen wie alle anderen in Baum und Liste. Ein Doppelklick öffnet das Erste, was der Agent
diesem Benutzer anbietet: **Bildschirm**, sonst **Dateien**, sonst **Terminal**. Die übrigen Dienste stehen daneben als Knopf und in der
Leiste der Sitzung. Alles läuft durch MatGate; die App baut nie selbst eine Verbindung zum Agenten auf.

| Weg | Was |
|---|---|
| `GET /app/api/library?agents=1` | die Bibliothek samt Agenten. Ohne `agents=1` fehlen sie: ältere Apps zeigten sonst etwas, das sie nicht öffnen |
| `GET /app/api/agent/{id}` | `online`, Rechnername, System, Version und `services` (`kind` screen, files, terminal; `id`, `title`, `watchOnly`) in der Reihenfolge, in der die App sie öffnet. Nicht erreichbar: `offline` = `notConnected` (meldet sich selbst, tut es gerade nicht) oder `unreachable` |
| `/app/api/agent/{id}/screen?picture=&quality=&resolution=…` (WebSocket) | der Bildschirm im Protokoll der Stufe 3 (`tiles` oder `h264`); `…/screen/clip` holt eine dort kopierte Datei |
| `/app/api/agent/{id}/terminal?plugin=&session=&cols=&rows=` (WebSocket) | ein Programm des Agenten: Ausgabe und Tasten binär, `resize` und `kill` als JSON – wie im Browser |
| `/app/api/files/{id}/…` | die Dateien, wie bei jeder Datei-Verbindung |

**Rechte** entscheidet MatGate wie im Browser: „Nur lesen“ sieht nur den Bildschirm; Steuern und Terminal brauchen
`AccessResolver.CanUseAgentTerminal`; wer auf einen Ordner beschränkt ist, bekommt nur die Dateien. Das Token und das Passwort eines
Agenten gehen nie an die App.

**Installieren.** Ein Knopf „Agent installieren“ bei einem Server, der es kann (`agent` in `features` von `GET /app/api/me`) und an dem der
Benutzer Verbindungen anlegen darf. Danach ist nichts abzutippen:

1. Die App erzeugt ein Token und legt die Verbindung an (`POST /app/api/connections`, `protocol: agent`, `password` = Token, ohne Adresse).
   Sie gehört dem Benutzer allein; freigeben kann er sie in MatGate.
2. Sie lädt den Agenten aus `agent-latest`, prüft ihn (`AgentPackage`) und startet `setup` mit Administratorrechten (`ElevatedAgent`). Das Token
   liegt nur in einer Datei, die der Agent nach dem Lesen löscht.
3. Der Agent meldet sich selbst bei MatGate (`/api/agent/attach`). Er hört nur auf 127.0.0.1: kein offener Port, kein Fingerabdruck.
4. Die App wartet, bis er da ist. Geht etwas schief, löscht sie die Verbindung wieder.

Ein Agent, der schon da ist, wird nie überschrieben. „Agent entfernen“ gibt es nur für den, den die App selbst eingerichtet hat.

**Ältere Server** kennen `agents=1` nicht und melden kein `agent`: Die App zeigt dann weder Agenten noch den Knopf.

## Offene Entscheidungen

- ~~`Mat.Remote` als Submodul oder NuGet-Paket?~~ Submodul.
- Master-Passwort für den Tresor: Pflicht, optional oder gar nicht?
- Import aus welchen Programmen zuerst (RDCMan, mRemoteNG, Royal TS, `.rdp`)?

## Risiken

- Bild schnell genug zeichnen (große Auflösungen, viele kleine Änderungen) – Avalonia `WriteableBitmap` bzw. GPU-Fläche.
- RDP gegen echte Windows-Server: Matgates Engine ist bisher vor allem gegen xrdp geprüft.
- macOS: Signierung, Notarisierung, Freigaben für das Abfangen von Tasten.
- Terminal-Steuerelement für Avalonia.

## MatGate für iPhone und iPad (Repository MatGateMobile, `ios/`; bis 13.12.2026 MatMobile `Apps/MatGate`) – Geräte-Anmeldung (Matgate 0.74.0)

Die iOS-App MatGate nutzt dieselbe App-Schnittstelle wie ThixGate (Bibliothek, Durchleitung, Sitzung auf Matgate). Nur die Anmeldung geht
anders: iOS kann keine Rückkehr auf `http://127.0.0.1:<port>` empfangen, darum meldet sich MatGate wie jede Mat-App auf dem Telefon mit einem
Code an (RFC 8628, MatKit `DeviceSignIn`), `EndpointMapping.AppDevice.cs`, `AppDeviceStore.StartDeviceSignIn`/`PollDeviceSignIn`:

| Weg | Was |
|---|---|
| `POST /app/api/device/start` `{client:"matgate-ios", deviceName}` | `{deviceCode, userCode:"ABCD-1234", verificationUrl:"<öffentlich>/app/device?code=…", interval:5, expiresIn:600}`; nur Apps in `AppClients.DeviceSignIn`; 20 je Minute und Adresse, höchstens 1000 offene |
| `POST /app/api/device/poll` `{deviceCode}` | 428 `authorization_pending` · 400 `access_denied` / `expired_token` (`{error, message, field}`) · 200 `{token:"mgd_…", accountName, deviceId, user}` genau einmal |
| `GET /app/device?code=` | nach der normalen Anmeldung (Passwort, TOTP, MatIdentity, Entra): „MatGate auf „…“ zulassen?“ mit dem Code groß und der Warnung, nur selbst gestartete Anmeldungen zuzulassen; ohne/mit falschem Code ein Eingabefeld |
| `POST /app/device` | Zulassen/Ablehnen (CSRF); danach „Fenster schließen und zur App zurückkehren“ |

Der lange Code wird nur als SHA-256 gehalten (im Speicher, 10 Minuten), der kurze ist unter den offenen eindeutig. Ein Gerät, das sich unter
demselben Namen wieder anmeldet, ersetzt seine frühere Anmeldung. Die Freigabeseite nennt Zeit und Adresse der Anfrage. Das Token ist ein normales
Geräte-Token (`mgd_…`) mit den Rechten von ThixGate, aber ohne Durchleitung (`AppClients.MayRelay`): MatGate verbindet nur als Sitzung auf
Matgate, die Zugangsdaten bleiben dort. `/app/authorize` lehnt `matgate-ios` ab (nur Code). In Einstellungen → Sicherheit → Geräte erscheint es als „MatGate“. Tests: `tests/unit/Access.Tests/AppDeviceSignInTests.cs`.
