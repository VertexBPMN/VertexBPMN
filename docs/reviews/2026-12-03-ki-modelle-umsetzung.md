# KI-Modelle im Studio · Implementierung und Abnahme

Die [Bestandsaufnahme](2026-12-03-ki-modelle-bestandsaufnahme.md) enthält die Ausgangsmessung auf `9924baf3` und die Kriterien für spätere Vergleiche. [ADR 004](../decisions/004-ki-modellregistrierung.md) dokumentiert die acht Entwurfsentscheidungen.

## M1 · Persistenz und Mandantengrenze

Verbindungen, Zuordnungen und Einstellungen erhalten eigene Tabellen. Der Schlüssel der Verbindung enthält die Mandantenkennung, die auch Teil des Fremdschlüssels jeder Zuordnung ist. Eine vorhandene Zuordnung verhindert das Löschen ihrer Verbindung. Die mandantengebundenen Abfragen verwenden den Filter bereits vor der weiteren LINQ-Komposition. Die Migration legt `ai-models` mit dem Startwert `false` an.

| ID | Soll | Gemessen | Beleg und Status |
|---|---|---|---|
| M1-1 | 3 Entitäten, eindeutige Namen und Featurezuordnungen pro Mandant | 3 Tabellen mit 3 Versionsfeldern. Die Datenbank weist doppelte Namen, doppelte Bindungen und das Löschen einer gebundenen Verbindung zurück. Ein veraltetes Update scheitert an der Versionsprüfung. | [Persistenztests](../../tests/VertexBPMN.Tests/Modeling/AiModelPersistenceTests.cs), lokal getestet |
| M1-2 | Snapshot ohne Modellabweichung, SQLite-Lauf, gemeinsamer Migrationspfad für PostgreSQL und SQL Server | 0 ausstehende Modelländerungen. Upgrade, Schreiben, Lesen und Downgrade auf SQLite und PostgreSQL 17.11 bestanden. Das bestehende Flag behielt seinen Wert. Up-/Down-SQL für PostgreSQL und SQL Server erfolgreich generiert und geprüft. | [Migrationstests](../../tests/VertexBPMN.Tests/Modeling/AiModelMigrationTests.cs), [SQL-Verträge](../../tests/VertexBPMN.Tests/AiModels/AiModelMigrationSqlTests.cs), lokal getestet. SQL Server extern offen |
| M1-3 | Mindestens 6 Isolationstests, 0 Zugriffe über Mandantengrenzen | 6 Lese- und Mutationstests für die 3 Tabellen bestanden. Ein siebter Test versucht eine mandantenübergreifende Zuordnung, die der Fremdschlüssel zurückweist. 0 fremde Treffer oder Änderungen | [Persistenztests](../../tests/VertexBPMN.Tests/Modeling/AiModelPersistenceTests.cs), lokal getestet |

Die Änderungen umfassen die drei Entitäten [AiModelConnection](../../src/VertexBPMN.Domain/Entities/AiModelConnection.cs), [AiFeatureBinding](../../src/VertexBPMN.Domain/Entities/AiFeatureBinding.cs) und [AiTenantSettings](../../src/VertexBPMN.Domain/Entities/AiTenantSettings.cs), [Abfragen](../../src/VertexBPMN.Infrastructure/Persistence/AiModelQueries.cs), [Mapping](../../src/VertexBPMN.Infrastructure/Persistence/AiModelRegistryMapping.cs), [DbContext](../../src/VertexBPMN.Infrastructure/Persistence/BpmnDbContext.cs), [Migration](../../src/VertexBPMN.Infrastructure/Persistence/Migrations/Bpmn/20261203120000_AiModelRegistry.cs), deren Designer, den [Snapshot](../../src/VertexBPMN.Infrastructure/Persistence/Migrations/Bpmn/BpmnDbContextModelSnapshot.cs) und vier neue Testdateien, einschließlich der [Grenzfälle für Mandantenkennungen](../../tests/VertexBPMN.Tests/AiModels/AiModelTenantIdTests.cs).

Die Einstellungen speichern die Testzeitpunkte für das gleitende Minutenlimit. Die Herkunft der Credential-Referenz und der Änderungszeitpunkt des Schlüssels stehen bei der Verbindung. Ein Schreibdienst muss die jeweilige Version bei Änderungen erhöhen. Der Datenbankabgleich verwendet die ursprüngliche Version.

| Prüfung | Ausführung und Ergebnis |
|---|---|
| Solution-Build | Release-Befehl aus M0, Exit 0, 0 Warnungen, 0 Fehler |
| Schnelle CI-Suite | Unveränderter CI-Befehl aus M0. 3.090 bestanden, 0 fehlgeschlagen, 8 übersprungen (3.098 insgesamt), 4 min 28 s. Gegenüber der ursprünglichen Basis 24 zusätzliche bestandene Tests und 0 zusätzliche Überspringungen |
| Gezielte Tests | Die vier unten angegebenen Klassen bestanden 22 von 22 Fällen, darunter sieben Grenzfälle für Mandantenkennungen |
| PostgreSQL | `DisposablePostgresUpgradesPersistsAndRollsBackAsync` als separater Test, 1 bestanden, 0 übersprungen, 0 fehlgeschlagen, 8,262 s Testzeit. Der freigegebene temporäre PostgreSQL-17.11-Container band nur an Loopback. Nach dem Lauf waren 0 Testdatenbanken, 0 Testcontainer und 0 zugehörige Listener übrig |
| Zeilenabdeckung | MTP/Cobertura meldete für jede der 6 neuen handgeschriebenen Produktklassen 100 % der instrumentierten Zeilen, einschließlich der Migration. Der Messlauf mit 22 Tests endete mit Exit 0 |
| Format und Review | `dotnet format whitespace VertexBPMN.sln --verify-no-changes --no-restore --include …` für die 10 neuen handgeschriebenen C#-Dateien nach Korrektur der Zeilenenden erfolgreich. Unabhängiges Review mit GPT-6 Astra (`gpt-6-astra`, `medium`), 0 offene Befunde |

