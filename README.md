# VertexBPMN™

**Cloud-native Prozessautomatisierung für .NET mit BPMN 2.0, DMN, CMMN, Low-Code Studio, REST, gRPC, MCP, SDK und CLI.**

## KI-gestützte Prozessmodellierung

Der Modellierungsdienst erzeugt aus einer Beschreibung einen BPMN-Entwurf mit Diagramm. Er prüft die Modellantwort, versucht standardmäßig bis zu drei Reparaturen und kennzeichnet ungebundene Service Tasks. Der lokale Betrieb mit Ollama und der getrennte Qualitätslauf sind im [Runbook zur KI-Modellierung](docs/runbooks/ai-modeling.md) beschrieben.

Mit dem Feature-Flag `ai-models` können Administratoren unter **Konfiguration** lokale und cloudbasierte Modelle für ihren Mandanten registrieren, testen und der Entwurfs- oder Änderungsfunktion zuordnen. [Anleitung zur Modellregistrierung](docs/runbooks/ai-models.md)

Im Studio lassen sich Sprachänderungen als Vorschau prüfen und ausdrücklich bestätigen. Die regelbasierte Analyse steht auch mit Leseberechtigung zur Verfügung. Der [ASP.NET-Core-Beispielhost](sdk-examples/EmbeddedWorkflow/EmbeddedWorkflowHost.cs) führt die persistente Engine mit SQLite und Hintergrundverarbeitung im eigenen Prozess aus.

