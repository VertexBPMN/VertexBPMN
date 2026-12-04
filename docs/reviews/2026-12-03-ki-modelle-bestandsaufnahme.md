# KI-Modelle in der Studio-Konfiguration

## M0 – Bestandsaufnahme am 3. Dezember 2026

Geprüfter Basiscommit ist `9924baf3bc7c4cc0e1d2fe1cf13431005d63d264` auf `master`, Merge von PR #81. Der Auftrag nennt für denselben Commit `main`. Die folgenden Quellbefunde und Studio-Inventare beziehen sich auf diesen Commit.

### M0-1 · Neun Ausgangsbefunde

| Nr. | Ergebnis der Quellprüfung | Beleg |
|---|---|---|
| 1 | Bestätigt für die **Prozessmodellierung**. Ein produktiver Adapter implementiert `IModelingLlmClient`. Der typisierte HTTP-Client erhält `ModelingOptions` aus `AiModeling`. Standardwerte sind `http://127.0.0.1:11434/` und eine leere Modellkennung. | [DI](../../src/VertexBPMN.Engine/EngineModule.cs), [Optionen](../../src/VertexBPMN.Application/Modeling/ModelingOptions.cs), [Adapter](../../src/VertexBPMN.Application/Modeling/OllamaModelingClient.cs) |
| 2 | Bestätigt. Der Adapter verlangt absolute HTTP(S)-Loopback-URIs ohne Benutzerinfo, Query und Fragment sowie einen Modellnamen. Er sendet POST auf `api/chat` mit `stream=false` und `think=false`. Der konfigurierte Handler deaktiviert Redirects und Proxy. | [Adapter](../../src/VertexBPMN.Application/Modeling/OllamaModelingClient.cs), [HTTP-Handler](../../src/VertexBPMN.Engine/EngineModule.cs), [vorhandene Adaptertests](../../tests/VertexBPMN.Tests/Modeling/OllamaModelingClientTests.cs) |
| 3 | Bestätigt und ergänzt. Die Schnittstelle hat die beiden Completion-Methoden sowie die synchrone Eigenschaft `ModelVersion`. Die Defaultimplementierung von `CompleteJsonAsync` delegiert an `CompleteAsync`. Keines der Mitglieder enthält Mandant oder Feature. Tests injizieren eigene Clients. | [Vertrag](../../src/VertexBPMN.Application/Modeling/IModelingLlmClient.cs), [Generatortests](../../tests/VertexBPMN.Tests/Modeling/ProcessDraftGeneratorTests.cs), [Transportfixture](../../tests/VertexBPMN.Tests/Modeling/ModelingTransportFixture.cs) |
| 4 | Bestätigt. `/configuration` hat 51 Quellzeilen, lädt die Engine-Fähigkeiten mit `GetAsync` und zeigt den Hinweis zur schreibgeschützten Konfiguration. Die Datei enthält 0 Test-IDs. | [Konfigurationsseite](../../src/VertexBPMN.Studio/Components/Pages/Configuration.razor) |
| 5 | Bestätigt. Anlage, Rotation, Löschen und Auflösen sind mandantengebunden. Das gespeicherte Credential enthält Namen der Secret-Felder, geschützte Werte und den letzten Verwendungszeitpunkt. Der bestehende Dienst kapselt die Data Protection. Die Studio-Seite hat 205 Quellzeilen und zeigt das Eingabefeld als Passwortfeld. | [Vertrag](../../src/VertexBPMN.Domain/Interfaces/ICredentialService.cs), [Entität](../../src/VertexBPMN.Domain/Entities/CredentialRecord.cs), [Dienst](../../src/VertexBPMN.Infrastructure/Persistence/Services/PersistentCredentialService.cs), [Seite](../../src/VertexBPMN.Studio/Components/Pages/Credentials.razor) |
| 6 | Bestätigt. `BpmnDbContext` registriert Entitäten über DbSets und Mapping. Die Entwurfsmigration leitet von `SharedBpmnMigration` ab. Beim Einfügen des Flags wählt sie die Spaltentypen für PostgreSQL, SQL Server und SQLite. Für SQL Server übersetzt die Basisklasse weitere Spaltentypen. | [DbContext](../../src/VertexBPMN.Infrastructure/Persistence/BpmnDbContext.cs), [Mapping](../../src/VertexBPMN.Infrastructure/Persistence/ProcessModelDraftMapping.cs), [Migration](../../src/VertexBPMN.Infrastructure/Persistence/Migrations/Bpmn/20261130190235_ProcessModelDrafts.cs), [Basisklasse](../../src/VertexBPMN.Infrastructure/Persistence/Migrations/Bpmn/SharedBpmnMigration.cs) |
| 7 | Bestätigt. `ai-modeling` kommt aus PR #77, ist standardmäßig aus und wird durch die Modellierungsdienste geprüft. Für `ai-chat` ergab die Suche im Produktcode 0 Treffer. Die Rollen heißen `ReadOnly`, `ProcessManager` und `Admin`. Der Policyliteral für die Admin-Rolle lautet `AdminOnly`. `IAuditLogService.RecordAsync` übernimmt einen Eintrag und einen Abbruchtoken. | [Seed](../../src/VertexBPMN.Infrastructure/Persistence/BpmnDbContext.cs), [Rollen](../../src/VertexBPMN.Api/Security/SecurityConfiguration.cs), [Identität](../../src/VertexBPMN.Engine/Modeling/ModelingIdentity.cs), [Audit](../../src/VertexBPMN.Domain/Interfaces/IAuditLogService.cs) |
| 8 | Bestätigt im untersuchten Umfang. In C#, Razor und JSON unter `src` fanden sich 0 Treffer für die unten genannten Registry-, Binding-, Einwilligungs- und Feature-Bezeichner. Die bestehende Konfigurationsseite und die DI-Verdrahtung bieten keine Modelleinrichtung. | [Konfigurationsseite](../../src/VertexBPMN.Studio/Components/Pages/Configuration.razor), [DI](../../src/VertexBPMN.Engine/EngineModule.cs) |
| 9 | Präzisiert anhand des lokalen DrDJPro-Rust-Checkouts bei `ddf6ff6`. Spec 32 und Rust-Code enthalten Verbindungsprüfung, Bindungen, Einwilligungen und `local_only`. Die Desktop-Anwendung kennt zusätzlich `Subscription`. Der VertexBPMN-Auftrag übernimmt `ApiKey` und `LocalEndpoint`. Die Server-API leitet den Mandanten aus der authentifizierten Identität ab. | DrDJPro-Rust `docs/specs/32-ai-providers/spec.md`, `src/ai_registry/types.rs`, `src/ai_registry.rs`, `src/ai_router.rs`, `src/ai_settings_ui.rs`; [VertexBPMN-Identität](../../src/VertexBPMN.Engine/Modeling/ModelingIdentity.cs) |