```powershell
dotnet test tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore `
  --filter-class VertexBPMN.Tests.AiModels.AiModelMigrationSqlTests VertexBPMN.Tests.AiModels.AiModelTenantIdTests VertexBPMN.Tests.Modeling.AiModelPersistenceTests VertexBPMN.Tests.Modeling.AiModelMigrationTests `
  --filter-not-trait Category=Phase3ExternalAcceptance
dotnet test tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore `
  --filter-method VertexBPMN.Tests.Modeling.AiModelMigrationTests.DisposablePostgresUpgradesPersistsAndRollsBackAsync
```

Zur Abdeckungsmessung kamen beim ersten Befehl `--coverage --coverage-output-format cobertura --coverage-output <temporäre XML-Datei>` hinzu. Die Migrationsläufe verwendeten ausschließlich Wegwerfdatenbanken. Für Installation und Betrieb liegt die Migration als Datei vor.

Der Vergleich mit `9924baf3` ergab 0 Änderungen an bestehenden Testdateien, Projektabhängigkeiten, Modellierungsport, Entwurfsgenerator, Änderungsdienst, Studio-Konfiguration, Navigation und OpenAPI-Vertrag. Die Studio-Routen umfassen weiterhin 38 Einträge. Als Nächstes folgen die Zielprüfung für ausgehende HTTP-Aufrufe und die Einwilligungsregeln.

## M2 · Netzwerkziel und Einwilligung

| ID | Soll | Gemessen | Beleg und Status |
|---|---|---|---|
| M2-1 | Mindestens 30 Adressfälle mit erwarteter Einstufung | 54 von 54 parametrisierten Fällen bestanden. Eine gemischte DNS-Antwort mit einem unzulässigen Ziel wurde als Ganzes abgewiesen. | [Zielprüfung](../../tests/VertexBPMN.Tests/Modeling/AiModelEndpointValidatorTests.cs), lokal getestet |
| M2-2 | Ziel beim Verbinden erneut prüfen und Weiterleitungen sperren | Wechsel von öffentlicher zu privater DNS-Antwort bei der zweiten Auflösung führte zu 0 Verbindungen. Beim 302-Test verarbeitete der echte HTTP-Handler den Antwortstrom im Speicher, öffnete 1 Verbindung zum ursprünglichen Ziel und 0 zum Weiterleitungsziel. 7 Transportfälle bestanden. | [Transporttests](../../tests/VertexBPMN.Tests/Modeling/AiModelEndpointTransportTests.cs), lokal getestet |
| M2-3 | Mindestens 8 Prüfungen, Cloud-Ziel ohne Freigabe und Cloud-Aufrufe bei „Nur lokale Modelle“ gesperrt | 23 von 23 Fällen bestanden. Die Nutzungsprüfung sperrte auch einen Verbindungstest vor dem Provideraufruf. Ein Widerruf beließ die Bindung im gesperrten Zustand. Bei gleichzeitiger Zieländerung schlug die veraltete Bestätigung fehl. | [Nutzungsregeln](../../tests/VertexBPMN.Tests/AiModels/AiModelUsagePolicyTests.cs), [Zielwechsel](../../tests/VertexBPMN.Tests/AiModels/AiModelUsagePolicyTests.Targets.cs), lokal getestet |

Die [Zielprüfung](../../src/VertexBPMN.Infrastructure/AiModels/AiModelEndpointValidator.cs) und ihr [HTTP-Transport](../../src/VertexBPMN.Infrastructure/AiModels/AiModelEndpointValidator.Transport.cs) verwenden die [gemeinsame IP-Klassifizierung](../../src/VertexBPMN.Infrastructure/Networking/RemoteEndpointAddress.cs). Diese gilt auch für die vorhandene Git-Zielprüfung. Der Betreiber gibt private Hosts über `AiModels:AllowedHosts` frei. Die [Nutzungsprüfung](../../src/VertexBPMN.Infrastructure/AiModels/AiModelUsagePolicy.cs) liest den aktuellen Mandantenschalter und die Bindung für jeden Modellaufruf. Die [Verwaltungsoperationen](../../src/VertexBPMN.Infrastructure/AiModels/AiModelUsagePolicy.Configuration.cs) binden eine Einwilligung an das konkrete Modellziel. Für einen Wechsel der Verbindungsart muss der Administrator vorhandene Zuordnungen zunächst lösen.

Zum Arbeitspaket gehören außerdem die Datentypen für Feature, Ziel und fachliche Fehler im [Modul AiModels](../../src/VertexBPMN.Infrastructure/AiModels), die [DI-Registrierung](../../src/VertexBPMN.Engine/EngineModule.cs) und die Präzisierung in ADR 004. Der Release-Build endete mit 0 Warnungen und 0 Fehlern. Die gezielte Prüfung bestand 85 neue Fälle. Mit den betroffenen Git-Netzwerktests bestanden 135 von 135 Fällen. Die Cobertura-Auswertung meldete je ausgewiesener Klasse beziehungsweise Teilklasse zwischen 90,9 % und 100 % instrumentierte Zeilenabdeckung. Das unabhängige Review mit GPT-6 Astra (`gpt-6-astra`, `medium`) akzeptierte den Endstand einschließlich der zusätzlichen Transportfehlerfälle.

```powershell
dotnet test tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore `
  --filter-class VertexBPMN.Tests.Modeling.AiModelEndpointValidatorTests VertexBPMN.Tests.Modeling.AiModelEndpointTransportTests VertexBPMN.Tests.AiModels.AiModelUsagePolicyTests
```

