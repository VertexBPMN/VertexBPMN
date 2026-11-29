# Maßnahmenplan zur .NET-11-Abnahme

**Planungsstand 29. November 2026, `master` bei `ffe7cc53`.** Die ersten beiden Arbeitspakete betreffen den Zugriff auf den eigenständigen MCP-Host und die einmalige Prozessausführung auf SQL Server. Beide sind unabhängig voneinander bearbeitbar. Der Zugangsschutz hat Vorrang vor einer externen Bereitstellung des Hosts. Die SQL-Server-Korrektur hat Vorrang vor einer Zusage zur Idempotenz auf diesem Provider. Grundlage sind der [Abnahmebericht](2026-11-28-dotnet11-abnahme.md), der [Runtime-Bericht](2026-11-28-dotnet11-runtime.md), der [Oberflächenbericht](2026-11-28-dotnet11-oberflaechen.md) und die [Supportmatrix](../reference/product-support-matrix.md).

## Reihenfolge und Verantwortlichkeiten

| Priorität | Paket und betroffene Komponente | Voraussetzung für den Abschluss |
| --- | --- | --- |
| 1 | A1 · Eigenständiger MCP-Host · Integration und Identity | Beide Transporte bestehen dieselben Zugriffsverträge. |
| 1 | A2 · Konkurrierender Prozessstart · Runtime und SQL Server | Zwei Hosts liefern auf einer echten SQL-Server-Instanz denselben Geschäftsprozess. |
| 2 | A3 · Worker-Rebalancing · Engine und Persistenz | Die gespeicherte Zuweisung übersteht Konkurrenz und Neustart. |
| 2 | A4 · Vertrauenswürdige Plug-ins · API | Der veröffentlichte Host akzeptiert eine zugelassene Assembly und weist ungeprüfte Dateien vor der Ausführung ab. |
| 2 | A5 · Betriebsmetriken · API und Monitoring | Prozess- und Workerzahlen stimmen mit der beobachteten Last überein. Für Workerzahlen den dauerhaften Datenbestand aus A3 nutzen. |
| 2 | A6 · KI, Kontext und asynchrone Agenten · Application und Integration | Jeder beworbene Adapter liefert ein überprüfbares Ergebnis aus seiner Quelle. |
| 2 | A7 · Speicher unter Mehrbenutzerlast · Studio, API und Betrieb | Messung früh beginnen, den Dauerlauf mit dem freizugebenden Stand nach A1/A3/A5 wiederholen. |
| 3 | A8 · DMN-Auswertung · Application | Der Benchmark entscheidet, ob eine Cache-Änderung sinnvoll ist. |
| Separat | Q1–Q5 · Betriebsabnahmen und T1 · Turso | Jeweils abhängig vom gewählten Profil, Zugang oder Provider. |

Alle A- und Q-Pakete sind für den hier beschriebenen Umfang **offen**. T1 ist eine **Providerentscheidung**. Die folgenden Abnahmekriterien sind geplante Prüfungen. Die beim Review bereits erzielten Ergebnisse stehen am Ende.

## Arbeitspakete

### A1 · Zugriffe auf den eigenständigen MCP-Host absichern

Der Standalone-Host behandelt `POST /mcp/jsonrpc` und `/mcp/ws` unterschiedlich. Zuerst für beide die vorhandenen ASP.NET-Core-Authentifizierungsmechanismen und eine gemeinsame Autorisierung konfigurieren. Bei jeder der fünf BPMN-Methoden den Mandanten aus der geprüften Identität an die Operation und den Instanzzugriff binden. Für Ereignisabonnements kommen derzeit erzeugte Beispieldaten und unbegrenzte Channels hinzu. Danach echte Instanzereignisse anbinden, Puffer begrenzen und Abonnements beim Trennen freigeben. [Host und Transporte](../../src/VertexBPMN.Integration/McpAdapter/Program.cs) · [Methoden und Ereignisse](../../src/VertexBPMN.Integration/McpAdapter/McpServer.cs) · [Sicherheit der Haupt-API](../../src/VertexBPMN.Api/Security/SecurityConfiguration.cs)

