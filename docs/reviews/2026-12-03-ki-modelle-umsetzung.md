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