Zur Abdeckungsmessung enthielt derselbe Klassenfilter zusätzlich `VertexBPMN.Tests.Unit.Application.GitHttpsNetworkBoundaryTests` und `VertexBPMN.Tests.Unit.Infrastructure.SourceControlNetworkTests` sowie die Coverage-Optionen aus M1. Als Nächstes folgen die Modelladapter und die Integration der Ziel- und Einwilligungsprüfung in den Modellierungsaufruf.

Die schnelle CI-Suite auf dem endgültigen Stand bestand 3.175 von 3.183 Fällen, bei 0 Fehlern und denselben 8 Überspringungen wie in M0. Laufzeit 4 min 38 s. Der erste Zwischenlauf wurde für vier zusätzliche Transporttests beendet. Die Formatprüfung aller neuen C#-Dateien und der abschließende Diff-Check ergaben Exit 0.

## M3 · Modellprotokolle und Auswahl beim Aufruf

Der [Providerclient](../../src/VertexBPMN.Infrastructure/AiModels/AiModelProviderClient.cs) begrenzt Laufzeit und Antwortgröße. Die [Protokollimplementierung](../../src/VertexBPMN.Infrastructure/AiModels/AiModelProviderClient.Protocol.cs) verarbeitet Ollama, OpenAI Chat Completions und Anthropic Messages. Der alte Ollama-Client und der neue Adapter teilen die [Ollama-Serialisierung](../../src/VertexBPMN.Application/Modeling/OllamaChatProtocol.cs). Providerfehler liefern eine feste Fehlerklasse und bei einem Rate Limit gegebenenfalls die Wartezeit des Anbieters.

Die beiden Modellierungscontroller setzen den authentifizierten Mandanten und das angefragte Feature mithilfe eines [MVC-Filters](../../src/VertexBPMN.Api/Controllers/ModelingLlmFeatureAttribute.cs). Der [Decorator](../../src/VertexBPMN.Engine/Modeling/RegistryModelingLlmClient.cs) liest die aktuelle Zuordnung auch vor einer Reparatur. Ein während der Reparatur gewechseltes Ziel darf den bisherigen Entwurf nicht erhalten. [Scope und Zielbindung](../../src/VertexBPMN.Engine/Modeling/ModelingLlmScope.cs)

| ID | Soll | Gemessen | Beleg und Status |
|---|---|---|---|
| M3-1 | Je Protokoll mindestens 8 Fälle | Alle 24 geforderten Kombinationen bestanden. Getestet wurden Erfolg, 401, 429 mit Wartezeit, 503, Timeout, beschädigte Hülle, Größenlimit und ungültiger JSON-Inhalt. Weitere Fälle prüfen unter anderem abgeschnittene Antworten und Werkzeugaufrufe. | [Protokolltests](../../tests/VertexBPMN.Tests/Modeling/AiModelProviderClientTests.Protocol.cs), [Fehlerfälle](../../tests/VertexBPMN.Tests/Modeling/AiModelProviderClientTests.Failures.cs), [Antwortvarianten](../../tests/VertexBPMN.Tests/Modeling/AiModelProviderClientTests.Responses.cs), lokal getestet |
| M3-2 | Samplingparameter weglassen, optionales Reasoning-Feld erhalten | 3 von 3 GPT-6.2-Fällen bestanden. Bei leerem Wert fehlte das Feld. Konfigurierte Werte `medium` und `high` blieben erhalten. | `Gpt62OmitsUnsupportedSamplingParametersAndSendsOnlyConfiguredEffortAsync`, lokal getestet |
| M3-3 | Mindestens 5 Fehlerpfade ohne Klartextschlüssel | 7 von 7 Fehlerpfaden mit 0 Vorkommen der Schlüssel- und Prompt-Prüfwerte in Diagnostik und erfassten Logs. Die Produktionsfactory las bei zwei aufeinanderfolgenden Aufrufen den jeweils aktuellen Schlüssel. Drei fremde oder ungeeignete Credential-Metadaten führten zu 0 Schlüsselauflösungen und 0 HTTP-Aufrufen. | [Redaction-Tests](../../tests/VertexBPMN.Tests/Modeling/AiModelProviderClientTests.Redaction.cs), lokal getestet |
| M3-4 | Mindestens 10 Fälle zur Modellauswahl | 19 von 19 bestanden. Darunter 6 bytegleiche Legacy-Anfragen, getrennte Mandanten, wirksamer Widerruf, gesperrter Zielwechsel während der Reparatur und echte MVC-Aufrufe für Entwurf und Änderung. | [Routingtests](../../tests/VertexBPMN.Tests/Modeling/RegistryModelingClientTests.cs), [HTTP-Routen](../../tests/VertexBPMN.Tests/Modeling/RegistryModelingRouteTests.cs), lokal getestet |
| M3-5 | Bestehende Modellierungstests unverändert und grün | 0 bestehende Testdateien geändert. Der CI-Befehl aus M0 meldete 3.281 bestanden, 0 fehlgeschlagen und 8 übersprungen in 4 min 31 s. Gegenüber M2 kamen 106 bestandene Tests hinzu. | Release-Suite gemäß CI-Workflow, lokal getestet |