**Abnahmetest**

Im gestarteten Host dieselbe Testmatrix über HTTP und WebSocket ausführen. Ein berechtigter Benutzer kann im eigenen Mandanten listen, starten und Zustand abfragen. Ereignisoperationen und Streaming entsprechend dem jeweiligen Transport prüfen. Ohne gültige Anmeldung, mit unzureichender Rolle oder fremder Instanz werden Zugriffe abgewiesen. Zwei parallele Mandanten sehen ausschließlich eigene Ergebnisse und Ereignisse. Wiederholtes Verbinden und Trennen bringt die Zahl der Abonnements auf den Ausgangswert. Die Protokollübersicht führt die fünf BPMN-Methoden des Adapters und die zwei CMMN-gRPC-Dienste getrennt. Eine DMN-Operation über diese Protokolle bräuchte eine eigene Produktentscheidung. [MCP-Verträge](../../tests/VertexBPMN.Tests/Integration/Mcp) · [gRPC-Verträge](../../tests/VertexBPMN.Tests/Integration/Api/GrpcContractTests.cs)

### A2 · Gleichzeitige Starts auf SQL Server idempotent machen

`ClaimInboxAsync` behandelt Kollisionen auf dem eindeutigen Inbox-Schlüssel bisher für PostgreSQL und SQLite. Zuerst den Zwei-Replika-Test gegen eine isolierte SQL-Server-Datenbank ausführen und den Fehler mit synchron gestarteten Requests belegen. Dann die SQL-Server-Fehler 2601/2627 für den betroffenen Index erkennen und das bereits gespeicherte Ergebnis nach dem Rollback laden. Eine andere Constraint-Verletzung muss als Fehler sichtbar bleiben. [Konfliktbehandlung](../../src/VertexBPMN.Engine/Execution/PersistentProcessExecutionRuntime.cs) · [bestehender Replikavertrag](../../tests/VertexBPMN.Tests/Acceptance/PersistentRuntimePhase2AcceptanceTests.cs)

**Abnahmetest**

Beide Hosts starten denselben Schlüssel für denselben Mandanten. Beide Antworten enthalten dieselbe Instanz-ID. Die Datenbank enthält genau eine Instanz, einen abgeschlossenen Inbox-Eintrag und den erwarteten fachlichen Effekt genau einmal. Nach einem Neustart liefert eine Wiederholung dieselbe ID. Ein zweiter Mandant kann denselben Schlüssel unabhängig benutzen. Die mitbenutzte Claim-Logik für Nachrichten, Signale, Task-Abschluss und Incident-Recovery erhält Regressionstests. PostgreSQL und SQLite behalten ihre bisherigen Ergebnisse. SQL-Server-Migration aus Bestandsdaten wird in Q1 gesondert geprüft.

### A3 · Worker und Token dauerhaft zuordnen

Die API zählt geeignete Worker in einer an den Request gebundenen Worker-Liste. `RebalanceAsync` erhöht den Zähler schon bei der Auswahl. Registrierung, Heartbeat und Kandidatenauswahl an den persistenten Workerbestand anbinden. Je verschiebbarem Token die Zuweisung unter Prüfung des aktuellen Besitzers, Zustands und der Kapazität atomar speichern. Zurückmelden, wie viele Zuweisungen tatsächlich geändert wurden. Die Verarbeitung großer Rückstände in begrenzten Batches vorsehen. [Load-Balancer-API](../../src/VertexBPMN.Api/Controllers/LoadBalancerController.cs) · [Auswahl und Zähler](../../src/VertexBPMN.Application/LoadBalancingService.cs) · [Workerbestand](../../src/VertexBPMN.Engine/Execution/PersistentWorkerNodeManager.cs) · [Tokenspeicher](../../src/VertexBPMN.Infrastructure/Stores/ProductionProcessInstanceStore.cs)