### M0-3 · Studio-Inventar

38 unterschiedliche Routen in Razor-Dateien unter `src/VertexBPMN.Studio`. Die Ausgabe enthält auch den Designer unter `Components/Modeling` und beide deutschen Aliase der Modellierungsseite.

```text
/
/ai-modeler
/ai-modeler/{Id:guid}
/analytics
/applications
/applications/{ApplicationId}/design
/bpmn-modeler
/cmmn-modeler
/compliance
/configuration
/connectors
/counter
/credentials
/debugging
/deployments
/dmn-modeler
/engine-management
/Error
/event-log
/execution-details
/extensions
/feature-flags
/form-builder
/health
/history
/ki-entwurf
/ki-entwurf/{Id:guid}
/messages-signals
/migration
/oauth2/callback
/performance
/process-definitions
/process-instances
/simulation
/sso
/tasks
/tenants
/triggers
```

31 Navigationseinträge in fünf Abschnitten, in Quellreihenfolge. Der AI Modeler hängt von `ai-modeling` ab, der CMMN Modeler von `SupportsCmmn`. Die Git-Blob-ID von [NavMenu.razor](../../src/VertexBPMN.Studio/Components/Layout/NavMenu.razor) ist `22d86e8d1c8d5f3b31502fe8bfa326038bd38680`.