Der gezielte Lauf bestand 118 von 118 Fällen in 21,6 Sekunden. Cobertura erfasste zwischen 98,0 % und 100 % der instrumentierten Zeilen je neuer Implementierungsdatei. Der Release-Build meldete 0 Warnungen und 0 Fehler. Die Formatprüfung der neuen C#-Dateien bestand. Das unabhängige Review mit GPT-6 Astra (`gpt-6-astra`, `medium`) akzeptierte die Implementierung und im Nachreview die ergänzten MVC-, Antwort- und Timeoutfälle. Für die Protokollprüfung kamen ausschließlich simulierte Modellanbieter und synthetische Zugangsdaten zum Einsatz.

```powershell
dotnet test tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore `
  --filter-class VertexBPMN.Tests.Modeling.AiModelProviderClientTests VertexBPMN.Tests.Modeling.RegistryModelingClientTests VertexBPMN.Tests.Modeling.RegistryModelingRouteTests VertexBPMN.Tests.Modeling.OllamaGoldenRequestTests VertexBPMN.Tests.Modeling.OllamaModelingClientTests `
  --coverage --coverage-output-format cobertura --coverage-output <temporäre XML-Datei>
```

## M4 · Verwaltungs-API

Der [Controller](../../src/VertexBPMN.Api/Controllers/AiModelsController.cs) stellt 13 Operationen an acht Pfaden bereit. Die [Zugangsprüfung](../../src/VertexBPMN.Api/Controllers/AiModelAccessAttribute.cs) verwendet die authentifizierte Mandantenkennung, auch für Administratoren. Die Anfrage- und Antworttypen liegen im [SDK](../../src/VertexBPMN.Sdk/AiModels). Die [Verbindungsverwaltung](../../src/VertexBPMN.Api/AiModels/AiModelConnectionService.cs) verlangt beim Wechsel der Cloud-Basisadresse einschließlich Pfad einen neuen Schlüssel und legt dafür eine eigene Credential-ID an. Eine laufende Anfrage an das alte Ziel kann diesen Ersatzschlüssel nicht auflösen.

Die [Zuordnungen](../../src/VertexBPMN.Api/AiModels/AiModelAssignments.cs) liefern die für eine Einwilligung benötigten Datenklassen und den Sperrstatus. Der [Verbindungstest](../../src/VertexBPMN.Api/AiModels/AiModelProbe.cs) reserviert vor dem Netzwerkaufruf einen Platz im gleitenden Minutenkontingent. Der [Mutationsdienst](../../src/VertexBPMN.Api/AiModels/AiModelMutation.cs) speichert die fachliche Änderung und ihren Auditauftrag gemeinsam in der BPMN-Datenbank. Die [Audit-Zustellung](../../src/VertexBPMN.Infrastructure/AiModels/AiModelAuditDelivery.cs) übernimmt den Auftrag mit stabiler Ereigniskennung in das zentrale Audit. Eine eigene [Migration](../../src/VertexBPMN.Infrastructure/Persistence/Migrations/Bpmn/20261203123000_AiModelRegistryAuditOutbox.cs) ergänzt dafür die ausstehenden Auditaufträge. Die bisherige Credential-Verwaltung aktualisiert beim Wechsel des Modellschlüssels ebenfalls Verbindungsversion und Teststatus.

| ID | Soll | Gemessen | Beleg und Status |
|---|---|---|---|
| M4-1 | Ergänzende REST-Verträge, Erfolg und Fehler je Endpunkt | 13 von 13 Operationen jeweils erfolgreich als Administrator und mit verweigertem Zugriff geprüft. 8 zusätzliche Pfade und 8 zusätzliche Schemata. Alle 239 bisherigen Pfade und 247 bisherigen Schemata sind strukturell identisch. | [API-Tests](../../tests/VertexBPMN.Tests/AiModels/AiModelApiTests.cs), [Snapshot](../../src/VertexBPMN.Api/Contracts/openapi.json), lokal getestet |
| M4-2 | 3 Rollen × alle Endpunkte | 39 von 39 Kombinationen lieferten den erwarteten Status. | `EnforcesRolesForEveryRegistryOperationAsync`, lokal getestet |
| M4-3 | Mindestens 8 Mandanten- und Flagprüfungen | 13 Aufrufe ohne Mandantenkennung und 13 mit fremder Mandantenangabe ergaben 403. Bei deaktiviertem Flag ergaben alle 13 Aufrufe 503. Acht Zugriffe auf fremde Zielobjekte ergaben 0 Erfolge. | `AllEndpointsRespectDisabledFlagAndTenantIdentityAsync`, `OnlyTheOwningTenantCanReadChangeUseOrDeleteAConnectionAsync`, lokal getestet |
| M4-4 | 0 Schlüssel in Antworten, Audit und Logs | Zwei unterschiedliche Prüfwerte für Anlage und Rotation blieben in allen erfassten Antworten, Logs und Auditdaten verborgen. Detail und Liste gaben nach der Rotation über die separate Credential-API den neuen Zeitpunkt aus. Eine reine Metadatenänderung erhielt den Zeitpunkt und das Testergebnis. | [Redaction](../../tests/VertexBPMN.Tests/AiModels/AiModelApiTests.Audit.cs), [externe Rotation](../../tests/VertexBPMN.Tests/AiModels/AiModelApiTests.ExternalRotation.cs), lokal getestet |
| M4-5 | Fehlerklassen, Zeitlimit und gleitendes Kontingent | Alle sieben simulierten Anbieterergebnisse einschließlich Erfolg, Authentifizierung, Netzwerkfehler, Timeout, unbekanntem Modell, Rate Limit und Serverfehler wurden erkannt. Der elfte Test erhielt 429. Von zwölf konkurrierenden Tests wurden genau zehn zugelassen. Ein weiterer Mandant konnte weiterhin testen. Die Zeitgrenze wurde auf einen Tick geprüft. | [Proben](../../tests/VertexBPMN.Tests/AiModels/AiModelApiTests.Probes.cs), [Quotentests](../../tests/VertexBPMN.Tests/AiModels/AiModelApiTests.Quota.cs), lokal getestet |
| M4-6 | Genau ein fachlicher Eintrag pro Änderung | Elf erfolgreiche Änderungen erzeugten genau elf Registry-Ereignisse mit dem erwarteten Administrator. Die Cloud-Zuordnung einschließlich Einwilligung erzeugte ein gemeinsames Ereignis. Auch nach zentralem Ausfall und Wiederaufnahme erschien jeder Auditauftrag einmal. Die vorhandenen technischen HTTP- und Credential-Auditereignisse wurden zusätzlich auf Schlüssel und Probeinhalt geprüft. | [Audit-Lebenszyklus](../../tests/VertexBPMN.Tests/AiModels/AiModelApiTests.Audit.cs), [Wiederaufnahme](../../tests/VertexBPMN.Tests/AiModels/AiModelAuditRecoveryTests.cs), lokal getestet |
| M4-7 | Mindestens vier Löschfälle | Gebundene Verbindung und veraltete Löschversion abgewiesen. Eigenes Credential beim Löschen entfernt. Fremdes Credential im selben Mandanten und Credential eines anderen Mandanten erhalten. | [Löschtests](../../tests/VertexBPMN.Tests/AiModels/AiModelApiTests.Deletion.cs), [Lebenszyklus](../../tests/VertexBPMN.Tests/AiModels/AiModelApiTests.Audit.cs), lokal getestet |