**Abnahmetest**

Zwei Worker über getrennte Requests registrieren. Zwei API-Hosts balancieren gleichzeitig gegen dieselbe Datenbank. Nach Neustart stimmen gespeicherter Besitzer und bestätigte Änderungen überein. Ein gültiger aktiver Lease bleibt geschützt, ungeeignete und ausgelastete Worker erhalten keine Arbeit. Erneuter Aufruf bei unverändertem, ausgeglichenem Bestand meldet null Änderungen. Jedes verarbeitete Token führt genau einmal zur fachlichen Fortsetzung.

### A4 · Zugelassene Plug-ins sicher aktivieren

Der Host verlangt eine explizite Dateiliste mit Hashes. Der anschließende Validator lehnt auch passende Assemblies ab. Die Vertrauensregel für Herausgeber und Signatur festlegen, einen etablierten Verifier einsetzen und vor dem Laden Hash, Größenlimit und erforderliche Signatur am tatsächlich geladenen Inhalt prüfen. Die standardmäßige Sperre bei fehlender Konfiguration erhalten. [Startprüfung](../../src/VertexBPMN.Api/Program.cs) · [Validator](../../src/VertexBPMN.Api/Plugins/PluginSecurityManager.cs) · [Ladezyklus](../../src/VertexBPMN.Api/Plugins/PluginManager.cs)

**Abnahmetest**

Ein freigegebenes Referenz-Plug-in im veröffentlichten Release-Host laden, initialisieren, eine beobachtbare Operation ausführen und entladen. Für eine veränderte, übergroße, ungelistete oder von einem unbekannten Herausgeber signierte Assembly muss die Prüfung vor dem ersten Plug-in-Aufruf abbrechen. Geprüfte Kombination aus Host-, Vertrags- und Plug-in-Version dokumentieren.

### A5 · Prozess- und Workerdiagnose auf echte Daten umstellen

Der Performance-Controller liefert feste Prozesszahlen, Worker und Auslastungswerte. Die Felder für Bestandszahlen, Zeitreihen und Gesundheit ihren tatsächlichen Quellen zuordnen. Persistierte Runtime-Zustände und Heartbeats aggregieren, Messintervalle benennen und fehlende Daten als nicht verfügbar ausweisen. Für die angebotene Start-/Stoppsteuerung die tatsächliche Wirkung prüfen. Abfragefenster und Anzahl gehaltener Messpunkte begrenzen. [Performance-Controller](../../src/VertexBPMN.Api/Controllers/PerformanceController.cs) · [Metriken-API](../../src/VertexBPMN.Api/Controllers/MetricsController.cs) · [Monitoringverträge](../../tests/VertexBPMN.Tests/Acceptance/Phase8MonitoringAcceptanceTests.cs)

**Abnahmetest**

Mit leerem Store beginnen, bekannte Prozesse starten und abschließen, Worker anmelden und einen Heartbeat auslaufen lassen. Jede Änderung muss im richtigen Zeitfenster und Berechtigungskontext in den API-Antworten sichtbar werden. Fehler einer Datenquelle, Leerlauf und Lastspitze ergeben unterscheidbare Zustände. Historie und Speicher bleiben bei fortlaufender Abfrage begrenzt.

### A6 · Simulierte KI- und Agentenergebnisse ablösen