![Build Status](https://img.shields.io/github/actions/workflow/status/VertexBPMN/VertexBPMN/ci.yml?branch=master&style=for-the-badge)
![NuGet Version](https://img.shields.io/nuget/v/VertexBPMN.Sdk?style=for-the-badge)
![NuGet Downloads](https://img.shields.io/nuget/dt/VertexBPMN.Sdk?style=for-the-badge)
![License](https://img.shields.io/github/license/VertexBPMN/VertexBPMN?style=for-the-badge)
![.NET](https://img.shields.io/badge/.NET-11.0-512BD4?style=for-the-badge&logo=dotnet)

VertexBPMN ist eine Open-Source-Plattform für die Modellierung, Ausführung und den Betrieb von Geschäftsprozessen, Entscheidungen und Cases. Die Plattform ist nativ für .NET 11 entwickelt und verbindet eine persistente Workflow-Runtime mit einem browserbasierten Studio, mandantenfähigen APIs, SDK, CLI, Messaging, Analytics und einer Aspire-basierten lokalen Entwicklungsumgebung.

## Supportstatus

Die verbindliche Quelle für Produkt-Support und Acceptance-Nachweise ist die [Produkt-Support- und Acceptance-Matrix](docs/reference/product-support-matrix.md). Die Matrix benennt die qualifizierten Ausführungspfade und ihre Betriebsgrenzen. `Supported` bedeutet: Die Funktion besitzt einen öffentlich nutzbaren, persistenten End-to-End-Pfad und ist durch die zugeordneten Acceptance- und Release-Gates abgesichert. Ein isolierter Parser- oder Unit-Test genügt dafür nicht.

Die Full-Product-Support-Suite umfasst 47 reguläre Verträge und vier externe RabbitMQ-/PostgreSQL-Verträge. Der schnelle GitHub-Workflow prüft Restore, Release-Build, die zentrale Testsammlung, Authentifizierung und Editorvalidierung. Der [Abnahmebericht für .NET 11](docs/reviews/2026-11-28-dotnet11-abnahme.md) enthält die lokal ausgeführten Infrastruktur- und Browserverträge, die Speichermessung und die offenen Produktgrenzen.

### Standards und Runtime

| Bereich | Unterstützte Fähigkeiten | Status |
| --- | --- | --- |
| BPMN-Definitionen | Sichere XML-Verarbeitung, Validierung, Roundtrip, Deployment und tenantbezogene Versionierung | ✅ Supported |
| BPMN-Basisfluss | None Start/End Events, Sequence Flows, Service Tasks und User Tasks mit Claim/Complete/Resume | ✅ Supported |
| BPMN-Gateways | Parallel, Exclusive, Inclusive, Event-based und Complex Gateway einschließlich Split-/Join-Semantik | ✅ Supported |
| BPMN-Ereignisse | Timer, Message, Signal, Error, Escalation, Cancel, Compensation und Terminate | ✅ Supported |
| BPMN-Scopes | Eingebettete und verschachtelte Subprozesse, Event Subprocesses, Call Activities und Transaktionen | ✅ Supported |
| BPMN Multi-Instance | Sequenzielle und parallele Multi-Instance-Ausführung, auch in wartenden Scopes | ✅ Supported |
| BPMN Timer | Catch- und Boundary-Timer mit ISO-8601 `timeDate`, `timeDuration` und `timeCycle` | ✅ Supported |
| BPMN Fehlerbehandlung | Interrupting/non-interrupting Boundary Events, hierarchische Propagation, Compensation in Rückwärtsreihenfolge und Transaction Cancel | ✅ Supported |
| BPMN Betrieb | Restart, mehrere API-Replikate, Idempotenz, Incident Recovery und Job Dead Letter | ✅ Supported |
| DMN Decision Tables | `UNIQUE`, `FIRST`, `PRIORITY`, `ANY`, `COLLECT`, `SUM`, `MIN`, `MAX`, `COUNT`, `RULE ORDER` und `OUTPUT ORDER` | ✅ Supported |
| DMN FEEL | Listen, Kontexte, Iterationen, Quantoren, temporale Typen, Built-ins, Unary Tests und fail-closed Syntaxprüfung | ✅ Supported |
| DMN DRD | Mehrstufige Decision Requirement Diagrams, Literal Expressions, Decision Services und Zyklusvalidierung | ✅ Supported |
| BPMN/DMN-Integration | Business Rule Tasks mit direktem und Zeebe-kompatiblem Binding | ✅ Supported |
| CMMN | Persistente Definitionen und Case-Lifecycle mit Plan Items, Case File, History, Sentries und verschachtelten Stages | ✅ Supported |
| CMMN Tasks und Events | Human, Manual und Service Tasks, User Events sowie Discretionary Items | ✅ Supported |

### Plattform und Produktfunktionen

| Bereich | Unterstützte Fähigkeiten | Status |
| --- | --- | --- |
| REST und OpenAPI | Tenantfähige Deployments, Runtime, Tasks, Decisions, Cases, Forms, Trigger, Migration, Analytics und Administration | ✅ Supported |
| gRPC und MCP | Zwei gRPC-Verträge für CMMN. Der separate JSON-RPC-Adapter stellt fünf BPMN-Methoden bereit. | CMMN-gRPC qualifiziert. Beide Transporte des Standalone-Adapters sind lokal mit JWT, Mandantentrennung und persistenter Historie geprüft. [MCP-Betrieb](docs/runbooks/mcp-adapter.md) |
| .NET SDK | Typisierte Client-APIs für Deployment, Start, Runtime, Trigger und Administration | ✅ Supported |
| CLI / .NET Tool | Validierung, Testlauf, Ausführung, Deployment, Registrierung, Status, Worker, Dashboard, Trigger, Credentials, Connectoren und Templates | ✅ Supported |
| Low-Code Studio | BPMN-/DMN-/CMMN-/Form-Modellierung, Import/Export, Properties, Quick Insert, Runtime-Overlay, Token-Simulation und Fehleranzeige | ✅ Supported |
| Persistenz | EF Core für Instanzen, Tokens, Variablen, Tasks, Jobs, Subscriptions, Incidents, Inbox, Outbox und Worker | ✅ Supported |
| Datenbanken | SQLite für lokale/Container-Profile sowie PostgreSQL und SQL Server für relationale Deployments | ✅ Supported |
| Messaging | Persistente Outbox mit RabbitMQ-, Kafka- oder Azure-Service-Bus-Transport; Inbox-Verarbeitung mit Idempotenz, Wiederanlauf und Dead Letter | ✅ Supported |
| Azure-Betrieb | Optionale Azure-Adapter für Service Bus, PostgreSQL-Registry und OIDC-Sitzungen, Blob-/Key-Vault-Data-Protection sowie Key-Vault-Secrets | ✅ Implementiert; Azure-Laufzeitabnahme separat |
| Azure-Infrastruktur | Bicep-Module für Container Apps, ACR, PostgreSQL, Service Bus, Key Vault, Netzwerk, Storage und Observability | ✅ Vorhanden; Bereitstellung umgebungsspezifisch |
| Workflow-Trigger | Persistente, tenantisolierte Webhook-Starts mit einmalig ausgegebenem Secret und serverseitigem Hash | ✅ Supported |
| Credentials und Connectoren | Secret-geschützte Credentials, Rotation, Connector-Verwaltung und wiederverwendbare Connector-Templates | ✅ Supported |
| Process Mining und Analytics | Transaktionale, idempotente Projektion, tenantfähige APIs, Prozessmetriken, Traces und Zeitreihen | ✅ Supported |
| Simulation | Deterministische Simulation mit hashgebundener Analytics-Auswertung | ✅ Supported |
| Live-Migration | Dry Run, Snapshot, atomare Migration, Rollback, Versionsmigration und Cross-Tenant-Schutz | ✅ Supported |
| Sicherheit | JWT/API-Key-Authentifizierung, Rollen und Policies, Mandantenisolation, Rate Limiting und fail-closed Produktionskonfiguration | ✅ Supported |
| Observability | Health, Liveness, Readiness, strukturierte Logs, OpenTelemetry und Prometheus-Metriken | ✅ Supported |
| Aspire AppHost | Orchestrierung von API, Studio, PostgreSQL und RabbitMQ mit Dependency- und Readiness-Modell | ✅ Supported |
| Release-Automatisierung | Getestete Master-Merges erzeugen versionierte SDK-/CLI-Pakete, GitHub-Releases und Produktneuigkeiten | ✅ Supported |

### Weitere Produktfunktionen

- **Form Lifecycle:** tenantbezogene Form-Definitionen erstellen, lesen, aktualisieren, löschen, im Studio bearbeiten und zur Laufzeit anzeigen
- **KI- und Agenten-Integration.** Der generische AI-Service-Task verwendet den konfigurierten Provider und schreibt dessen Antwort in die Prozessvariable. Datenbank- und Cache-Abfragen verwenden den Mandanten der Prozessinstanz. Der lokale Ollama-Contract-Review-Worker ist separat aktivierbar. Anbieterabnahmen mit realen Modellen sind in Q3 ausgewiesen. [Kontextquellen und Transformation](docs/guide/context-enrichment.md) · [Maßnahmenplan](docs/reviews/2026-11-29-dotnet11-massnahmenplan.md)
- **Plug-in-System.** Der Betreiber gibt sowohl den Datei-Hash als auch das Signaturzertifikat des Herausgebers frei. Vor dem Laden prüft die API diese Freigabe gegen die Assembly. [Signaturverfahren und lokaler Release-Test](docs/runbooks/trusted-plugins.md)
- **Worker-Verteilung.** Die API speichert Registrierungen, Heartbeats und Token-Zuweisungen. Beim Rebalancing prüft sie Kapazität und Lease und meldet die Zahl der tatsächlich gespeicherten Änderungen. [Worker registrieren und Arbeit zuweisen](docs/runbooks/worker-rebalancing.md)
- **Operations und Diagnose:** Instanzen suspendieren/fortsetzen, Incidents, Jobs, Variablen, History, Audit, Runtime Inspector, Performance- und Visual-Debug-Endpunkte
- **Identity und Tenancy:** Benutzer, Gruppen, Autorisierung, Tenant-Verwaltung sowie Camunda-orientierte Ressourcen für bestehende Integrationen
- **Webhook Ingress:** authentifizierter externer Eingang mit Korrelation in die persistente Runtime
- **Feature- und Dependency-Konfiguration:** API-gesteuerte Feature Flags und persistente Dependency Registry mit sicherer Konfigurationspriorität
- **n8n-Import.** Studio, REST, SDK und CLI wandeln n8n-Exporte in BPMN um. Der Bericht weist pro Knoten die Abbildung und nötige Nacharbeit aus. Lokal geprüft wurden 47 Workflows und sechs Prozessläufe mit SQLite und HTTP. Mit `vertexbpmn import-n8n workflow.json output.bpmn tenant-a` schreibt die CLI das Diagramm. [Runbook und Berichtscodes](docs/runbooks/n8n-import.md) · [Abnahme und Testbefehle](docs/reviews/2026-12-02-n8n-import-abnahme.md)

## Passkeys mit Keycloak

Studio unterstützt optional die passwortlose Anmeldung mit Passkeys über Keycloak.
Keycloak übernimmt Registrierung, Speicherung und Prüfung; Studio und API nutzen
weiterhin OIDC und JWT mit den bestehenden Rollen- und Tenantprüfungen.

- **Anmeldemethoden verwalten:** `StudioAuthentication__AccountManagementUrl`
  zeigt auf die HTTPS-Account-Console des Providers.
- **Passkey hinzufügen:** `StudioAuthentication__PasskeyRegistrationEnabled=true`
  aktiviert für Keycloak den Link **Add a passkey** auf der SSO-Seite. Standard ist
  `false`; lokale Entwicklungs- und UI-Testauthentifizierung sind ausgeschlossen.
- **Gezielte Einschreibung:** Die Realm-Vorlage ermöglicht Passkeys, verpflichtet
  aber nicht alle Benutzer zur Registrierung.

Mit Keycloak 26.7.3 lokal geprüft: Registrierung, erneute Passkeyanmeldung,
Registrierung aus Studio über PAR, Abbruch mit intakter Sitzung und Ablehnung von
Tokens ohne Tenant. Die kombinierte Browser-Sicherheitsabnahme bestand 20/20 Fälle
mit einem virtuellen Chromium-Authenticator. Produktions-RP-ID, Recovery, MFA und
reale Geräte müssen für die jeweilige Umgebung qualifiziert werden.

Einrichtung: [Studio-Authentifizierung](docs/runbooks/studio-authentication.md),
[lokaler Keycloak-Pilot](deploy/keycloak/README.md) und
[Abnahmenachweis](docs/reviews/2026-10-13_Keycloak-Passkeys_AIA-und-Tenant-Abnahme.md).

## Architektur

```text
Studio / CLI / .NET SDK / REST / gRPC / MCP
                      |
                VertexBPMN.Api
                      |
     +----------------+----------------+
     |                |                |
 BPMN Runtime     DMN Engine       CMMN Runtime
     |                |                |
     +---------- Persistence ----------+
                EF Core / Outbox
                      |
       SQLite / PostgreSQL / SQL Server
                      |
       RabbitMQ / Kafka / Azure Service Bus

VertexBPMN.AppHost orchestriert API, Studio, PostgreSQL,
RabbitMQ, Health Checks, Logs, Traces und Metriken.
```

Die Runtime speichert ihren Zustand dauerhaft. Jobs werden über Leases, Retry/Backoff und Dead Letter verarbeitet; Inbox/Outbox und idempotente Operationen schützen die Ausführung bei Neustarts und mehreren API-Replikaten.

### Azure- und Self-Hosting-Profile

Azure ist ein optionales Deployment- und Integrationsprofil. Der Code enthält Bicep-Infrastruktur für Azure Container Apps, Container Registry, PostgreSQL, Service Bus, Key Vault, Storage, Identitäten und Observability. Die Runtime kann Ereignisse über die persistente Outbox und Inbox mindestens einmal an Azure Service Bus zustellen; die Verarbeitung ist idempotent. AgentWorker-Remote-Service-Tasks bleiben HTTP-basiert.

Für Azure-Replikate gibt es PostgreSQL-Speicher für Dependency Registry und OIDC-Sitzungen, einen über Blob Storage und Key Vault geschützten Data-Protection-Keyring sowie Key-Vault-Secret-Referenzen. Lokale und selbst gehostete Profile mit SQLite, PostgreSQL, RabbitMQ, Aspire, Docker/Podman oder WSLC bleiben verfügbar.

Das Deployment wird durch ein manuell startbares GitHub-Actions-Workflow-Gerüst mit OIDC und SHA-getaggten Images unterstützt. Der Workflow und die Azure-Ende-zu-Ende-Abnahme müssen vor einem Produktivbetrieb noch vervollständigt werden. Die Azure-Ressourcen der bisherigen Stage-Umgebung sind gelöscht; es läuft derzeit keine VertexBPMN-Azure-Umgebung. Infrastrukturcode im Repository ist daher kein Nachweis für ein aktives Hosting oder eine aktuelle Azure-Abnahme.

## Schnellstart mit Aspire

Voraussetzungen:

- .NET 11 SDK
- Docker oder Podman für die normale Aspire-Containerorchestrierung; oder
- WSLC 2.9.3+ beziehungsweise lokal installierte PostgreSQL-/RabbitMQ-Dienste für den optionalen lokalen Fallback

Das Development-Profil startet API und Studio als .NET-Projekte und provisioniert PostgreSQL und RabbitMQ über Aspire:

```powershell
dotnet run --project src/VertexBPMN.AppHost --no-launch-profile -e DOTNET_ENVIRONMENT=Development
```

Das Containerprofil baut die API aus dem Root-Dockerfile, verwendet persistente SQLite-Dateien in einem Volume und startet das Studio lokal:

```powershell
dotnet run --project src/VertexBPMN.AppHost --no-launch-profile -e DOTNET_ENVIRONMENT=Containers
```

`Project` bleibt das Standardprofil und provisioniert PostgreSQL und RabbitMQ wie bisher über Aspire mit Docker oder Podman. `Containers` bleibt ebenfalls unverändert verfügbar. Nur wenn keine dieser Container-Runtimes lokal installiert ist, kann der opt-in Modus `ExternalServices` verwendet werden. API und Studio bleiben dabei im Aspire-AppHost, während die Infrastruktur außerhalb von DCP läuft.

Mit WSLC startet das Skript PostgreSQL und RabbitMQ automatisch:

```powershell
# Infrastruktur starten und AppHost im Vordergrund ausführen
dotnet restore VertexBPMN.sln
.\scripts\wslc-apphost.ps1

# Nur Infrastruktur verwalten
.\scripts\wslc-apphost.ps1 -InfrastructureOnly
.\scripts\wslc-apphost.ps1 -Action Status
.\scripts\wslc-apphost.ps1 -Action Stop
```

Bereits lokal laufende PostgreSQL- und RabbitMQ-Installationen werden nicht vom Skript verwaltet. Die fünf Datenbanken müssen dort vorhanden sein; Ports und lokale Zugangsdaten werden dem Launcher übergeben:

```powershell
.\scripts\wslc-apphost.ps1 -ExistingInfrastructure `
  -PostgresPort 5432 -RabbitMqPort 5672 `
  -User vertexbpmn -Password '<local-development-password>'
```

Das lokale Entwicklungskennwort kann vor dem Start über `VERTEXBPMN_WSLC_PASSWORD` gesetzt werden. Das Skript legt ein persistentes WSLC-Netzwerk, persistente Volumes und alle benötigten Datenbanken idempotent an. `Stop` entfernt weder Container noch Daten.
Standardmäßig veröffentlicht das WSLC-Profil PostgreSQL auf `55432`, RabbitMQ auf `55672` und dessen Management-Oberfläche auf `15673`; alle drei Ports sind Skriptparameter.
Beim ersten AppHost-Start benötigt Aspire Zugriff auf NuGet.org, um das zur AppHost-Version passende Aspire-CLI-Bundle aufzulösen.

| Dienst | Standardadresse |
| --- | --- |
| API | `http://localhost:51870` |
| Studio | `http://localhost:5263` |
| Swagger/OpenAPI | `http://localhost:51870/swagger` |
| Health | `http://localhost:51870/api/health` |
| Liveness | `http://localhost:51870/api/health/live` |
| Readiness | `http://localhost:51870/api/ready` |
| Prometheus | `http://localhost:51870/api/metrics/prometheus` |

Im normalen `Project`-Modus werden Zugangsdaten und Verbindungsinformationen weiterhin vom AppHost provisioniert. Im opt-in Modus `ExternalServices` werden sie nur für den gestarteten Prozess als Umgebungsvariablen gesetzt. Secrets gehören nicht in die AppHost-Konfiguration oder in das Repository.

## .NET SDK

Das öffentliche SDK kommuniziert mit einer laufenden VertexBPMN-API:

```bash
dotnet add package VertexBPMN.Sdk
```

```csharp
using VertexBPMN.Sdk;

using var httpClient = new HttpClient
{
    BaseAddress = new Uri("http://localhost:51870/")
};

var client = new VertexBpmnClient(
    httpClient,
    new VertexBpmnClientOptions
    {
        BearerToken = Environment.GetEnvironmentVariable("VERTEXBPMN_BEARER_TOKEN"),
        TenantId = "acme"
    });

var bpmnXml = await File.ReadAllTextAsync("order-process.bpmn");
var deployed = await client.DeployProcessAsync(
    bpmnXml,
    "order-process.bpmn",
    "acme");

var instance = await client.StartProcessAsync(
    deployed!.Key,
    new Dictionary<string, object?>
    {
        ["customerId"] = "C-42"
    },
    businessKey: "ORDER-123");

Console.WriteLine(instance?.Id);
```

## CLI und .NET Tool

Die CLI kann direkt aus dem Repository ausgeführt werden:

```powershell
dotnet run --project src/VertexBPMN.Cli -- --help
dotnet run --project src/VertexBPMN.Cli -- dashboard
```

Oder als .NET Tool installiert werden, sobald die gewünschte Version auf NuGet.org verfügbar ist:

```bash
dotnet tool install --global VertexBPMN.Cli
vertexbpmn --help
```

Wichtige Befehlsgruppen:

| Aufgabe | Befehle |
| --- | --- |
| Validierung und lokaler Test | `validate`, `test-run` |
| Prozessausführung | `execute`, `execute-id`, `execute-case` |
| Deployment und Registrierung | `deploy-bpmn`, `deploy-dmn`, `deploy-form`, `register-bpmn`, `register-cmmn`, `register-dmn` |
| Integrationen | `import-n8n`, `connector`, `template`, `credential` |
| Betrieb | `status`, `pending`, `workers` |
| Control Plane | `dashboard`, `studio`, `config` |
| Externe Starts | `trigger create`, `trigger list`, `trigger invoke`, `trigger enable`, `trigger disable`, `trigger delete` |

`dashboard` verwendet eine laufende API oder startet sie lokal, wartet auf Readiness, startet das Blazor Studio und öffnet das Dashboard. Der Alias `studio` führt denselben Workflow aus. Einstellungen können in [`src/VertexBPMN.Cli/appsettings.json`](src/VertexBPMN.Cli/appsettings.json) oder über `VERTEXBPMN_`-Umgebungsvariablen gesetzt werden.

## Low-Code Studio

`VertexBPMN.Studio` stellt eine browserbasierte Arbeitsoberfläche bereit:

- BPMN-, DMN-, CMMN- und Form-Modellierung mit gepinnten, reproduzierbaren bpmn.io-Assets
- Import, Export, Moddle-Erweiterungen und Properties-Panel
- Quick Insert und Low-Code-Mutationen
- Deployment von Definitionen und Verwaltung persistenter Workflow-Trigger
- Runtime-Viewer, Token-Overlay, Simulation und Fehlerdiagnose
- Prozessmigration mit Planung, Dry Run, Ausführung und Rollback
- Verwaltung von Credentials, Connectoren und Templates
- Chromium-basierte End-to-End-Tests gegen reale persistente API-Pfade

## Workflow-Trigger

Ein externer Workflow-Start besteht aus vier Schritten:

1. BPMN-Datei tenantbezogen deployen.
2. Trigger für den Process-Key registrieren.
3. Das einmalig ausgegebene Secret sicher speichern.
4. Trigger über REST, CLI, SDK oder Studio aufrufen.

```http
POST /api/triggers/{id}/invoke
X-VertexBPMN-Trigger-Secret: <secret>
Content-Type: application/json

{
  "businessKey": "ORDER-123",
  "variables": {
    "customerId": "C-42"
  }
}
```

Persistiert wird ausschließlich ein Hash des Secrets. Verwaltung und Aufrufe sind tenantisoliert. Details: [Workflow-Trigger Runbook](docs/runbooks/workflow-triggers.md).

## APIs und Integrationen

- **REST/OpenAPI:** Prozessdefinitionen und -instanzen, User Tasks, Decisions, Cases, Forms, Migration, Simulation, Analytics, Trigger, Credentials, Connectoren und Administration
- **gRPC:** typisierte CMMN-Verträge für Case-Deployment, Ausführung und Interaktionen
- **MCP:** Der separate JSON-RPC-Adapter bietet BPMN-Werkzeuge. Die API stellt CMMN über gRPC bereit. Für DMN ist der REST-Endpunkt vorgesehen.
- **RabbitMQ/Kafka/Azure Service Bus:** persistente Runtime-Outbox mit Wiederholungen; RabbitMQ und Azure Service Bus unterstützen zusätzlich Runtime-Inbox-Verarbeitung mit idempotenter Zustellung und Dead-Letter-Pfaden
- **n8n Import:** Workflow-Import mit Credential-Referenzen, Mapping und Review-Markierungen
- **External Workers:** Registrierung, Heartbeats, Jobübernahme per Lease und Zustandsabfragen

Geschützte Endpunkte verwenden JWT oder API Keys sowie rollenbasierte Policies. Tenantkontext und Cross-Tenant-Regeln werden serverseitig validiert. Credentials geben über die API nur Metadaten und Secret-Key-Namen zurück; Klartext-Secrets werden weder in Responses noch in Audit-Details ausgegeben.

## Process Mining, Analytics und Observability

Runtime-Ereignisse werden persistent und transaktional projiziert. Die Plattform stellt unter anderem folgende Funktionen bereit:

- Prozess- und Event-Metriken, Event-Statistiken und Zeitreihen
- Ausführungstraces pro Prozessinstanz
- tenantbezogene Analytics-Abfragen
- Prognosen für Dauer, Abschluss und Bottlenecks
- Audit- und History-Abfragen
- Health-, Liveness- und Readiness-Probes
- OpenTelemetry für Logs, Traces und Metriken
- Prometheus-kompatible Laufzeit-, Job-, Incident-, Worker- und Outbox-Metriken

## Build, Tests und Qualifizierung

```powershell
dotnet restore VertexBPMN.sln
dotnet build VertexBPMN.sln --configuration Release --no-restore -p:SkipBpmnIoAssetBuild=true -m:1 --disable-build-servers
```

Der schnelle GitHub-Workflow führt genau die zentralen Blocker aus:

- Restore mit dem in `global.json` festgelegten .NET SDK
- einmaliger Release-Build unter Linux
- das zentrale Testprojekt einschließlich der persistenten Acceptance-Verträge mit den Filtern aus [Test (CI-safe suite)](.github/workflows/ci.yml)
- Packen und Prüfen der SDK- und CLI-Pakete mit Versionsnummer und Quellcommit
- Veröffentlichung der gebauten Pakete über NuGet Trusted Publishing und OIDC

Dependency-Audits, Coverage, OpenAPI-/Conformance-Skripte, Container-Scans, SBOMs und echte Infrastrukturtests bleiben als lokale beziehungsweise gezielt ausführbare Prüfungen im Repository erhalten, blockieren aber nicht mehr jeden Build oder Release.

Weitere Befehle und Filter: [Build- und Test-Runbook](docs/runbooks/build-and-test.md).

## NuGet und Releases

- [`VertexBPMN.Sdk`](https://www.nuget.org/packages/VertexBPMN.Sdk) ist das öffentliche .NET-Clientpaket.
- [`VertexBPMN.Cli`](https://www.nuget.org/packages/VertexBPMN.Cli) ist als globales .NET Tool paketiert.

PRs prüfen beide Pakete. Nach einem Merge in `master` veröffentlicht die CI SDK und CLI mit derselben SemVer-Version auf NuGet.org. Sobald beide Pakete verifiziert sind, veröffentlicht sie die Änderungen als GitHub-Release und im Wiki. Die Website übernimmt daraus die Produktneuigkeiten. [Release-Notizen und Betrieb](docs/runbooks/sdk-release-checklist.md)

## Dokumentation

- [Dokumentationsübersicht](docs/README.md)
- [Produkt-Support- und Acceptance-Matrix](docs/reference/product-support-matrix.md)
- [LC12 Gesamtabnahme der Low-Code-Anwendungsplattform](docs/reviews/2026-11-01_LowCode_Gesamtabnahme_LC12.md)
- [LC10 Release-Aktivierung (Runbook)](docs/runbooks/low-code-application-releases.md)
- [Getting Started](docs/getting-started/README.md)
- [API Quickstart](docs/getting-started/api-quickstart.md)
- [Produktions-Deployment](docs/runbooks/production-deployment.md)
- [KI- und Agenten-Integration](docs/guide/ai-service-task-handler-examples.md)
- [Security- und Release-Gates](docs/runbooks/security-and-release-gates.md)
- [Monitoring und Observability](docs/runbooks/monitoring.md)
- [Workflow-Trigger](docs/runbooks/workflow-triggers.md)
- [CLI im Wiki](https://github.com/VertexBPMN/VertexBPMN/wiki/CLI)
- [Aspire AppHost im Wiki](https://github.com/VertexBPMN/VertexBPMN/wiki/Aspire-AppHost)
- [Projektwebsite](https://vertexbpmn.com)

## Mitwirken

Beiträge sind willkommen. Bitte vor einem Pull Request:

1. ein Issue für größere Änderungen eröffnen,
2. Implementierung und Dokumentation gemeinsam aktualisieren,
3. relevante Unit-, Integrations- und Acceptance-Tests ergänzen,
4. Build und Tests lokal ausführen,
5. keine Secrets oder generierten Build-Artefakte committen.

## Lizenz

VertexBPMN ist unter der [Apache License 2.0](LICENSE) veröffentlicht.

## Danksagungen

Danke an die .NET-, bpmn.io- und Open-Source-Community sowie an alle Mitwirkenden, die VertexBPMN verbessern.

---

**VertexBPMN™** ist eine Marke von Tainosoft UG (haftungsbeschränkt).