Der Snapshot entspricht dem vollständigen, auf dem Testserver erzeugten Swagger-Dokument. Die Gruppierungsmetadaten führen zusätzlich die neue Gruppe `AiModels` und die bereits vorhandene Controllergruppe `ModelingChanges`. Die Reihenfolge von zwei bestehenden Gruppen folgt der laufenden API. Die [Migrationstests](../../tests/VertexBPMN.Tests/AiModels/AiModelAuditMigrationTests.cs) bestätigen den Audit-Upgrade und -Rollback auf SQLite sowie die SQL-Erzeugung für PostgreSQL und SQL Server.

Der gezielte Testlauf bestand 87 von 87 Fällen in 25,9 Sekunden. Die gemessene Zeilenabdeckung der neuen handgeschriebenen Produktdateien lag zwischen 88,0 % und 100 %. Der Fehlerpfad des Audit-Workers wurde mit einer vorübergehend unerreichbaren Outbox und anschließender Beendigung während der Wartezeit geprüft. Das unabhängige Review mit GPT-6 Astra (`gpt-6-astra`, `medium`) akzeptierte nach der Korrektur des externen Schlüsselwechsels die Implementierung und den OpenAPI-Abgleich. Der Release-Build und die Formatprüfung der neuen C#-Dateien bestanden.

```powershell
dotnet test tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore `
  --filter-class VertexBPMN.Tests.AiModels.AiModelApiTests VertexBPMN.Tests.AiModels.AiModelAuditRecoveryTests VertexBPMN.Tests.AiModels.AiModelAuditMigrationTests `
  --coverage --coverage-output-format cobertura --coverage-output <temporäre XML-Datei>
```

Für den Snapshot war `VERTEXBPMN_TEST_OPENAPI_EXPORT` auf eine temporäre Datei gesetzt. Der vollständige JSON-Vergleich dieser Datei mit dem eingecheckten Dokument ergab Gleichheit.

Die schnelle CI-Suite auf dem endgültigen Stand meldete 3.368 bestanden, 0 fehlgeschlagen und 8 übersprungen in 4 min 58 s. Gegenüber M3 kamen 87 bestandene Tests hinzu. Der Vergleich mit M0 bestätigte 38 unveränderte Studio-Routen, dieselbe Navigation und 0 Änderungen an bestehenden Tests, Modellierungsport, Entwurfsgenerator, Änderungsdienst und Paketabhängigkeiten. Als Nächstes folgen die typisierten SDK-Aufrufe.

## M5 · Client-SDK

| ID | Soll | Gemessen | Beleg und Status |
|---|---|---|---|
| M5-1 | Ein Integrationstest je neuer Methode, bestehende Signaturen erhalten | Alle 13 SDK-Methoden gegen die echte Verwaltungs-API mit JWT und temporärer SQLite-Datenbank geprüft. 16 Erfolgsfälle und 9 zusätzliche Fehler-, Abbruch- und Kodierungsfälle bestanden. Die neue partielle Klasse ergänzt das bestehende SDK. | [SDK](../../src/VertexBPMN.Sdk/VertexBpmnClient.AiModels.cs), [Integrationstests](../../tests/VertexBPMN.Tests/AiModels/AiModelSdkTests.cs), [Fehlerfälle](../../tests/VertexBPMN.Tests/AiModels/AiModelSdkTests.Errors.cs), lokal getestet |

Der gezielte Lauf mit `--filter-class VertexBPMN.Tests.AiModels.AiModelSdkTests --coverage --coverage-output-format cobertura` bestand 25 von 25 Tests in 16,9 Sekunden. Cobertura erfasste 32 von 32 ausführbaren SDK-Zeilen. Der Release-Build der Solution und die Formatprüfung bestanden. Die schnelle Suite bestand 3.393 Tests bei 0 Fehlern und den 8 Überspringungen der Basislinie in 4 min 55 s. Das unabhängige Review mit GPT-6 Astra (`gpt-6-astra`, `medium`) akzeptierte den Stand ohne Befunde. Als Nächstes folgt die Bedienung auf der Konfigurationsseite im Studio.