| Teilschritt | Umsetzung | Abnahme |
| --- | --- | --- |
| Generischer KI-Handler | Die unterstützten Aliase an registrierte Provideradapter binden. Fehlende Konfiguration als fachlich erkennbaren Fehler behandeln. [Generischer Handler](../../src/VertexBPMN.Application/Handlers/GenericAiServiceTaskHandler.cs) | Eine vorgegebene Providerantwort erreicht den Prozess. Fehler, Timeout und Abbruch erzeugen keinen Erfolg. Danach jeden beworbenen Liveanbieter gemäß Q3 separat prüfen. |
| Kontextanreicherung | Datenbank, Cache und zusammengesetzte Quellen an mandantengebundene Daten anbinden. Den konfigurierten Transformationsausdruck validieren und auswerten. Eine absichtlich gewählte Mock-Quelle eindeutig kennzeichnen. [Kontext-Handler](../../src/VertexBPMN.Application/Handlers/ContextEnrichmentServiceTaskHandler.cs) | Ein geänderter Datensatz erscheint im Ergebnis. Transformation, Merge und Cache-Miss liefern erwartete Werte, ein fehlerhafter Ausdruck meldet einen Fehler. Bei gleichem Schlüssel bleiben die Daten zweier Mandanten getrennt. |
| Asynchrone Agentenantwort | Der direkte HTTP-Aufruf existiert. Für das Warten eine echte Antwort über die Korrelations-ID dem richtigen Auftrag zuordnen und offene Wartevorgänge zeitlich begrenzen. [Agenten-Plug-in](../../src/VertexBPMN.Integration/McpAgentPlugin/McpAgentPlugin.cs) | Zwei zeitversetzt und in vertauschter Reihenfolge beantwortete Aufträge erhalten jeweils ihre eigene Antwort. Unbekannte oder doppelte Antwort, Timeout und Abbruch sind prüfbar. Nach Abschluss bleiben keine offenen Wartevorgänge. Ein Aufruf über den Plug-in-Host folgt nach A4. |

### A7 · Speicher- und Kapazitätsgrenzen für API und Studio bestimmen

Die Einzelbenutzermessungen und der kurze P6-Lasttest reichen für eine Kapazitätszusage noch nicht aus. Das Betriebs-Runbook gibt **1–10 Prozessstarts/s, 50–500 parallele Benutzer, p95 unter 1 s, p99 unter 3 s und 24–72 Stunden Dauerlast** vor. Mit einem kurzen reproduzierbaren Lauf beginnen. Für die förmliche Abnahme Replikazahl, Ressourcenlimits, Lastmix, Messintervall sowie zulässigen Speicheranstieg in MiB je Prozess und Stunde vor dem Lauf festhalten. [Zielprofil](../runbooks/production-deployment.md) · [P6-Lasttreiber](../../tests/VertexBPMN.Tests/Acceptance/Phase6LoadAndSoakAcceptanceTests.cs) · [bisherige Speichermessungen](2026-11-28-dotnet11-runtime.md)

**Abnahmetest**

Aufwärmen, parallele Studio-Sitzungen mit Login, Editorwechsel und Debug-Schritten aufbauen, Last halten, Sitzungen schließen und über die konfigurierte Aufbewahrungszeit hinaus beobachten. Für Studio und API getrennt Arbeitssatz, privaten beziehungsweise Container-Speicher, verwalteten Heap, Allokationsrate und GC aufzeichnen. Aktive Circuits, Debugger-Sperren, Abonnements und Outbox-Rückstand mitmessen. Erfolg erfordert die festgelegten Latenz- und Speicherbudgets, Abbau des Rückstands, Freigabe beendeter Sitzungen und ausbleibende speicherbedingte Neustarts. Rohdaten, Perzentile und Verlauf nach Entlastung je Prozess ausweisen.

### A8 · DMN-Parsing messen und über einen Cache entscheiden

`EvaluateDecisionTable` parst das gespeicherte XML bei jeder Auswertung. Für eine kleine Tabelle und einen größeren Entscheidungsgraphen Kaltstart und Wiederholungen in separaten Release-Prozessen vergleichen. Laufzeitperzentile, Bytes pro Auswertung und gehaltenen Heap bei vielen unterschiedlichen Definitionen erfassen. Falls das Parsing relevant ist, einen größenbegrenzten Cache gegen dieselbe Baseline testen. Mandant, Decision-Key und exakte Inhaltsidentität oder Revision bilden den Cache-Schlüssel. [DecisionService](../../src/VertexBPMN.Application/DecisionService.cs) · [Entscheidungsgraph](../../src/VertexBPMN.Application/DmnDecisionGraph.cs)

