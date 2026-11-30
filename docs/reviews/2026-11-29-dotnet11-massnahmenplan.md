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

Bei Planerstellung waren alle A- und Q-Pakete offen. Der Umsetzungsstand steht im Laufprotokoll. T1 ist eine **Providerentscheidung**. Die folgenden Abnahmekriterien sind geplante Prüfungen. Die beim Review bereits erzielten Ergebnisse stehen am Ende.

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


## Lokale Umsetzung ab 29. November 2026

Für diesen Durchlauf beauftragte der Auftraggeber die lokale Umsetzung und Prüfung ohne Code-Review. Anbieter-Testkonten, physische Passkeys, Azure-Staging und die förmliche Dauerlast bleiben eigene Freigaben.

### A1 · Eigenständiger MCP-Host

Zwei lokal gestartete Kestrel-Hosts und eine SQLite-Runtime prüfen alle fünf Methoden über HTTP und WebSocket. Sechs Transportfälle bestanden einschließlich paralleler Mandanten und drei wiederholter Trennungen bei einer noch laufenden Historienabfrage. Der Client liest fragmentierte UTF-8-Nachrichten, die History-API liefert höchstens 64 Ereignisse je Seite. Der exportierte OpenAPI-Vertrag stimmte mit dem laufenden Host überein. [Transportabnahme](../../tests/VertexBPMN.Tests/Integration/Mcp/McpHostAcceptanceTests.cs) · [Protokoll und Ereigniszustellung](../runbooks/mcp-adapter.md)

### A2 · Konkurrierende Starts auf SQL Server

Auf SQL Server 2025 LocalDB (17.0.4025.3) ließ sich die doppelte Einfügung der Inbox reproduzieren. Die Runtime erkennt 2601 und 2627 für den eindeutigen Inbox-Schlüssel, verwirft die fehlgeschlagene Transaktion und liest das gespeicherte Ergebnis. Zwei getrennte API-Hosts bestätigten dieselbe Instanz, eine zweite Instanz für einen anderen Mandanten und jeweils genau einen fachlichen Effekt. Auch die Wiederholung nach Neustart und eine unabhängige Constraint-Verletzung wurden geprüft. Beide SQL-Server-Abnahmetests bestanden. Die kombinierte Auswahl aus MCP, Mandantentrennung und SQLite-Replikaverträgen bestand mit 16 Fällen. [SQL-Server-Abnahme](../../tests/VertexBPMN.Tests/Acceptance/SqlServerInboxClaimAcceptanceTests.cs)

### A3 · Dauerhafte Worker-Zuweisung

Zwei Kestrel-Hosts mit gemeinsamer SQLite-Datenbank registrierten Worker und konkurrierten um dieselben Tokens. Nach einem Neustart waren bestätigte Zuweisungen und der einmalige fachliche Outbox-Effekt erhalten. Der Test prüft auch aktive Leases, Kapazität und einen weiteren Aufruf bei ausgeglichenem Bestand. [Rebalancing-Abnahme](../../tests/VertexBPMN.Tests/Acceptance/WorkerRebalanceAcceptanceTests.cs) · [Betrieb und Grenzen](../runbooks/worker-rebalancing.md)

### A4 · Zugelassene Plug-ins

Der veröffentlichte API-Host und die Vertragsassembly in Version 2.0.0.0 luden das signierte Referenz-Plug-in 1.0.0.0. Initialisierung und Aufruf hatten beobachtbare Ergebnisse, anschließend wurde das Plug-in entladen. Acht Negativfälle lieferten eine Ablehnung vor dem ersten Aufruf. Der Betreiber legt zugelassene Signaturzertifikate und Dateihashes fest. [Vertrauensregel und Reproduktion](../runbooks/trusted-plugins.md) · [Prüfung des veröffentlichten Hosts](../../scripts/verify-published-plugin.ps1)

### A5 · Betriebsmetriken