## M6 · Modellverwaltung im Studio

Die [Konfigurationsseite](../../src/VertexBPMN.Studio/Components/Pages/Configuration.razor) bindet das [Registry-Panel](../../src/VertexBPMN.Studio/Components/Shared/AiModelRegistryPanel.razor) für Administratoren und Prozessmanager ein. Die API bestimmt den Mandanten aus der Anmeldung. Die [Bedienlogik](../../src/VertexBPMN.Studio/Components/Shared/AiModelRegistryPanel.razor.cs) übernimmt eine Auswahl erst auf ausdrückliche Bestätigung. Für Cloud-Ziele bindet sie die Einwilligung an die angezeigte Zielversion. Der [Verbindungseditor](../../src/VertexBPMN.Studio/Components/Shared/AiModelConnectionEditor.razor) verwendet die maskierte Eingabe für Anlage und Schlüsselersatz. [Editorlogik und Vorlagen](../../src/VertexBPMN.Studio/Components/Shared/AiModelConnectionEditor.razor.cs)

Das lokale Prüfprofil unterstützt zusätzlich die Rolle Prozessmanager. Die neuen [Browserfälle](../../tests/VertexBPMN.Studio.UiTests/AiModelRegistryStudioTests.cs) verwenden die echte API, Studio, Chromium, eine temporäre SQLite-Datenbank und einen Ollama-Testserver. Für genau einen Cloud-Verbindungstest liefert der [Testproxy](../../tests/VertexBPMN.Studio.UiTests/AiModelRegistryStudioFixture.Proxy.cs) die API-Fehlerklasse für abgewiesene Zugangsdaten. Die Umsetzung der Anbieterantwort HTTP 401 in diese Fehlerklasse wurde separat in M3 und M4 geprüft. Die [Fixture](../../tests/VertexBPMN.Studio.UiTests/AiModelRegistryStudioFixture.cs) erfasst nur die angefragten Modellkennungen. Die [Browserkontexte](../../tests/VertexBPMN.Studio.UiTests/LocalStudioE2ETestHost.AiModels.cs) erstellen für die Schlüsseltests weder Screenshots noch Traces.

| ID | Soll | Gemessen | Beleg und Status |
|---|---|---|---|
| M6-1 | Geschützter Bereich, bestehende Seite bei ausgeschaltetem Flag | 4 Zeilen eingefügt, 0 vorhandene Zeilen geändert oder entfernt. Bei ausgeschaltetem Flag und für ReadOnly jeweils 0 Registry-Elemente. Seitenüberschrift, Hinweis und Engine-Fähigkeiten blieben sichtbar. In der Basislinie hatte die Seite 0 eigene Test-IDs. | [Zugriffstests](../../tests/VertexBPMN.Studio.UiTests/AiModelRegistryStudioTests.Access.cs), lokal im Browser getestet |
| M6-2 | 6 Vorlagen und alle Bedienaktionen per Tastatur | 6 von 6 Vorlagen gewählt. Hinzufügen, Bearbeiten, Testen, Schlüssel ersetzen, Deaktivieren, Aktivieren und Entfernen per Tastatur erfolgreich. Der lokale Teststatus mit Zeitstempel blieb nach Neuladen sichtbar. | [Vorlagen](../../tests/VertexBPMN.Studio.UiTests/AiModelRegistryStudioTests.Templates.cs), [Verbindungen](../../tests/VertexBPMN.Studio.UiTests/AiModelRegistryStudioTests.Connections.cs), lokal im Browser getestet |
| M6-3 | Cloud-Zuordnung mit ausdrücklicher Einwilligung | Navigation in der Auswahlliste und Neuladen speicherten keine Auswahl. Abbrechen erhielt die bisherige lokale Zuordnung. Bestätigen, Widerrufen und erneutes Einwilligen änderten den gespeicherten Zustand. Für Entwurf und Änderung wurden jeweils beide erwarteten Datenklassen geprüft. | [Zuordnungstests](../../tests/VertexBPMN.Studio.UiTests/AiModelRegistryStudioTests.Bindings.cs), lokal im Browser getestet |
| M6-4 | Alle Cloud-Zuordnungen sichtbar gesperrt | 3 von 3 zugeordneten Features zeigten nach Aktivieren des lokalen Modus „Gesperrt“. Alle zugehörigen Cloud-Auswahloptionen und der Cloud-Test waren deaktiviert. | `LocalOnlyVisiblyLocksEveryCloudAssignmentAndDisablesCloudProbes`, lokal im Browser getestet |
| M6-5 | Maskierung, Bereinigung und keine gespeicherten Schlüssel im DOM | Maskierte Eingabe bei Anlage und Rotation. Der Testproxy verglich den tatsächlich gesendeten Schlüssel per Digest. Beide eingegebenen Werte kamen bereinigt an. 0 Canary-Vorkommen im untersuchten HTML und in den aktuellen Formularwerten nach Speichern und Wiederöffnen. Auch fehlgeschlagene Eingaben leerten das Feld. | [Schlüsseltests](../../tests/VertexBPMN.Studio.UiTests/AiModelRegistryStudioTests.Connections.cs), [Formularfehler](../../tests/VertexBPMN.Studio.UiTests/AiModelRegistryStudioTests.Validation.cs), lokal im Browser getestet |
| M6-6 | ProcessManager liest ohne Änderungsaktionen | Gespeicherte Verbindung sichtbar, 0 Aktionsschaltflächen, 3 deaktivierte Auswahllisten und 1 deaktivierter Mandantenschalter. | `ProcessManagerCanReadConnectionsAndBindingsWithoutWriteControls`, lokal im Browser getestet |
| M6-7 | Mindestens 10 Playwright-Szenarien, vollständiger Entwurfsablauf | 18 von 18 bestanden in 2 min 07 s, 0 Fehler und 0 übersprungen. Registrierung, erfolgreicher Verbindungstest, bestätigte Zuordnung, Neuladen und Generierung liefen in einem Szenario. Das beim Anbieter erfasste zugeordnete Modell erzeugte fünf sichtbare BPMN-Knoten. Zwei parallele Sitzungen prüften die Wiederherstellung nach Versionskonflikt. | `AssignedModelGeneratesFiveVisibleBpmnNodesInStudio`, `ReopeningAfterAConcurrentEditLoadsTheCurrentVersionWithoutReloadingThePageAsync`, lokal im Browser getestet |
| M6-8 | Deutsche Bedienoberfläche | Im Review 0 englische Standardmeldungen im neuen Bereich. Die Browserfälle prüfen deutsche Aktionsnamen, Status, Eingabefehler, Sperrhinweise und Datenklassen. Produktnamen, Modellkennungen und Protokollparameter behalten ihre Schreibweise. | Vorlagen-, Verbindungs- und Validierungstests sowie unabhängiges Review, lokal geprüft |