**Abnahmetest**

Eine Cache-Übernahme erfordert einen reproduzierbaren Gewinn, dieselben Ergebnisse im gepinnten DMN-TCK, korrekte Neuauswertung nach Redeployment und Isolation bei gleichem Decision-Key in verschiedenen Mandanten. Verdrängung und Speicherobergrenze unter paralleler Last prüfen. Ergibt sich kein belastbarer Vorteil, schließt das dokumentierte Messergebnis dieses Paket ab.

## Betriebsabnahmen je Zielprofil

| Paket | Voraussetzung und geplanter Nachweis |
| --- | --- |
| **Q1 · Datenbanken, Migration und Wiederanlauf** | Auf jeder zugesagten Zieldatenbank aus anonymisiertem Bestand aktualisieren, historische Formular-Hashes vergleichen und Live-Prozessmigration mit Snapshot, Rollback und Fortsetzung prüfen. Auf PostgreSQL die relevanten P3/P4/P5/P7-, externen Worker- und LC09/LC10-Verträge am gewählten Freigabe-Commit ausführen. Bei Prozessabbruch Lease-Ablauf, Schutz vor verspätetem Abschluss und genau einen fachlichen Effekt belegen. Backup tatsächlich wiederherstellen. Offene Aufgabe, Instanz und Timer müssen erhalten sein. Das Zielprofil verlangt RPO ≤ 15 min und RTO ≤ 4 h. [Formularmigration](../../tests/VertexBPMN.Tests/Unit/Infrastructure/LegacyTaskFormHashMigrationTests.cs) · [Live-Migration](../../tests/VertexBPMN.Tests/Acceptance/LiveProcessMigrationAcceptanceTests.cs) · [Worker-Recovery](../../tests/VertexBPMN.Tests/Acceptance/ExternalAgentProcessRecoveryAcceptanceTests.cs) · [Restore-Verträge](../../tests/VertexBPMN.Tests/Acceptance/Phase5RecoveryAcceptanceTests.cs) |
| **Q2 · Broker und Azure** | RabbitMQ/PostgreSQL am Zielstand erneut prüfen. Eine an Kafka veröffentlichte Nachricht mit separatem Consumer anhand ihrer stabilen ID beobachten. Für Azure Service Bus den geplanten Live-Vertrag mit Lockverlust, Commit vor Quittung, Wiederzustellung, einmaligem Geschäftseffekt und Dead Letter ausführen. Auf autorisiertem Staging-Profil Dienstidentität, PostgreSQL, Blob/Key-Vault-Keyring über zwei frische Instanzen, Sitzungswechsel, Readiness, Rollout/Rollback und Telemetrie belegen. Voraussetzung sind benannte Ressourcen, Budget und Bereinigung. [Broker-Verträge](../../tests/VertexBPMN.Tests/Acceptance/ExternalBrokerPhase3AcceptanceTests.cs) · [Service-Bus-Prüfplan](../runbooks/azure-service-bus-integration-tests.md) · [Azure-Plan](2026-09-17_Azure-Deployment-und-Service-Bus-Umsetzungsplan.md) · [Keyring-Vertrag](../../tests/VertexBPMN.Tests/Acceptance/AzureDataProtectionKeyRingAcceptanceTests.cs) |
| **Q3 · Fremdsysteme und Modellqualität** | Mit isolierten Testkonten OpenAI, Anthropic und Gemini je Adapter prüfen. Für Ollama Modellversion und Referenzfälle festhalten. Die beiden TypeSafe-Live-Fälle müssen gültige und fehlerhafte Übergaben unterscheiden. Für Prognosen einen anonymisierten, zeitlich getrennten Prüfkorpus und eine vorab festgelegte fachliche Fehlerschwelle gegen eine einfache Vergleichsprognose verwenden. Je zugesagtem Connector n8n-/OpenAPI-Import, Ausführung gegen Test-HTTP/SMTP, Credential-Rotation und Lesen mit bestehendem Keyring belegen. Hosted Git über freigegebenes Test-Repository mit HTTPS/SSH, erlaubtem Push/PR und verweigertem Fremdzugriff abnehmen. [TypeSafe](../../tests/VertexBPMN.Tests/Acceptance/TypeSafeConformanceAcceptanceTests.cs) · [Ollama](../../tests/VertexBPMN.Tests/Acceptance/ContractReviewOllamaAcceptanceTests.cs) · [Prognosedienst](../../src/VertexBPMN.Api/ML/HistoricalPredictiveAnalyticsService.cs) · [Connectorvertrag](../../tests/VertexBPMN.Tests/Acceptance/ImportedConnectorBindingExecutionTests.cs) · [Git-Verträge](../../tests/VertexBPMN.SourceControl.Tests) |
| **Q4 · Portal, Browser und physische Passkeys** | Die veröffentlichte PWA neu installieren, eine Aufgabe offline abschließen, beim Wiederverbinden genau einmal übertragen und einen Revisionskonflikt sichtbar machen. Mit zweiter App-Version das Service-Worker-Upgrade sowie Benutzer- und Mandantenwechsel bei befüllter Queue prüfen. Die geänderten Studio-Assetabhängigkeiten auf dem vorgesehenen Stand mit ihrem Build und den relevanten Editorabläufen prüfen. Reale Passkeys am vorgesehenen RP mit Testidentitäten für Registrierung, Anmeldung, Geräteverlust und Recovery einschließlich der MFA-Regeln abnehmen. [PWA-Browservertrag](../../tests/VertexBPMN.Studio.UiTests/PublishedPortalPwaTests.cs) · [Offline-Replay](../../src/VertexBPMN.Application/Offline/OfflineCompletionReplayService.cs) · [Passkey-Abnahme](2026-10-13_Keycloak-Passkeys_AIA-und-Tenant-Abnahme.md) |
| **Q5 · Öffentliche Verträge und Supportaussagen** | Die beworbenen SDK-Operationen, CLI-Kommandos, Camunda-orientierten Identitätsressourcen und Protokolle ihren öffentlichen Einstiegspunkten zuordnen. Für bisher nur über Hilfe, Schema oder Testserver geprüfte Zusagen einen realen Positiv- und passenden Fehlerfall ergänzen. Für weitergehende Normzusagen den genauen BPMN-, DMN- oder CMMN-Korpus samt Version, erwarteter Semantik und ausgeführten Fällen benennen. README und Supportmatrix nach jeder belegten Erweiterung präzisieren. [SDK](../../src/VertexBPMN.Sdk/VertexBpmnClient.cs) · [CLI](../../src/VertexBPMN.Cli/CliApplication.cs) · [Supportmatrix](../reference/product-support-matrix.md) |