Drei lokale API-Abnahmetests belegten Prozessabschlüsse, auslaufende Worker-Heartbeats, Start und Stopp der HTTP-Messung sowie HTTP 503 beim Ausfall der Runtime-Datenquelle. Die administrativen Dashboard-Endpunkte lesen aggregierte Betriebsdaten. Eine API-Replik hält höchstens 1.440 Minutenwerte. Das Dashboard begrenzt Worker-Details auf 250 Zeilen und seine Dauerstichprobe auf 1.000 Abschlüsse. [API-Abnahme](../../tests/VertexBPMN.Tests/Acceptance/PerformanceDashboardAcceptanceTests.cs)

### A6 · Anbieter, Kontext und Agenten

Ein registrierter generischer Handler erhielt im persistenten BPMN-Prozess die Antwort eines lokalen HTTP-Anbieters. Der Prozess endete mit dem vom Testserver frisch erzeugten Wert. Der Test erreichte den vom Betreiber konfigurierten Endpunkt über die produktive DI-Registrierung. Neun Kontextverträge prüften unter anderem Mandantentrennung, aktualisierte Daten, Merge, FEEL und das Größenlimit. Der veröffentlichte API-Host erhielt über das signierte Agenten-Plug-in zwei verzögerte HTTP-202-Antworten in umgekehrter Reihenfolge und ordnete beide korrekt zu. Zwölf gezielte Plug-in-, Agenten- und HTTP-Ressourcentests bestanden. [Kontextquellen](../guide/context-enrichment.md) · [Agentenprotokoll](../../src/VertexBPMN.Integration/McpAgentPlugin/README.md)

### A7 · Speicher unter drei parallelen Studio-Sitzungen

Drei Benutzer meldeten sich in Chromium an, wechselten sechsmal den Editor und führten drei persistente Debug-Schritte aus. Bei 45 Prozessstarts lagen p95 bei 37,807 ms und p99 bei 74,169 ms. Nach 195 Sekunden Abkühlung waren die drei Circuits und der Outbox-Rückstand vollständig abgebaut. Gegenüber der warmen Ausgangsmessung blieb der private Speicher um 27,48 MiB bei der API und 51,82 MiB beim Studio erhöht. Beide Prozesse hielten das Budget des Kurztests ein. Der Freigabenachweis für 50–500 Benutzer und 24–72 Stunden bleibt offen. [Messwerte und Rohdaten](2026-11-30-studio-kapazitaet.md) · [Wiederholung](../runbooks/studio-capacity.md)

### A8 · DMN-Messung

56 getrennte Release-Prozesse lieferten Kalt-, Wiederholungs- und Verdrängungsmessungen. Bei wiederholter Auswertung der kleinen Tabelle sanken die Allokationen von 559.441 auf 305.297 Byte je Auswertung und der Median von 41,42 auf 27,64 ms. Beim Graphen mit 24 Vorausentscheidungen sanken die Allokationen um 7,5 %, seine p95- und p99-Latenzen stiegen. Der Cache begrenzt Einträge und XML-Größe. Vier Regressionstests decken Inhaltswechsel, Mandanten, Verdrängung, Parserfehler und parallele Nutzung ab. [Messprofil und Auswertung](2026-11-29-dotnet11-dmn-messung.md) · [Rohdaten aller Prozesse](2026-11-29-dotnet11-dmn-messwerte.jsonl)

### Q1 · SQL Server

Die lokal nachgestellte Bestandsmigration deckte einen für Indizes ungeeigneten SQL-Server-Spaltentyp und providerspezifische Abweichungen in historischen Migrationen auf. Nach der Korrektur liefen die fünf SQL-Server-Fachkontexte einschließlich wiederholtem Migrationsstart sowie eine separate SQLite-Dependency-Registry. Die Formular-Hash-Tests umfassen Unicode-Bestandsdaten. Das lokale Backup umfasste 10.314.240 Byte. Beim echten Restore betrug die obere RPO-Grenze 18,254 Sekunden, die Wiederanlaufzeit 14,072 Sekunden. Elf lokale Migrations-, Replikations- und Wiederherstellungsfälle bestanden im gezielten Lauf. Der abschließende Restore mit einem über Schrägstriche angegebenen Windows-Pfad bestätigte erneut dieselbe Sicherungsgröße, eine RPO-Obergrenze von 14,810 Sekunden und 7,496 Sekunden bis zum fachlichen Aufgabenabschluss. Die Werte gelten für den lokalen Testbestand. [Migration](../../tests/VertexBPMN.Tests/Acceptance/SqlServerMigrationAcceptanceTests.cs) · [Wiederherstellung](../../tests/VertexBPMN.Tests/Acceptance/SqlServerRecoveryAcceptanceTests.cs)