Der erste vollständige Browserlauf deckte eine vorzeitige Cloud-Auswahl beim Navigieren per Pfeiltaste auf. Die Auswahl ist jetzt ein lokaler Formularwert, bis der Administrator „Zuordnung übernehmen“ betätigt. Eine Aktualisierung innerhalb der Seite erhält eine vorgemerkte Auswahl, wenn Bindungsversion und Zulässigkeit des Ziels weiterhin passen. Ein Neuladen der Seite verwirft vorgemerkte Eingaben. Das unabhängige Review mit GPT-6 Astra (`gpt-6-astra`, `medium`) identifizierte außerdem den fehlenden Aktualisierungspfad nach Versionskonflikt. Im Nachreview wurden beide Korrekturen akzeptiert.

Der Solution-Build gemäß M0 endete mit 0 Warnungen und 0 Fehlern in 4 min 32 s. Die Formatprüfung aller neuen C#-Dateien bestand. Der installierte Coverage-Collector erfasste die Studio-Prozesse des Browserlaufs. In den Razor-Dateien wurden 11 von 11 und 54 von 54 ausführbaren Zeilen erreicht, im Editor-Code 119 von 132 (90,2 %) und im Panel-Code 127 von 143 (88,8 %).

```powershell
$env:VERTEXBPMN_AI_MODELS_BROWSER = '1'
dotnet test tests/VertexBPMN.Studio.UiTests/VertexBPMN.Studio.UiTests.csproj -c Release --no-build --no-restore --filter-class VertexBPMN.Studio.UiTests.AiModelRegistryStudioTests
```

Der vollständige Messlauf umschloss diesen Testbefehl mit `Microsoft.CodeCoverage.Console.exe collect -s <XML-Einstellungen> -o <temporäre XML-Datei> -f cobertura`. Als Modul war `VertexBPMN.Studio.dll` ausgewählt, einschließlich der gestarteten Unterprozesse. Der gezielte erste Chromium-Lauf verwendete zusätzlich den Methodenfilter für den Entwurfsablauf.

Die schnelle CI-Suite meldete 3.393 bestanden, 0 fehlgeschlagen und dieselben 8 Überspringungen wie die Basislinie in 5 min 21 s. Der Vergleich mit M0 bestätigte 38 unveränderte Studio-Routen, dieselbe Navigation und 0 Änderungen an bestehenden Tests, Modellierungsport, Entwurfsgenerator und Paketabhängigkeiten. Als Nächstes folgen das Betriebsrunbook und die separat aufrufbare Live-Abnahme.

## M7 · Betriebsanleitung und Abnahme

| ID | Soll | Gemessen | Beleg und Status |
|---|---|---|---|
| M7-1 | Betreiberanleitung mit allen Konfigurationsschlüsseln | 6 Studio-Vorlagen, 3 Protokolle, 2 Feature-Flags, die Hostfreigabe und 10 Einstellungen des Modellierungsprofils dokumentiert. Alle 11 lokalen Verweise des Runbooks sind auflösbar. | [Runbook](../runbooks/ai-models.md), lokal geprüft |
| M7-2 | README, additiver OpenAPI-Snapshot, Statusbericht | README verweist auf die Bedienanleitung. Snapshot gegenüber der Basislinie mit 820 zusätzlichen und 0 entfernten Textzeilen. Alle bisherigen 239 Pfade, 285 Operationen, 247 Schemas und die Reihenfolge der 65 bisherigen Swagger-Gruppen blieben erhalten. Der neue Snapshot stimmt vollständig mit dem neu erzeugten Swagger-Dokument überein. | [README](../../README.md), [Snapshot](../../src/VertexBPMN.Api/Contracts/openapi.json), [Dokumentfilter](../../src/VertexBPMN.Api/OpenApiDescriptionDocumentFilter.cs), [Regressionstest](../../tests/VertexBPMN.Tests/AiModels/AiModelApiTests.OpenApiTags.cs), lokal getestet |
| M7-3 | Optionale getrennte Live-Abnahme für Ollama, OpenAI und Anthropic | 3 explizit auswählbare Anbieterfälle außerhalb der schnellen Suite. Gegen reale Modelle wurden 0 von 3 ausgeführt, da für diesen Auftrag keine Live-Zugänge oder Modellkennungen bereitgestellt wurden. | [Live-Test](../../tests/VertexBPMN.Tests/AiModels/AiModelLiveTests.cs), [CI-Filter](../../.github/workflows/ci.yml), extern nicht abgenommen |

