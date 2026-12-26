# MCP Deutsche Bahn

Kleiner MCP-Server für die Reiseplanung: „Welche Züge fahren am 23.1. ab 10 Uhr von Achern nach Karlsruhe, und von welchem Gleis?“ Azure Function (.NET 10, Flex Consumption) mit Anmeldung über Entra ID, gebaut mit [Sentinel Seed](https://github.com/blackforestsentinel/seed-template) v0.24.0.

| Werkzeug | Zweck |
| --- | --- |
| `verbindungen_suchen` | Verbindungen ab einem Zeitpunkt: Zeiten, Gleise, Umstiege, dazu Verspätung, Gleiswechsel und Ausfall, soweit Echtzeitdaten vorliegen |
| `bahnhof_suchen` | Kennungen von Bahnhöfen, falls ein Name mehrdeutig ist |

## Datenquelle

Die Daten kommen von [Transitous](https://transitous.org), einem freien Gemeinschaftsprojekt auf Basis offener Fahrplandaten (für Deutschland DELFI). Ein API-Key ist nicht nötig. Am 26.12.2026 reichte der geladene Fahrplan bis zum 14.03.2027.

| Alternative | Warum nicht |
| --- | --- |
| DB Timetables (DB API Marketplace) | Plandaten nach unserer Kenntnis nur für die nächsten Stunden; nicht nachgeprüft |
| DB OpenBoards (wie [db-timetable-mcp](https://github.com/jorekai/db-timetable-mcp) v3) | Nur Tafeln je Bahnhof, keine Verbindungen; Nutzungsbedingungen schränken die Nutzung ein |
| Schnittstelle von bahn.de | Nicht dokumentiert, Nutzung braucht streng genommen eine Erlaubnis, blockt laut [db-vendo-client](https://github.com/public-transport/db-vendo-client) aggressiv |

**[Nutzungsregeln von Transitous](https://transitous.org/api/), die dieses Projekt einhalten muss:**

- nur nicht kommerziell, also privat;
- Quellcode öffentlich unter einer Open-Source-Lizenz (vorher ist nur leichtes Testen in Ordnung);
- Name, Version und Kontakt im User-Agent: `Bahn__Kontakt` in `project.yaml`, ohne den Eintrag fragt die App nichts ab;
- sichtbarer Link auf <https://transitous.org/sources/>: steht hier und in jeder Antwort unter `quelle`.

Alle Angaben ohne Gewähr. Vor der Abfahrt gilt die Anzeige am Bahnhof.

## Schutz vor zu vielen Anfragen

Jede Anfrage nach draußen geht durch `api/Api/Bahn/BahnDrossel.cs`. Die Werte stehen fest im Code, damit keine Einstellung sie aushebelt.

| Schutz | Wert |
| --- | --- |
| Dauerlast | Vorrat von 20 Anfragen, alle 3 Minuten eine dazu: höchstens 500 in 24 Stunden. Transitous möchte ab 720 gefragt werden |
| Abstand | mindestens 2 Sekunden zwischen zwei Anfragen; wer länger als 10 Sekunden warten müsste, wird abgelehnt |
| Wiederholungen | keine automatischen |
| Pause nach Fehlern | 1 Minute, dann jeweils doppelt so lang bis 1 Stunde; bei 429, 401 oder 403 mindestens 15 Minuten; ein längeres `Retry-After` gilt immer |
| Zwischenspeicher | Bahnhöfe 1 Tag, Verbindungen 2 Minuten (Abfahrt in mehr als 24 Stunden: 6 Stunden); gleiche gleichzeitige Fragen lösen eine Anfrage aus |
| Instanzen | `maxInstances: 1`, denn die Drossel zählt je Instanz; `ProjektTests` prüft es |

Eine neue Suche braucht bis zu drei Anfragen (Start, Ziel, Verbindung) und dauert deshalb gut 4 Sekunden, mit bekannten Bahnhöfen nur eine.

**Grenze:** Der Zähler liegt im Speicher. Startet die Function neu, etwa nach einer Ruhephase, ist der Vorrat wieder voll.

## Inbetriebnahme

Umgebung `prod`, Adresse `https://bahn-mcp.verycautious.de/api/mcp`.

1. Pipeline `seed-scaffold` starten (`createProject`, dann `new`): Name `mcp-deutsche-bahn`, `sso` und `mcp` an, Frontend aus, Umgebung `prod`. Danach die Dateien dieses Repos übernehmen, aber **`azure-pipelines.yml` und in `project.yaml` die Zeile `createResourceGroups` vom Scaffold behalten**: Service Connection und Terraform-State hier sind Platzhalter.
2. Infrastruktur in der Pipeline freigeben.
3. DNS, Bindung und Zertifikat für die Domain: README von seed-template, Abschnitt „Eigene Domain für Claude“.
4. In Entra die Administratorzustimmung für `mcp-deutsche-bahn-prod-mcp` erteilen und an der Enterprise App der API die Rolle `Reisende` zuweisen. Ohne Rolle gibt es kein Token.
5. In Claude als Connector hinzufügen: URL = Terraform-Output `mcp_url`, OAuth Client ID = `mcp_client_id`, Client Secret leer.

Wer das Projekt selbst betreibt, trägt in `project.yaml` eigene Werte für `Bahn__Kontakt`, `mcp.customDomain` und `owner` ein.

## Lokal entwickeln

Voraussetzungen: .NET SDK 10, Azure Functions Core Tools ab 4.13.0.

```bash
cd api/Api
cp local.settings.sample.json local.settings.json   # eigenen Bahn__Kontakt eintragen
func start
claude mcp add --transport http bahn-lokal http://localhost:7071/api/mcp
```

Lokal gilt `Auth__Mode=Local`: kein Token nötig, jede Anfrage läuft mit der Rolle `Reisende`. In Azure startet die API damit nicht.

Tests: `dotnet test --solution api/Api.slnx`. Sie brauchen kein Netz; die Antworten unter `api/Api.Tests/Bahn/Antworten` stammen gekürzt von Transitous. Regeln für Änderungen: `AGENTS.md`.

## Endpunkte

Die Tabelle schreibt der Build. Dazu kommen `/api/mcp` und `/api/.well-known/oauth-protected-resource` aus `Bfs.Seed.Mcp`.

<!-- seed:endpoints:start -->

| Methode | Pfad | operationId | Zusammenfassung | Capability | Deprecated |
| --- | --- | --- | --- | --- | --- |
| GET | `/api/health` | `GetHealth` | Status der API abrufen | anonym |  |
| GET | `/api/me` | `GetMe` | Angemeldete Person abrufen | ohne Rolle |  |

<!-- seed:endpoints:end -->