### Q1 und Q2 · PostgreSQL, RabbitMQ und Kafka

Sieben lokale Live-Migrationsfälle bestanden. Auf SQL Server und PostgreSQL blieben der Snapshot und die Fähigkeit zum Rollback erhalten, danach ließ sich die Instanz fortsetzen. Auf dem isolierten PostgreSQL/RabbitMQ-Profil bestanden vier Brokerverträge. Ein eigener Kafka-Consumer las beide Zustellungen aus dem Broker und bestätigte dieselbe stabile Nachrichten-ID. Der PostgreSQL-Restore dauerte bis zur Betriebsbereitschaft 4,4 Sekunden. Die offene Aufgabe, der Timer und die laufende Instanz blieben erhalten. Der Wiederanlauftest E11 bestand in 111,027 Sekunden mit lokalem Keycloak und qwen3:8b. Er beendete Worker und API während eines laufenden Lease, startete PostgreSQL aus seinem persistenten Volume neu und wies nach der erneuten Übernahme genau einen fachlichen Effekt nach. Die Abnahmen für Azure Service Bus, Managed Identity, Blob/Key Vault, Staging-Rollout und Rollback bleiben offen. [Provider, Testzahlen und Wiederherstellung](2026-11-30-lokale-datenbank-und-brokerabnahme.md)

### Q3 · Connectoren und Fremdsysteme

Ein statischer HTTP-Request aus n8n und eine importierte OpenAPI-Operation führten je einen persistenten BPMN-Prozess über einen lokalen HTTP-Endpunkt aus. Der SMTP-Vertrag prüfte die Übertragung an einen lokalen Mailserver. Nach einer Credential-Rotation öffnete eine zweite Dienstinstanz dieselbe SQLite-Datei mit dem vorhandenen Keyring. Sie las den neuen Wert für den Eigentümer und verweigerte ihn einem fremden Mandanten. n8n-Knoten mit dynamischer URL, Credentials oder zusätzlichen unübersetzten Optionen benötigen eine fachliche Prüfung vor der Aktivierung. Weitere 35 lokale Fälle bestanden ohne Skips. Sechs prüften die Prognoselogik und 29 die KI-Adapter einschließlich acht Protokollvarianten, Fehlerstatus, Timeout und Abbruch. Für die aus Trainingsdaten berechnete Prognose fehlt die Bewertung gegen einen zeitlich getrennten Fachkorpus und eine vorab festgelegte Fehlerschwelle. Externe Anbieterabnahmen mit OpenAI, Anthropic, Gemini und TypeSafe sowie das gehostete Git-Testrepository bleiben offen. [HTTP-Import](../../tests/VertexBPMN.Tests/Acceptance/ImportedConnectorBindingExecutionTests.cs) · [SMTP](../../tests/VertexBPMN.Tests/Unit/Application/EmailConnectorTransportTests.cs)

Die fachliche Ollama-Abnahme mit `qwen3:8b` und Ollama 0.40.19 bestand in 96,679 Sekunden auf acht CPU-Kernen mit 8 GiB Speicherlimit. Das Modell identifizierte im versionierten Referenzvertrag die erwartete Haftungsklausel mit Textbeleg. Auf vier CPU-Kernen überschritt derselbe Vertrag das Budget von 180 Sekunden. Zwischen Werkzeugaufrufen hält der Worker die Modellgewichte kurz vor und gibt sie mit der letzten Antwort frei. Das gemessene Maximum lag bei 5,73 GiB ohne OOM. Nach Abschluss meldete Ollama null geladene Modelle. [Modellprofil und Wiederanlauf](2026-11-30-lokale-datenbank-und-brokerabnahme.md)

