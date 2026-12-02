# Produkt-Support- und Acceptance-Matrix

**Stand 30.11.2026.** Die Matrix beschreibt die öffentlich nutzbaren Ausführungspfade und ihre jeweilige Qualifikation. Die historischen Acceptance-Belege gelten für die dort getesteten Versionen und Profile. Der [Abnahmebericht für .NET 11](../reviews/2026-11-28-dotnet11-abnahme.md) und das [Laufprotokoll zum Maßnahmenplan](../reviews/2026-11-29-dotnet11-massnahmenplan.md#lokale-umsetzung-ab-29-november-2026) nennen die ausgeführten Verträge und offenen Betriebsnachweise.

## Statusdefinitionen

| Status | Verbindliche Bedeutung |
| --- | --- |
| `supported` | Über die öffentliche API end-to-end implementiert, relational gespeichert und durch einen erfolgreichen Vertragstest belegt. |
| `partial` | Ein klar benanntes Subset funktioniert, weitergehende Standardsemantik oder ein Betriebsnachweis fehlt. |
| `unsupported` | Nicht implementiert oder ohne belastbaren Ausführungsnachweis; darf nicht als produktionsfähig beworben werden. |

## BPMN

| Fähigkeit / Elementgruppe | Status | Nachweis und Grenze |
| --- | --- | --- |
| Sicheres XML-Parsing, Validierung und Deployment | `supported` | Deployment verwirft ungültiges/gefährliches XML, ermittelt den Process-Key aus dem Modell und persistiert Definition und Deployment. |
| Tenantbezogene Definition-Versionierung | `supported` | Versionen werden pro `TenantScope` und Process-Key fortgeschrieben; ein eindeutiger DB-Constraint verhindert Doppelversionen. |
| None Start/End Event und Sequence Flow | `supported` | Der persistente API-Runtime-Pfad führt den Prozess bis zum End- oder Wait-State aus und schreibt History/Outbox. |
| Service Task | `supported` | Registrierte Handler werden im Runtime-Übergang ausgeführt; Fehler suspendieren die Instanz und erzeugen einen persistenten Incident. |
| User Task: Erzeugen, Claim, Complete, Resume | `supported` | Task und Wait-Token sind persistent; Completion setzt denselben Prozessfluss fort. |
| Parallel Gateway Split/Join | `supported` | Persistente Join-Ankünfte und Isolation mehrerer Instanzen sind durch die Phase-1-Verträge belegt. |
| Exclusive und Inclusive Gateway | `supported` | Der persistente Runtime-Pfad wertet bedingte Flows gegen Prozessvariablen aus, verwendet den deklarierten Default-Flow und erzeugt bei fehlender Route einen Incident. API-Verträge belegen Exclusive-, Inclusive- und Mehrfachtreffer-Semantik. |
| Event-based Gateway | `supported` | Message-, Signal- und Timer-Catch-Branches werden als konkurrierende persistente Wait-States angelegt; der Gewinner konsumiert bzw. storniert Tokens, Subscriptions und Jobs genau einmal. |
| Complex Gateway | `supported` | Bedingte Mehrfachaktivierung, Default-Flow sowie persistente Joins mit ausgewerteter `activationCondition` sind durch FPS-BPMN-04/04B belegt. |
| Eingebetteter Subprozess | `supported` | Leere, verschachtelte und wartende Scopes, parallele/sequenzielle Multi-Instance-Subprozesse, wiederverwendbare interrupting/non-interrupting Event-Subprozesse sowie Call Activities mit persistenter Parent-/Child-Instanz und Parent-Fortsetzung sind durch FPS-BPMN-05, 08–09 und 12–16 belegt. |
| Timer Catch sowie interrupting und non-interrupting Boundary Timer | `supported` | Fällige Jobs, Wait-Token, Lease und genau eine Fortsetzung sind end-to-end getestet. Der nicht-unterbrechende Pfad lässt den angehängten Task aktiv. ISO-8601-`timeDate`-, `timeDuration`- und `timeCycle`-Angaben werden sicher in persistente Fälligkeiten überführt. |
| Message-/Signal-Catch und Correlation | `supported` | Persistente Subscriptions werden tenantbezogen korreliert bzw. gesendet, konsumiert und genau einmal fortgesetzt. |
| Kompensation | `supported` | Erfolgreich abgeschlossene Aktivitäten registrieren persistente Compensation-Subscriptions; standardkonforme Associations binden Boundary Events an Handler. Implizite Throws bleiben im aktuellen Scope, wiederholte Registrierungen werden nicht zusammengelegt und Handler laufen persistent, sequenziell und in umgekehrter Abschlussreihenfolge. Eingebettete Compensation Event Subprocesses sowie Transaction-Cancel mit vollständig abgeschlossener Kompensation vor dem Cancel-Boundary-Pfad sind durch P2-AC-03 und FPS-COMPENSATION-01 bis -04 belegt. |
| Error, Escalation, Cancel und Terminate | `supported` | Hierarchische Error-/Escalation-Auflösung unterstützt Boundary Events und Event-Subprozesse einschließlich Root-Scope; interrupting Catches stornieren Queue, Tokens, Tasks, Jobs und Subscriptions, non-interrupting Escalations erhalten den ursprünglichen Pfad. Transaction Cancel und Scope-/Root-Terminate sind persistent über FPS-BPMN-06–09 und 17–18 belegt. |
| Neustart, mehrere API-Replikate und Idempotenz | `supported` | Die gemeinsame relationale Inbox schützt konkurrierende Starts. Bei einer Kollision auf dem Inbox-Schlüssel laden SQLite, PostgreSQL und SQL Server das gespeicherte Ergebnis. SQL Server 2025 LocalDB wurde mit zwei API-Hosts, Neustart, zweitem Mandanten und einer unabhängigen Constraint-Verletzung geprüft. [SQL-Server-Vertrag](../../tests/VertexBPMN.Tests/Acceptance/SqlServerInboxClaimAcceptanceTests.cs) |
| Incident Recovery und Job Dead Letter | `supported` | Servicefehler erzeugen Incidents; Recovery setzt am betroffenen Knoten fort. Jobs besitzen Retry/Backoff, Lease und Dead-Letter-Zustand. |

## DMN

| Fähigkeit | Status | Nachweis und Grenze |
| --- | --- | --- |
| Einzelne Decision Table mit allen DMN-Hit-Policies | `supported` | `UNIQUE`, `FIRST`, `PRIORITY`, `ANY`, `COLLECT` samt `SUM`/`MIN`/`MAX`/`COUNT`, `RULE ORDER` und `OUTPUT ORDER` werden validiert und ausgewertet. PRIORITY/OUTPUT ORDER verwenden die deklarierten Output-Werte. |
| BPMN BusinessRuleTask-Integration | `supported` | Der persistente BPMN-Pfad löst direkte und Zeebe-kompatible Decision-Bindings tenantbezogen auf, wertet die persistierte DMN-Definition aus, persistiert Outputs/History/Outbox und routet nach dem Ergebnis. Fehler erzeugen einen Incident. |
| Vollständiges FEEL und DRD | `supported` | Eine gepinnte und reproduzierbar eingebettete FEEL-Laufzeit verarbeitet die vollständige Grammatik einschließlich Listen, Kontexte, Iterationen, Quantoren, temporaler Typen, Built-ins und kontextsensitiver Unary Tests; Syntaxfehler und Laufzeit-Warnings brechen fail-closed ab. Der gemeinsame API-/ProcessEngine-Pfad unterstützt mehrstufige, zyklusvalidierte Decision-Requirements-Graphen aus Decision Tables und Literal Expressions sowie Decision Services mit Output-, Encapsulated-Decision- und Input-Data-Referenzen. FPS-DMN-01 bis -05 belegen API- und lokalen Engine-Pfad. |

## CMMN

| Fähigkeit | Status | Nachweis und Grenze |
| --- | --- | --- |
| CMMN-Definition-API | `supported` | CMMN-1.1-Definitionen werden XML-sicher geparst, `definitionRef`-Verweise validiert, tenantbezogen persistent deployt und über REST sowie gRPC verwendet. |
| Case Lifecycle, Sentries, Discretionary Items und Wiederanlauf | `supported` | Case- und Plan-Item-Zustände, Case File und History sind relational persistent. Entry-/Exit-Sentries, OnParts/IfParts, verschachtelte Stages, Human-/Manual-/Service-Tasks, User Events und Discretionary Items laufen über REST, SDK, gRPC und MCP. Lifecycle- und Host-Neustart-Verträge belegen die Fortsetzung derselben Case-Instanz. |

## Plattform- und Betriebsfunktionen

| Fähigkeit | Status | Nachweis und Grenze |
| --- | --- | --- |
| REST API und .NET SDK für Deployment/Start | `supported` | REST startet qualifizierte BPMN-Modelle bis End-/Wait-State; die zentralen Verträge laufen über einen echten API-Host. |
| gRPC | `supported` | Die zwei CMMN-gRPC-Verträge verwenden dieselbe persistente Case-Runtime wie REST. Die Bezeichnung MCP im zweiten Protokoll steht für Managed Case Processing. Der separate JSON-RPC-Adapter für KI-Werkzeuge hat einen eigenen Funktions- und Sicherheitsumfang. |
| Eigenständiger BPMN-JSON-RPC-Adapter | `supported` | HTTP und WebSocket führen fünf BPMN-Methoden mit einer geprüften Benutzeridentität gegen die Runtime-API aus. Mandantentrennung, Rollen, persistente Ereignisse und Freigabe laufender Abonnements sind auf lokal gestarteten Hosts geprüft. [Betriebsvertrag](../runbooks/mcp-adapter.md) |
| EF-Core-Runtime-Persistenz | `supported` | Instanzen, Tokens, Variablen, Tasks, Jobs, Subscriptions, Incidents, Inbox, Outbox und Worker-Registrierungen sind relational modelliert und migriert. |
| Produktionskonfiguration und Mandantenschutz | `supported` | Production/Stage verlangen Connection Strings und persistenten Data-Protection-Keyring; Fake/InMemory/NoOp-Auflösungen und unsichere Script-/Connector-/Plug-in-Konfigurationen brechen den Start ab. |
| Externe Brokerzustellung der Outbox | `supported` | Der persistente Publisher least Nachrichten atomar und replika-sicher und liefert mit stabilen Message-IDs, Retry-/Dead-Letter-Semantik und Broker-Readiness an RabbitMQ oder Kafka. Der lokale RabbitMQ-/PostgreSQL-Lauf und ein unabhängiger Kafka-Consumer prüften die Zustellungen. [Providerabnahme](../reviews/2026-11-30-lokale-datenbank-und-brokerabnahme.md) |
| Process Mining / Analytics | `supported` | Runtime-Ereignisse werden aus der transaktionalen Outbox mit stabiler `SourceEventId` wiederanlauffähig und idempotent in den persistenten Mining-Store projiziert. Tenantgeschützte Event-, Trace-, Zeitreihen- und Prozessmetrik-Endpunkte sowie der Retry ohne Duplikate sind durch FPS-ANALYTICS-01 und `AnalyticsApiTests` belegt; Management und Prometheus lesen persistente Betriebszähler. |
| Simulation und Simulation Analytics | `supported` | Der Engine-Simulator nutzt den produktiven sicheren BPMN-Parser und den Runtime-Bedingungsauswerter; Splits/Joins, eingebettete und Multi-Instance-Subprozesse mit iterationsisolierten Joins, explizit ausgewählte Event-Gateway- und interrupting/non-interrupting Event-Subprozess-Pfade sowie Call Activities mit bereitgestellten Definitionen erzeugen deterministische, MaxSteps-begrenzte Traces. Hash-gebundene Analytics lehnen manipulierte Traces ab; `DeterministicSimulationServiceTests` und P4-AC-05 belegen den öffentlichen Pfad. |
| Live-Prozessmigration | `supported` | Persistente, tenantgebundene Pläne referenzieren konkrete Source-/Target-Definition-IDs und können damit auch Versionen desselben Process-Keys migrieren. Vor jeder Mutation werden alle aktiven Tokens, Tasks, Jobs, Event-Subscriptions, Incidents und Multi-Instance-Zustände gegen das Zielmodell validiert; Snapshot, Runtime-Mapping, Definition-Wechsel, Audit-Outbox und optimistischer Instance-Count-Guard laufen in einer relationalen Transaktion. Dry-Run, dauerhafter Status, Rollback, Fortsetzung im Zielmodell, Cross-Tenant-Ablehnung und der Studio-Kompatibilitätspfad sind durch FPS-MIGRATION-01 bis -05 belegt. Bei deaktiviertem Feature bleiben beide APIs fail-closed. |
| bpmn.io Studio | `supported` | Gepinnte und reproduzierbar gebaute BPMN-/DMN-/CMMN-/Form-Assets laufen in echten Chromium-Verträgen. Import/Export, Vertex-Moddle-Erweiterungen, Properties, Low-Code-Mutationen, Quick Insert, lokale Token-Simulation, Viewer und sichtbare Fehlerpfade sind qualifiziert. FPS-STUDIO-01 führt ein Studio-Roundtrip-Artefakt über die produktiven Studio-Adapter gegen die reale persistente API vom Deployment über User-Task-Wait und Completion bis zum Prozessende aus. |
| Build und Release | `supported` | Pull Requests und `master` werden durch Restore, einen Release-Build und das zentrale Testprojekt blockiert. Für Master-Merges paketiert die CI SDK und CLI, veröffentlicht beide über NuGet OIDC und prüft Version und Quellcommit. Der anschließende Schritt veröffentlicht GitHub-Release und Wiki-Neuigkeiten. [Release-Ablauf](../runbooks/sdk-release-checklist.md) Browser-, Benchmark-, Audit-, Coverage-, OpenAPI-/Conformance-, Container-, SBOM- und externe RabbitMQ-/PostgreSQL-Prüfungen bleiben gezielt ausführbar, blockieren den schnellen Standardworkflow jedoch nicht. |

## Diagnose, Worker und Erweiterungen

Die öffentlichen Verträge sind mit dem verwendeten Paketstand und den jeweiligen Erfolgs- und Fehlerfällen dokumentiert. Das SDK 2.0.0 kann ungebundene Aufgaben abschließen. Formulargebundene Abschlüsse benötigen Revision, Schema-Hash und Idempotenzschlüssel über REST. [Abnahme des SDK, der Identitäts-API und der gRPC-Dienste](../reviews/2026-11-29-q5-oeffentliche-vertraege.md)

| Fähigkeit | Lokal nachgewiesener Umfang |
| --- | --- |
| Worker-Rebalancing | Zwei API-Hosts teilen sich den dauerhaften Worker- und Tokenbestand. Konkurrenz, Lease, Kapazitätsgrenze, Neustart und einmalige Fortsetzung wurden auf SQLite geprüft. [Betriebsablauf](../runbooks/worker-rebalancing.md) |
| Performance-Dashboard | Die Admin-API liest Prozesszahlen und Worker-Heartbeats aus der Runtime-Datenbank. CPU, Arbeitssatz und HTTP-Anfragen gelten pro API-Replik. Das Messfenster umfasst bis zu 24 Stunden mit höchstens 1.440 Messpunkten. [API-Verträge](../../tests/VertexBPMN.Tests/Acceptance/PerformanceDashboardAcceptanceTests.cs) |
| Signierte Plug-ins | Die Betreiberfreigabe bindet Dateiinhalt und Signatur an die konfigurierten Hashes und Herausgeberzertifikate. Der veröffentlichte Host wurde mit einem gültigen Plug-in und acht Ablehnungsfällen geprüft. [Signatur und Freigabe](../runbooks/trusted-plugins.md) |
| Generische KI-Tasks und Kontext | Modell und Endpunkt kommen aus der Betreiberkonfiguration. Die Provideradapter verarbeiten echte HTTP-Antworten. Ein lokaler Anbieter wurde bis zur gespeicherten Prozessvariable geprüft. Datenbank, Cache und zusammengesetzte Quellen verwenden den Prozessmandanten. Die fachliche Qualität einzelner Anbietermodelle bleibt je Zielprofil abzunehmen. [Kontextquellen](../guide/context-enrichment.md) |
| Asynchrone Agenten | Der veröffentlichte Plug-in-Host ordnete zwei zeitversetzte Antworten über ihre Korrelations-ID den richtigen Aufträgen zu. [HTTP-Protokoll und Grenzen](../../src/VertexBPMN.Integration/McpAgentPlugin/README.md) |

## Low-Code-Anwendungsplattform

| Fähigkeit | Status | Nachweis und Grenze |
| --- | --- | --- |
| App-Metadaten- / Endpoint-Designer im Studio | `supported` | Endpoints werden im Designer definiert (Route, Schema, Permission, Limits, Aktionsbindung), als ContentJson persistiert und über die Runtime bereitgestellt; Designer-Tests und Katalog-Verträge grün. |
| Durable Endpoint-Operationen (202-Protokoll) | `supported` | POST start-process validiert Tenant/App/aktiver Release/Bindung/Permission, persistiert durable `Accepted` (eingefrorener Snapshot) und liefert 202 + operationId/statusUrl; GET liefert echte Daten, Timeout 504/`endpoint_timeout`, zu große Requests 413/`endpoint_request_too_large`, Idempotenz-Key, Crash-Recovery ohne Doppelstart (LC09B). |
| App-Metadaten-Tabellen, Datenmapping, Formulare und Aktionen | `supported` | Referenz-App wird ausschließlich im Designer erstellt und über die persistente API genutzt (suchbare Tabelle, Datenmapping, Formular, Prozessstart, Aufgabenabschluss); `Lc09ReferenceAppDesignerAcceptanceTests` grün. |
| Gemeinsame Release-Aktivierung und Rollback | `supported` | Durable Validation→Prepare→Activate mit atomarem, revisionsgeprüftem Pointer-Switch, Operation-Identity, Reconciliation und Rollback; `Lc10ReleaseActivationAcceptanceTests` grün. PostgreSQL-/Replikat-Pfad bedarf separaten Betriebsnachweises. |
| Installierbare PWA-Shell | `supported` | Web-App-Manifest + versionierter Service-Worker (published pre-cached fingerdruckte UI-Shell-Assets, navigations-fallback); PWA-Shell-Verträge grün (LC-AC-18). |
| Offline-Aufgaben-Completion und Konfliktbehandlung | `supported` | Chromium prüfte die veröffentlichte PWA mit echtem Login, gefüllter Queue beim Versionswechsel, Benutzer- und Mandantenwechsel, einmaliger Prozessfortsetzung und sichtbarem Revisionskonflikt. Die Queue speichert bis zu 50 Abschlussabsichten pro Besitzer. Neue Formulareingaben benötigen eine Verbindung. [Grenzen und Wiederholung](../runbooks/portal-offline.md) |

## Verbindliche Acceptance-Fälle

Die Runtime-Verträge verwenden einen echten `WebApplicationFactory`-Host und relationale Persistenz. Die fachlichen Assertions prüfen End-/Wait-State und dauerhafte Runtime-Datensätze. Die vier `P3-EXT`-Verträge benötigen echte RabbitMQ- und PostgreSQL-Dienste. Sie sind aus dem schnellen CI ausgeschlossen und werden lokal bei gesetzten Verbindungsdaten ausgeführt. `scripts/test-production-readiness.ps1` verlangt ihre Ausführung ohne Skips; ein vollständiger aktueller Lauf ist Voraussetzung für den entsprechenden Abnahmenachweis.

| ID | Vertrag | Status |
| --- | --- | --- |
| `P1-AC-01` | Deploy → Start → Service Task → User Task → Complete → End | **grün** |
| `P1-AC-02` | Timer Catch/Boundary → Wait → Due → Resume | **grün** |
| `P1-AC-03` | Message und Signal → Wait → Correlate/Broadcast → Resume | **grün** |
| `P1-AC-04` | Host-Neustart während persistentem Wait-State | **grün** |
| `P1-AC-05` | Parallel Gateway und mehrere isolierte Instanzen | **grün** |
| `P2-AC-01` | Konkurrenzfähiger idempotenter Start | **grün** |
| `P2-AC-02` | Tenantisolierter Signal-Broadcast | **grün** |
| `P2-AC-03` | Persistente Kompensation über Wait/Complete | **grün** |
| `P2-AC-04` | Servicefehler → Incident → Recovery, genau einmal | **grün** |
| `P2-AC-05` | Negativer tenantbezogener Runtime-Lesezugriff | **grün** |
| `P2-AC-06` | Zwei API-Replikate teilen eine Idempotency-Claim | **grün** |
| `P3-EXT-01` | RabbitMQ-Health, Publish und Consume als echter Broker-Roundtrip | **grün** |
| `P3-EXT-02` | Vollständige Migration aller fünf EF-DbContexts auf echtem PostgreSQL | **grün** |
| `P3-EXT-03` | Zwei isolierte Publisher leasen PostgreSQL-Outbox-Nachrichten ohne Duplikate | **grün** |
| `P3-EXT-04` | RabbitMQ lehnt unroutbare Mandatory-Delivery mit `NO_ROUTE` ab | **grün** |
| `P4-AC-01` | Unterstützte DMN-Tabelle persistent deployen und über API auswerten | **grün** |
| `P4-AC-02` | PRIORITY-Hit-Policy verwendet deklarierte Output-Reihenfolge | **grün** |
| `P4-AC-02B` | Persistente DMN-Definition im BusinessRuleTask auswerten und Ergebnis für BPMN-Routing verwenden | **grün** |
| `P4-AC-03` | CMMN deployen/lesen, persistente Plan Items und Sentry-Fortsetzung bis Case-Ende | **grün** |
| `P4-AC-04` | Deaktivierte Migrations-APIs fail-closed mit HTTP 501 sperren | **grün** |
| `P4-AC-05` | Deterministische Simulation samt hash-gebundener Analytics ausführen und manipulierte Traces ablehnen | **grün** |
| `P4-AC-06` | Engine-Capabilities melden die qualifizierte persistente CMMN-Ausführung | **grün** |
| `P4-AC-07` | CMMN-gRPC und MCP führen Lifecycle, Events, Case File, Discretionary Items und History persistent aus | **grün** |
| `P4-AC-08` | CMMN-Host-Neustart erhält Case- und Discretionary-Item-Zustände und setzt dieselbe Instanz fort | **grün** |
| `FPS-DMN-01` | FEEL-Iteration, Kontext, Quantor und temporale Werte über Deployment und Evaluation der öffentlichen API | **grün** |
| `FPS-DMN-02` | Mehrstufiger DRD und Decision Service liefern ausschließlich die deklarierten Output Decisions | **grün** |
| `FPS-DMN-03` | ANY, COLLECT-Aggregation, RULE ORDER und OUTPUT ORDER führen ihre Standardsemantik aus | **grün** |
| `FPS-DMN-04` | Ungültige FEEL-Ausdrücke und Unary Tests werden beim Deployment abgewiesen | **grün** |
| `FPS-DMN-05` | Der lokale ProcessEngine-Pfad verwendet dieselbe mehrstufige DRD-/FEEL-Laufzeit wie die persistente API | **grün** |
| `FPS-STUDIO-01` | Produktive Studio-Adapter deployen ein Modeler-Roundtrip-Artefakt und führen es persistent bis Wait, Completion und End aus | **grün** |
| `FPS-MIGRATION-01` | Dry-Run, atomare Ausführung, dauerhafter Snapshot, Rollback und Fortsetzung im Zielmodell | **grün** |
| `FPS-MIGRATION-02` | Event-Gateway-Tokens, Subscriptions und Timer-Jobs migrieren und danach korrekt korrelieren | **grün** |
| `FPS-MIGRATION-03` | Konkrete Definition-IDs migrieren zwischen zwei Versionen desselben Process-Keys | **grün** |
| `FPS-MIGRATION-04` | Studio-Kompatibilitätsroute delegiert Preview und Execute an die qualifizierte transaktionale Engine | **grün** |
| `FPS-MIGRATION-05` | Source-/Target-Definitionen verschiedener Tenants werden abgewiesen | **grün** |
| `FPS-COMPENSATION-01` | Mehrere Compensation Handler laufen sequenziell in umgekehrter Abschlussreihenfolge | **grün** |
| `FPS-COMPENSATION-02` | Implizite Kompensation bleibt auf den aktuellen BPMN-Scope begrenzt | **grün** |
| `FPS-COMPENSATION-03` | Abgeschlossener Subprozess wird über seinen Compensation Event Subprocess kompensiert | **grün** |
| `FPS-COMPENSATION-04` | Transaction Cancel wartet auf vollständige Kompensation vor Aktivierung des Cancel Boundary Events | **grün** |

Die historische Full-Product-Support-Qualifizierung umfasst 51 konkrete Testfälle: 47 Fälle im Hauptgate sowie vier externe RabbitMQ-/PostgreSQL-Verträge. Darin enthalten sind 19 persistente BPMN-Core-Verträge, Runtime-Outbox-Analytics, fünf Live-Migrations-, vier Compensation-, acht FEEL-/DRD- und ein Studio-Runtime-Vertrag. Sechs zusätzliche Phase-2-Verträge tragen `Category=Phase2Acceptance`. Für aktuelle Releases sind die tatsächlichen Laufzahlen und Ergebnisse des lokalen Abnahmeberichts maßgeblich; historische grüne Tabellen ersetzen diesen Nachweis nicht.