| Abschnitt | Linktext | Ziel |
|---|---|---|
| Overview | Dashboard | `/` |
| Model | BPMN Modeler | `/bpmn-modeler` |
| Model | AI Modeler | `/ai-modeler` |
| Model | DMN Modeler | `/dmn-modeler` |
| Model | CMMN Modeler | `/cmmn-modeler` |
| Model | Form Builder | `/form-builder` |
| Model | Applications | `/applications` |
| Model | Process Definitions | `/process-definitions` |
| Operate | Tasks | `/tasks` |
| Operate | Process Instances | `/process-instances` |
| Operate | Deployments | `/deployments` |
| Operate | Workflow Triggers | `/triggers` |
| Operate | Messages & Signals | `/messages-signals` |
| Analyze | History | `/history` |
| Analyze | Execution Details | `/execution-details` |
| Analyze | Event Log | `/event-log` |
| Analyze | Analytics | `/analytics` |
| Analyze | Performance | `/performance` |
| Analyze | Health | `/health` |
| Analyze | Simulation | `/simulation` |
| Analyze | Debugging | `/debugging` |
| Analyze | Compliance | `/compliance` |
| Manage | Engine Management | `/engine-management` |
| Manage | Tenants | `/tenants` |
| Manage | Credentials | `/credentials` |
| Manage | Configuration | `/configuration` |
| Manage | Feature Flags | `/feature-flags` |
| Manage | Migration | `/migration` |
| Manage | Connectors | `/connectors` |
| Manage | Extensions | `/extensions` |
| Manage | Single Sign-On | `/sso` |

Die Liste der in `Configuration.razor` deklarierten Test-IDs ist leer. Die Git-Blob-ID der geprüften Seite ist `93d286863ebc18436c27df680de86743c48f986e`. Die bestehenden sichtbaren Merkmale für einen Browservergleich sind die Überschrift „Configuration“, der Hinweis zur schreibgeschützten Konfiguration und nach erfolgreichem Laden der Abschnitt „Engine capabilities“.

### M0-4 · Modellaufrufe und Identität

| Feature | API-Einstieg und Herkunft des Mandanten | Direkter Modellnutzer |
|---|---|---|
| `modeling.generate` | `POST /api/modeling/drafts` in [ModelingController.Create](../../src/VertexBPMN.Api/Controllers/ModelingController.cs) übergibt den authentifizierten Principal. [ProcessModelDraftService.CreateAsync](../../src/VertexBPMN.Engine/Modeling/ProcessModelDraftService.cs) ermittelt mit `ModelingIdentity.ManageAsync` den Mandanten aus `tenant_id` und reserviert dessen Quote. | [ProcessDraftGenerator.GenerateAsync](../../src/VertexBPMN.Engine/Modeling/ProcessDraftGenerator.cs) ruft `CompleteAsync` für Entwurf/Reparatur und `CompleteJsonAsync` für die binäre Entscheidungsreparatur auf. Der Generator liest `ModelVersion` an fünf Stellen für Ergebnisse einschließlich Diagnosen. |
| `modeling.change` | `POST /api/modeling/drafts/{id:guid}/changes/preview` in [ModelingChangesController.Propose](../../src/VertexBPMN.Api/Controllers/ModelingChangesController.cs) übergibt den Principal an `ProposeAsync`. Dort werden Identität, Mandant, Entwurf und Quote geprüft. | [ProcessModelChanges.ProposeAsync](../../src/VertexBPMN.Engine/Modeling/ProcessModelChanges.cs) ruft einmal `CompleteAsync` mit Änderungsanweisung und Prozessmodell auf. Die Bestätigung prüft und speichert die Vorschau ohne Modellaufruf. |

Damit gibt es zwei direkte Produktionsnutzer und drei Completion-Aufrufstellen. Die [SDK-Methoden](../../src/VertexBPMN.Sdk/VertexBpmnClient.Modeling.cs) sprechen die HTTP-Einstiege an. [EngineModule](../../src/VertexBPMN.Engine/EngineModule.cs) registriert den Client, und der [API-Host](../../src/VertexBPMN.Api/Program.cs) entfernt für dessen Namen zusätzliche Resilience-Handler. Testseitige direkte Aufrufe und Fakes stehen in [OllamaModelingClientTests](../../tests/VertexBPMN.Tests/Modeling/OllamaModelingClientTests.cs), [ProcessDraftGeneratorTests](../../tests/VertexBPMN.Tests/Modeling/ProcessDraftGeneratorTests.cs), [ModelingDraftTestHost](../../tests/VertexBPMN.Tests/Modeling/ModelingDraftTestHost.cs) und [ModelingTransportFixture](../../tests/VertexBPMN.Tests/Modeling/ModelingTransportFixture.cs).