Die abschließende Prüfung behält auch die ursprüngliche Reihenfolge der veröffentlichten Swagger-Gruppen bei. Damit entfallen die in M4 beschriebenen Verschiebungen. Gegenüber M0 umfasst der Vertrag jetzt 247 Pfade, 298 Operationen, 255 Schemas und 67 Gruppen. Der Regressionstest und der erneute Swagger-Export liefen mit beiden Ollama-Referenztests durch. Ergebnis 4 von 4 bestanden in 17,6 s. Der vorhandene Dokumentfilter erreichte 17 von 18 instrumentierten Zeilen (94,4 %).

Für die Funktionsprüfung des optionalen Testwegs verwendete der Testhost flüchtige SQLite-Datenbanken und einen eigens gestarteten Ollama-Stub auf Loopback. Der Stub erhielt eine Probe und eine Entwurfsanfrage. Das Modell `registry-harness-fixture` lieferte fünf geparste Prozessknoten. Gemessen wurden 332 ms für die Registrierung, 101 ms für die Test-API einschließlich 27 ms für den Anbieter, 88 ms für die Zuordnung und 285 ms für den Entwurf. Die beiden nicht ausgewählten Cloud-Fälle wurden in diesem separaten Lauf übersprungen. Diese Latenzen beschreiben ausschließlich den lokalen Testaufbau.

```powershell
dotnet test --project tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore --filter-trait Category=AiModelsLive --show-live-output on --output Detailed
```

Der dokumentierte Befehl wurde mit `VERTEXBPMN_AI_MODELS_LIVE_PROVIDER=ollama`, der oben genannten Testmodellkennung und dem temporären Loopback-Port ausgeführt. Die Detailausgabe enthielt den Messdatensatz. Die schnelle Suite verwendet den Befehl der [CI-Konfiguration](../../.github/workflows/ci.yml). Ihre einzige neue Ausnahme ist die eigene Kategorie der drei optionalen Live-Fälle.

### Abschließender Vergleich zur Basislinie

| Merkmal | Ergebnis |
|---|---|
| Altverhalten | Beide originalen HTTP-Goldens seit M0 bytegleich. Die sechs Kombinationen aus den zwei Completion-Methoden und fehlendem Kontext, ausgeschaltetem Flag oder fehlender Zuordnung vergleichen auch die über den Decorator gesendeten Anfragen. |
| Modellierung und Oberfläche | Modellierungsport, Entwurfsgenerator und Änderungsdienst unverändert. 38 von 38 Routen und 31 von 31 Navigationseinträgen erhalten. Auf der Konfigurationsseite vier eingefügte Zeilen, null Löschungen. Bei ausgeschaltetem Flag blieb der Bereich im Browser verborgen. |
| Tests, SDK und Abhängigkeiten | Alle 918 bereits in der Basislinie vorhandenen Dateien unter `tests/` erhalten. Alle 47 bisherigen SDK-Dateien unverändert. Ergänzt wurden 13 öffentliche SDK-Methoden und 8 DTOs. 0 neue NuGet-Abhängigkeiten. |
| Zeilenabdeckung | Die neuen handgeschriebenen Produktimplementierungen erreichten in den jeweiligen Messläufen mindestens 88,0 %. Im abschließenden Chromium-Lauf erreichte der Studio-Editor 90,2 % und das Registry-Panel 88,8 % ihrer C#-Zeilen. Beide Razor-Dateien erreichten 100 % ihrer instrumentierten Zeilen. |
| Schlüssel und Nutzdaten | 0 Canary-Vorkommen in den untersuchten HTTP-Antworten, Fehlermeldungen, Logs und Auditdaten. Der Browser bestätigte 0 Vorkommen gespeicherter Schlüssel im HTML und in den Formularwerten. Die Modellaufrufe und Fehlerfälle nutzten synthetische Eingaben. |
| Migrationen und externe Abnahme | Die erste Migration wurde auf Wegwerf-SQLite und separat auf PostgreSQL 17.11 hoch- und zurückmigriert. Die Audit-Outbox-Migration lief auf Wegwerf-SQLite. SQL für PostgreSQL und SQL Server wurde auch für die Audit-Outbox erzeugt. SQL Server war kein Laufzeittest. Anwendungen auf Betriebsdatenbanken und eine Live-Abnahme bei realen Modellanbietern fanden nicht statt. |

Der abschließende Release-Build der Solution endete mit 0 Warnungen und 0 Fehlern in 1 min 29 s. Die schnelle Suite bestand auf diesem Stand 3.394 von 3.402 Fällen in 4 min 37 s. Es gab 0 Fehler und 8 Überspringungen. Gegenüber den 3.066 bestandenen Tests der freigegebenen Basislinie sind das 328 zusätzliche Erfolge und 0 zusätzliche Überspringungen. Der während der Suite erzeugte Swagger-Export entsprach ebenfalls dem vollständigen Snapshot. Die Formatprüfung aller drei in M7 bearbeiteten C#-Dateien und der abschließende Git-Diff-Check bestanden. Das unabhängige Abschlussreview mit GPT-6 Astra (`gpt-6-astra`, `medium`) akzeptierte das Paket. Zu allen 35 Pflichtkriterien liegt ein Ergebnis vor. Von den drei optionalen Live-Anbieterläufen bleibt jeder separat offen.
