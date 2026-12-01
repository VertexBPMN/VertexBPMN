# KI-Prozessmodellierung – Entwürfe und Freigabe

## Änderungen

Die drei neuen Entitäten für Entwurf, Audit-Ausgang und Generierungskontingent liegen in `src/VertexBPMN.Domain/Entities`. Der `BpmnDbContext` konfiguriert sie über `ProcessModelDraftMapping`. Die Migration `20261130190235_ProcessModelDrafts` enthält die Tabellen, Indizes und das anfänglich deaktivierte Flag.

`ProcessModelDraftService` verwaltet Entwurfszustände und Revisionen. Er prüft für jede Operation Identität, Mandant, Rolle und Flag. Das bestehende `RepositoryService.DeployAsync` und der Zustandswechsel verwenden dieselbe Datenbanktransaktion. Das Definitionsrepository schreibt bei Speicherfehlern keine Prozessschlüssel und Datenbankfehlermeldungen mehr auf die Konsole.

`DraftAuditDelivery` speichert den Audit-Auftrag zusammen mit der Entwurfsänderung. Die Übermittlung in die getrennte Audit-Datenbank verwendet `IAuditLogService`. Nach einem Neustart übernimmt `ModelingAuditWorker` offene Einträge. Eine stabile Korrelations-ID erlaubt die Wiederholung nach einem bereits bestätigten Audit-Commit. `GenerationQuotaStore` zählt Reservierungen der letzten Stunde pro Mandant, auch bei mehreren Benutzern.

## Nachweise

| ID | Zielwert | Lokaler Nachweis |
| --- | --- | --- |
| D-1 | Deployment ausschließlich nach expliziter Freigabe am aktuellen Stand | `HumanApprovalIsRevisionBoundAndDeploymentIsIdempotent` prüft die Zustandsübergänge und genau eine Definition nach einem wiederholten Deployment. `UnboundTaskCanBeSavedButCannotBeApprovedOrDeployed` prüft die Diagnose `MODEL-SERVICE-UNBOUND` am Element `review`. |
| D-2 | 6 mandantenübergreifende Aktionen abgewiesen | `OtherTenantCannotActEvenAsAdmin` prüft Lesen, Validieren, Einreichen, Freigeben, Ablehnen und Deployment. |
| D-3 | 18 Kombinationen aus Rollen und Operationen | `EnforcesRoleMatrix` verwendet dieselben öffentlichen Dienstoperationen mit den drei JWT-Rollen. |
| D-4 | 1 Audit-Eintrag je Änderung, 0 Treffer für vertraulichen Testtext | Der Lebenszyklustest vergleicht Aktionen und Benutzer für vier Revisionen. `ReplaysPendingAuditAndDeduplicatesAfterCentralCommit` simuliert einen Ausfall vor und nach dem zentralen Commit. `InvalidModelRemainsInspectableAndErrorsAreRedacted` erfasst Logausgaben, Audit, Diagnosen und Fehlermeldung. |
| D-5 | Flag standardmäßig aus, spätere Zugänge berücksichtigen es | `FlagDefaultsOffAndQuotaUsesTheTenant` prüft die Sperre am Dienst. Die Transport- und Browserabnahmen gehören zu Phase 4 und 5. |
| D-6 | Anfrage 21 abgewiesen, anderer Mandant hat separates Kontingent | `FlagDefaultsOffAndQuotaUsesTheTenant` erzeugt 20 Entwürfe. `ReleasesQuotaAtTheRollingHourBoundary` prüft den Zeitpunkt, ab dem eine Reservierung wieder frei wird. |
| D-7 | Migrationsdatei entspricht dem EF-Modell | `MigrationMatchesModelAndProducesSqlWithoutApplyingIt` vergleicht den SQLite-Snapshot mit dem Modell und erzeugt das SQL. Für PostgreSQL und SQL Server erzeugt `GeneratesUpgradeAndRollbackSqlWithoutConnecting` die Skripte für beide Richtungen. |

Die Funktionstests verwenden zwei flüchtige SQLite-Datenbanken für Entwürfe und für das zentrale Audit. Das Schema entsteht mit `EnsureCreatedAsync`. SQL-Skripte für andere Provider werden ohne Serververbindung erzeugt. Eine externe Betriebsabnahme steht aus.

## Prüfläufe am 30. November 2026

| Prüfung | Gemessenes Ergebnis |
| --- | --- |
| `dotnet build VertexBPMN.sln -c Release --no-restore -p:SkipBpmnIoAssetBuild=true -m:1 --disable-build-servers` | 10,65 s, 0 Warnungen, 0 Fehler |
| `dotnet test --project tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore --filter-class VertexBPMN.Tests.Modeling.* --filter-not-trait Category=AiModelingLocalLlm` mit MTP-Coverage | 220 bestanden, 0 übersprungen, 0 fehlgeschlagen in 10,766 s. Darunter sind 38 neue Phase-3-Fälle. |
| Zeilenabdeckung der elf neuen ausführbaren Produktklassen laut Cobertura | 242 von 249 Zeilen (97,2 %). Niedrigster Einzelwert 12 von 14 Zeilen (85,7 %) in `DraftModelValidation`. |
| `dotnet test --project tests/VertexBPMN.EditorValidation.Tests/VertexBPMN.EditorValidation.Tests.csproj -c Release --no-build --no-restore` | 8 bestanden, 0 übersprungen, 0 fehlgeschlagen in 2,985 s. Separater CI-Test für die Editorvalidierung. |
| Check-only-Formatierung der neuen Modellierungsquellen und `git diff --check` | Beide mit Exitcode 0. Die Suche nach den beiden synthetischen Testmarkierungen in der Testausgabe ergab 0 Treffer. |
| Schnelle Suite mit der neuen Migration | Nach Freigabe für temporäre SQLite-Testdatenbanken lief der vollständige CI-Befehl in 5 min 18,935 s durch. 2.832 Tests bestanden, 8 übersprungen, 0 fehlgeschlagen. |

Das EF-Protokoll des Testlaufs enthält 87 Meldungen zum Anwenden von `20261130190235_ProcessModelDrafts`. Der vorherige CI-Lauf in Phase 2 hatte 2.794 bestandene und 8 übersprungene Tests. Der Zuwachs entspricht den 38 neuen Phase-3-Fällen. Die Zugangsprüfung des Feature-Flags an API, MCP und Studio folgt mit den jeweiligen Schnittstellen.

## Selbstprüfung

Bei konkurrierenden Kontingentbuchungen prüft `ConcurrentQuotaReservationsPreserveBothCommittedRequests` sowohl die gleichzeitige erste Buchung als auch die Änderung einer vorhandenen Revision. Zurückgegebene Entwürfe werden vom EF-Änderungstracker getrennt. `MutatingReturnedDraftCannotGrantApproval` prüft, dass ein Aufrufer den Freigabestatus dadurch nicht selbst setzen kann. SQL Server verwendet für die Mandantenkennung des Entwurfs und des Kontingents einen binären Vergleich. Eine Kennung mit umgebenden Leerzeichen wird am Diensteingang abgewiesen.

Die Prüfung nach `dotnet-clean-code-review` umfasste Abbruchsignale an Datenbank, Generator und Hintergrunddienst, die materialisierten Diagnoselisten, benannte Zustandsübergänge und die Lebensdauer der Audit-Scope. Die Validierung eines generierten Modells verwendet einen eigenen Parser und einen Simulator ohne Laufzeitlogger. Der Telemetriepfad der regulären Prozesssimulation bleibt separat.