**Entscheidung für DM2.** Ein begrenzter Kontext am jeweiligen API-Einstieg liefert dem Decorator Feature und Mandant aus vertrauenswürdiger Quelle. Ein expliziter Parameter durch Generator und Client würde den Vertrag und seine Testdoubles betreffen. Die Auswahl muss für alle Reparaturen desselben Aufrufs und das Auslesen von `ModelVersion` gelten. Beim Verlassen des Aufrufs ist der vorherige Kontext wiederherzustellen.

### Befehle für die Quellprüfung

Im Basischeckout ausgeführt, Pfade relativ zur Repository-Wurzel. Die Inventare und Zähler oben geben die Ergebnisse wieder.

```powershell
git status --short --branch
git diff --stat
git rev-parse HEAD
git ls-tree 9924baf3 src/VertexBPMN.Studio/Components/Layout/NavMenu.razor src/VertexBPMN.Studio/Components/Pages/Configuration.razor
rg --no-filename -o '^@page "[^"]+"' src/VertexBPMN.Studio -g '*.razor' | Sort-Object -Unique
rg --no-filename 'MudNavLink Href=' src/VertexBPMN.Studio/Components/Layout/NavMenu.razor
(Get-Content src/VertexBPMN.Studio/Components/Pages/Configuration.razor).Count
(Get-Content src/VertexBPMN.Studio/Components/Pages/Credentials.razor).Count
(rg -o 'data-testid|data-test-id|TestId=' src/VertexBPMN.Studio/Components/Pages/Configuration.razor | Measure-Object).Count
rg -n 'IModelingLlmClient|client\.Complete(Json)?Async\(|client\.ModelVersion' src tests -g '*.cs'
rg -n -i 'model(registry|connection)|feature(binding|assignment)|model.*consent|ai-model-api-key|ai-models|ai-chat|AiModelRegistry|chat.routing' src -g '*.razor' -g '*.cs' -g '*.json' -g '!*.Designer.cs'
```

### M0-2 und M0-6 · Entscheidungen und Protokolle

Der ADR dokumentiert acht Entscheidungen mit ihren Alternativen. Die Quellenprüfung am 3. Dezember 2026 umfasst Endpunkte, Authentisierungsheader, Pflichtfelder, Samplingparameter und JSON-Ausgabe für OpenAI und Anthropic. Die Modellvorlagen stützen sich auf diesen Protokollstand. [ADR 004 und Herstellerquellen](../decisions/004-ki-modellregistrierung.md)

### Maßstab für die Nicht-Regressionsprüfung

Am 3. Dezember 2026 hat der Auftraggeber festgelegt, dass die schnelle Suite gegenüber der unveränderten Basislinie **null zusätzliche übersprungene Tests** enthalten darf. Die bereits vorhandenen Überspringungen werden mitgezählt und separat ausgewiesen. Für den Azure-Keyring-Test wären ein dedizierter Blob und ein Key-Vault-Schlüssel erforderlich.

| Lauf auf Windows x64, SDK 11.0.100 | Ergebnis | Dauer |
|---|---|---|
| Release-Build der unveränderten Solution | Exit 0, 0 Warnungen, 0 Fehler | 5 min 28 s |
| Schnelle CI-Suite der unveränderten Testassembly | Exit 0, 3.066 bestanden, 0 fehlgeschlagen, 8 übersprungen (3.074 insgesamt) | 5 min 18 s |
| Schnelle CI-Suite mit beiden Golden-Tests | Exit 0, 3.068 bestanden, 0 fehlgeschlagen, 8 übersprungen (3.076 insgesamt) | 4 min 14 s |

Der Build verwendete `dotnet build VertexBPMN.sln --configuration Release --no-restore -p:SkipBpmnIoAssetBuild=true -m:1 --disable-build-servers`. Der erste Start der .NET-CLI in der Windows-Sandbox scheiterte beim Lesen der Prozessstartzeit. Der autorisierte Wiederholungslauf lieferte das ausgewiesene Ergebnis. Die schnelle Suite lief mit folgendem Befehl aus [Test (CI-safe suite)](../../.github/workflows/ci.yml).