## T1 · Turso als optionalen Provider qualifizieren

Der geprüfte Upstream-Provider referenziert EF Core SQLite **9.0.9**, VertexBPMN verwendet EF Core **11**. Der erste Entscheidungspunkt ist ein reproduzierbarer, kompatibler Restore und ein ausführbarer EF-11-Vertrag. Wenn diese Voraussetzung fehlt, bleibt der Kandidat zurückgestellt. [Gepinntes Providerprojekt](https://github.com/tursodatabase/turso/blob/8cdb22087ac55d5c66d9e622d53f94f2344733e8/bindings/dotnet/src/Turso.EntityFrameworkCore.Sqlite/Turso.EntityFrameworkCore.Sqlite.csproj) · [VertexBPMN-Providerwahl](../../src/VertexBPMN.Infrastructure/InfrastructureModule.cs)

Danach einen begrenzten Pilotversuch mit Simulationsszenarien durchführen. Anlegen, Mandantentrennung und Wiederlesen nach Neustart prüfen. Eine Runtime-Freigabe erfordert zusätzlich die Bestandsmigration mit `vertex_sha256`, konkurrierende Leases, Inbox-/Outbox-Zustellung und Wiederanlauf nach Prozessabbruch. Für eine Sync-Zusage außerdem zwei zeitweise getrennte Replikate gezielt ändern und Ergebnis, Konflikte und Geschäftseffekte nach dem Verbinden prüfen. Die Entscheidung benennt den qualifizierten Modus und seine Grenzen. [Szenariokontext](../../src/VertexBPMN.Infrastructure/Persistence/Services/SimulationScenarioDbContext.cs) · [Runtime-Datenbankkontext](../../src/VertexBPMN.Infrastructure/Persistence/BpmnDbContext.cs)

## Vorhandene Nachweise und Abschluss

- **Behoben und nachgeprüft** sind die Fehler in den MIWG-Modellen B.1.0, B.2.0 und C.5.0. Die separate Suite bestand mit 21/21 Fällen. Zusätzliche Verträge prüfen Kindprozess, Rückkehr, wartenden externen Auftrag und globale User Tasks. Beim visuellen Debugger blieben nach 512, 1.024, 1.536 und 2.048 abgeschlossenen Schritten jeweils null Sperren zurück. Die Parser-Stringtabelle ist begrenzt und die 5.000-Elemente-Messung läuft isoliert. Diese Verträge bei Änderungen an den betroffenen Pfaden wiederholen. [Nachprüfung und Messungen](2026-11-28-dotnet11-abnahme.md)
- **Bereits qualifiziert** sind 3.391/3.391 DMN-TCK-Fälle auf Level 2/3, lokale Studio-/OIDC-Browserabläufe und die im Abnahmebericht genannten PostgreSQL-/RabbitMQ-, Recovery- und Low-Code-Verträge. Der Bericht kennzeichnet Zwischenbuilds. SDK und CLI 2.0.0 wurden aus NuGet.org gegen die Runtime auf SQLite geprüft. Die gemessenen Versionen und Profile bleiben die Bezugsgröße. [Abnahmebericht](2026-11-28-dotnet11-abnahme.md) · [Abnahme der öffentlichen Pakete](2026-11-28-dotnet11-abnahme.md#nachtrag-zur-paketabnahme-am-29-november-2026)
- **Lokale Prüfausgaben** belegten laut Abnahme nach der gesperrten Bereinigung rund 1,10 GiB Speicherplatz. Vor einer separat autorisierten Bereinigung Pfade und aktuelle Größe neu erfassen, den wiederverwendbaren TCK-Korpus erhalten und den tatsächlich freigewordenen Platz messen. Dies ist ein lokaler Betriebsauftrag. A7 misst den Speicherverbrauch der laufenden Anwendung. [Inventar der Prüfstände](2026-11-28-dotnet11-abnahme.md)

### Abschluss je Paket

Den Status mit Commit, betroffenem Profil, Versionsständen, Testfällen, Ergebnissen einschließlich Skips und verlinktem Lauf oder Messprotokoll fortschreiben. Bei Codeänderungen zuerst die Regression, dann Release-Build und den vorgesehenen CI-Umfang prüfen. Externe Abnahmen laufen separat gegen isolierte Systeme. Ein fehlender Zugang bleibt als offene Abnahme eingetragen. Vor Veröffentlichung des jeweiligen Slices das unabhängige Review durch GPT-6 Astra mit Denkaufwand Mittel abschließen. [CI-Auswahl](../../.github/workflows/ci.yml) · [Release-Gates](../runbooks/security-and-release-gates.md)