Der vollständige lokale SourceControl-Lauf bestand mit 209/209 Fällen in 8 min 36 s ohne Skips. Er verwendete Git 2.56.1.windows.1, einen isolierten PostgreSQL-17.11-Container mit echtem Neustart und ein NTFS-Temp-Verzeichnis. Die Git-HTTP-/SSH-Fälle liefen gegen lokale Endpunkte. Der gesonderte Keycloak-Git-Vertrag steht unter Q4. [SourceControl-Tests](../../tests/VertexBPMN.SourceControl.Tests)

### Q4 · Portal, Studio und Anmeldung

Chromium installierte die veröffentlichte Portal-Shell und lud sie offline. Beim Upgrade auf eine weitere Service-Worker-Version blieb eine offline abgeschlossene Aufgabe erhalten. Ein Benutzer im selben Mandanten und ein Benutzer eines anderen Mandanten konnten den Entwurf weder sehen noch absenden. Nach erneuter Anmeldung des Besitzers ging genau ein Replay ein. Aufgaben- und Prozessabschluss standen je einmal in der dauerhaften History. Ein konkurrierender Claim erzeugte einen sichtbaren Revisionskonflikt, der das Neuladen überstand. Dabei wurden zwei Fehler des regulären Startpfades behoben. Das Portal migriert die lokale OIDC-Sitzungsdatenbank und die Runtime registriert den validierenden Task-Service für Offline-Replay.

Die Studio-Bundles wurden aus den gesperrten npm-Abhängigkeiten gebaut. Neun Editorprüfungen, der Moddle-Roundtrip und zehn Formular- und Entwurfstests bestanden. Chromium prüfte die BPMN-Elementeinfügung im veröffentlichten Editor. Die drei virtuellen WebAuthn-Verträge T13–T15 mit lokalem Keycloak bestanden, einschließlich Registrierung, Abbruch und Ablehnung bei fehlendem Mandanten. Der lokale Git-Identitätsvertrag mit Rollenentzug zwischen Claim und Commit bestand ebenfalls. Physische Passkeys, Geräteverlust, Recovery und MFA-Regeln am Zielsystem bleiben externe Abnahmen. [Passkey- und Git-Ergebnisse](2026-11-30-q4-passkeys-und-git-identitaet.md) [Offline-Vertrag und Wiederholung](../runbooks/portal-offline.md)

### Q5 · Öffentliche Verträge

Das unveränderte SDK 2.0.0 aus nuget.org wurde gegen einen gestarteten Kestrel-Host geprüft. Elf Vertragsfamilien mit 52 öffentlichen SDK-Signaturen, 21 Identitätsoperationen und zehn gRPC-Methoden bestanden. Ohne Mandantenkennung erhielten vier geschützte Listen HTTP 403. Ein fremdes Einzelobjekt lieferte HTTP 404. Für formulargebundene Aufgaben benötigt die API Revision, Schema-Hash und Idempotenzschlüssel. Das öffentliche SDK 2.0.0 unterstützt den Abschluss ungebundener Aufgaben. Der REST-Vertrag für gebundene Aufgaben wurde bis zum abgeschlossenen Prozess ausgeführt. [Vertragsinventar und Reproduktion](2026-11-29-q5-oeffentliche-vertraege.md)

Die von NuGet installierte CLI 2.0.0 durchlief 72 Prozessverträge einschließlich der interaktiven Shell. Sechs weitere Fälle prüften die korrigierte Branch-CLI. Diese meldet bei fachlichen Validierungsfehlern Exit 1. Über `register-dmn` und `register-cmmn` registrierte Modelle ließen sich nach Prozessende aus der Datenbank bytegenau zurücklesen. Das veröffentlichte Paket 2.0.0 weist die dokumentierten Abweichungen weiterhin auf. [Paketversion, Rückgabecodes und Datenbankbefunde](2026-11-29-public-cli-vertraege.md)