```powershell
dotnet test tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj --configuration Release --no-build --no-restore `
  --filter-not-trait "Category=Phase3ExternalAcceptance" `
  --filter-not-trait "Category=Phase4OutageAcceptance" `
  --filter-not-trait "Category=Phase5RecoveryAcceptance" `
  --filter-not-trait "Category=Phase6LoadAndSoakAcceptance" `
  --filter-not-trait "Category=Phase7ConformanceAcceptance" `
  --filter-not-trait "Category=Phase8MonitoringAcceptance" `
  --filter-not-trait "Category=ExternalTaskPostgres" `
  --filter-not-trait "Category=SqlServerInboxAcceptance" `
  --filter-not-trait "Category=SqlServerMigrationAcceptance" `
  --filter-not-trait "Category=SqlServerRecoveryAcceptance" `
  --filter-not-trait "Category=ExternalAgentProcessRecovery" `
  --filter-not-trait "Category=ContractReviewOllama" `
  --filter-not-trait "Category=AiModelingLocalLlm" `
  --filter-not-trait "Category=ContractReviewBenchmark" `
  --filter-not-trait "Category=Lc09PostgresContract" `
  --filter-not-trait "Category=Lc10PostgresContract" `
  --filter-not-class "VertexBPMN.Tests.Conformance.DistributedConformanceTests" `
  --max-parallel-test-modules 1
```

### Abnahme von M0

| ID | Soll | Gemessen und belegt | Status |
|---|---|---|---|
| M0-1 | 9 Ausgangsbefunde | 9 geprüfte Befunde mit Quellen in der Bestandsaufnahme | Lokal geprüft |
| M0-2 | 8 Entscheidungen | 8 Entscheidungen mit Alternativen im ADR 004 | Lokal geprüft |
| M0-3 | Build, schnelle Suite und Studio-Inventar | Basisbuild ohne Warnungen und Fehler, 3.066 bestandene Tests, 8 übersprungen, 0 fehlgeschlagen. 38 Routen, 31 Navigationseinträge, 0 eigene Test-IDs der Seite | Lokal getestet |
| M0-4 | Aufrufer, Mandant und Feature lokalisieren | 2 direkte Produktionsnutzer, 3 Completion-Aufrufstellen, 2 API-Einstiege mit authentifiziertem Mandanten. Der ADR legt den Decorator fest | Lokal geprüft |
| M0-5 | Beide bisherigen Clientmethoden vor Produktänderungen prüfen | 2 von 2 Tests bestanden. Beide vergleichen HTTP-Methode, vollständige URL, Request- und Content-Header sowie die tatsächlichen UTF-8-Bodybytes am Handler-Eingang | Lokal getestet |
| M0-6 | Anfrageverträge beider Cloud-Anbieter belegen | 2 von 2 Anbieterprotokollen mit datierten Herstellerquellen im ADR, einschließlich JSON-Modus und Modellparametern | Quellen geprüft |

M0 fügt diesen Bericht, [ADR 004](../decisions/004-ki-modellregistrierung.md), [zwei Referenztests](../../tests/VertexBPMN.Tests/Modeling/OllamaGoldenRequestTests.cs) und die beiden Fixtures [complete.json](../../tests/VertexBPMN.Tests/TestData/Modeling/Ollama/complete.json) und [complete-json.json](../../tests/VertexBPMN.Tests/TestData/Modeling/Ollama/complete-json.json) hinzu. Die beiden direkten Tests liefen vor der ersten Produktcodeänderung mit folgendem Befehl.

```powershell
dotnet test tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore --filter-class VertexBPMN.Tests.Modeling.OllamaGoldenRequestTests
dotnet format whitespace tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj --include tests/VertexBPMN.Tests/Modeling/OllamaGoldenRequestTests.cs --verify-no-changes --no-restore
```

Das unabhängige Review mit GPT-6 Astra (`gpt-6-astra`, Reasoning `medium`) hat DM3 nach Ergänzung der HTTPS-Pflicht für Schlüssel an freigegebene private Hosts akzeptiert. Die Prüfung aller acht Clean-Code-Regeln ergab für die neue Testdatei keinen offenen Befund. Der erste Build mit den Referenztests meldete MA0002. Der Headervergleich verwendet jetzt explizit `StringComparer.Ordinal`. Der anschließende Release-Build meldete 0 Warnungen und 0 Fehler.

Die Formatprüfung endete mit Exit 0. Die schnelle Suite bestand zwei zusätzliche Tests und meldete dieselben acht Überspringungen. M0 ändert fünf Dateien, darunter null bestehende Tests und null Produktdateien. Als Nächstes folgen die drei mandantengebundenen Entitäten und die Migration im Arbeitspaket M1.