### T1 · Entscheidung zu Turso

Der isolierte Kontroll-Restore für `net11.0` und `Microsoft.EntityFrameworkCore.Sqlite` 11.0.0 war erfolgreich. Derselbe Restore mit der zusätzlichen Referenz `Turso.EntityFrameworkCore.Sqlite` und Versionsbereich `*` ergab auf nuget.org `NU1101`. Das geprüfte Upstream-Projekt referenziert EF Core SQLite 9.0.9. Der EF-11-Laufzeitvertrag und die Aufnahme als VertexBPMN-Provider bleiben zurückgestellt, bis ein kompatibles, beziehbares Paket vorliegt. [Gepinnter Upstream-Stand](https://github.com/tursodatabase/turso/blob/8cdb22087ac55d5c66d9e622d53f94f2344733e8/bindings/dotnet/src/Turso.EntityFrameworkCore.Sqlite/Turso.EntityFrameworkCore.Sqlite.csproj)

### Übergreifende lokale Prüfung

| Prüfung | Lokales Ergebnis |
| --- | --- |
| Release-Build der gesamten Solution | .NET SDK 11.0.100, 0 Warnungen und 0 Fehler. Die Studio-Bundles wurden im separaten npm-Build erzeugt. |
| CI-Auswahl aus dem Workflow | 2.620 Fälle, davon 2.612 bestanden, 8 übersprungen und 0 fehlgeschlagen. Alle fünf PostgreSQL-Skips bestanden separat auf PostgreSQL 17.11. Vier davon betreffen die Dependency Registry. Der fünfte prüfte OIDC-Sitzungsmigration, Verschlüsselung, Revision und Ablauf. Zwei TypeSafe-Live-Fälle und ein Azure-Keyring-Fall bleiben externe Abnahmen. |
| Authentication und EditorValidation | 21/21 und 8/8 bestanden. |
| Gezielte Regressionen nach den Korrekturen | 65/65 bestanden. Darunter waren die Rate-Limiter-Lebensdauer bei zusätzlichem Monitoringdienst, Credential-Rotation nach Neustart, Offline-Replay, Worker-Rebalancing, HTTP-Import, SMTP und MCP. |
| BPMN-MIWG und verwandte Ausführungsverträge | 50/50 bestanden. Der Testumfang umfasst die ausgewählten Modelle und ihre Referenzfälle. |
| DMN-TCK | 3.391/3.391 im gepinnten Korpus auf Level 2 und 3 bestanden. Für jeden Testfall blieb das fachliche Soll unverändert. [A8 und Korpus](2026-11-29-dotnet11-dmn-messung.md) |
| Öffentlicher OpenAPI-Vertrag | Der Export aus der gestarteten API stimmte vollständig mit dem eingecheckten JSON-Dokument überein. |

### Platzbedarf der lokalen Prüfläufe

Die größeren Buildkopien und Modelldaten lagen auf D:. Eine Zwischenmessung der 13 benannten Verzeichnisse in `VertexBPMN-local-qual/2026-11-29` ergab 5,76 GiB logische Dateigröße, davon rund 3,83 GiB für den separaten Buildstand. Das Modellprofil von Ollama liegt außerhalb dieser Zwischenmessung. Die temporäre CLI-Installation und ihre Prüfpublikation gaben zusammen 707 MiB frei. Das Löschen des Ollama-Archivs und der Modelldatei gab weitere 6.874.988.544 Byte netto auf D: frei. Nach dem Abbau standen 16,85 GiB auf C: und 1.343,67 GiB auf D: zur Verfügung. Die automatische Freigabeprüfung sperrte die angeforderte Löschung weiterer lokaler Prüfausgaben sowie zweier DPAPI-geschützter Hilfsdateien. Diese Dateien liegen außerhalb des Repositorys.
