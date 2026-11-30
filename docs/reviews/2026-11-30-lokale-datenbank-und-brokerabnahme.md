# Q1 und Q2 · Lokale Datenbank- und Brokerabnahme

Die Abnahme verwendete die .NET-11-Release-Ausgaben der Solution auf Windows 11. Die Integrationstests liefen seriell gegen SQLite, SQL Server LocalDB 17.0.4025.3, PostgreSQL 17.11, RabbitMQ 4.4.1 und Apache Kafka 4.1.2. Die lokalen Dienste, Datenbanken, Topics und Benutzer dienten der Abnahme. Die Testdaten wurden synthetisch erzeugt.

## Wiederholte Verträge

| Gruppe | Bestanden | Fachlicher Nachweis |
| --- | ---: | --- |
| PostgreSQL/RabbitMQ P3 | 4/4 | Migration auf PostgreSQL, Publish/Consume auf RabbitMQ und Rückgabe einer unzustellbaren Pflichtnachricht |
| P4 Betriebsunterbrechung | 8/8 | API-Neustart mit offener Aufgabe/Timer, konkurrierende Publisher, produktiver Inbox-Consumer und stabile Nachrichtenschlüssel |
| P5 Wiederherstellung | 5/5 | Sicherung von Engine, Registry und Keyring, Wiederherstellung in frischer Datenbank, Weiterarbeit und Abbruch eines inkompatiblen Upgrades |
| P7 Konformität | 4/4 | Standards-Inventar, ausführbare Referenzprozesse und definierter Fehler bei fehlender Entscheidung |
| PostgreSQL External Tasks | 3/3 | Ein Lease-Gewinner, dauerhafter Abschluss und konkurrierende Starts auf frischem sowie aktualisiertem Schema |
| E11 Worker-Recovery | 1/1 | Echter OIDC-Worker, harter Worker-/API-Abbruch, Neustart von PostgreSQL vom selben Volume, abgelaufene Lease und genau ein fachlicher Effekt |
| Live-Prozessmigration | 7/7 | Fünf SQLite-Verträge sowie derselbe HTTP-Vertrag für Snapshot, Rollback und Fortsetzung auf PostgreSQL und SQL Server |
| LC09 Ereignisabonnements | 15/15 | Neun Vertragsklassen zu Eigentümer, Lesen, Version, Verwaltung, Aufbewahrung, Checkpoints, Reihenfolge, Idempotenz und Replikaten |
| LC10 Releaseaktivierung | 4/4 | Gleichzeitige Aktivierung, Wiederanlauf vor/nach Deployment und Bindung laufender Instanzen nach Rollback |
| Dependency Registry und OAuth2-Schemamigration | 8/8 | Vier Registry-Verträge für PostgreSQL und vier eigenständige Authentifizierungs-Migrationsverträge |
| Kafka-Outbox | 1/1 | Ein unabhängiger Consumer liest zwei Veröffentlichungen auf getrennten Offsets. Prozessschlüssel, stabiler Nachrichten-Header, Mandant und Nutzdaten stimmen überein. |

Der P5-Lauf erzeugte einen 142.188 Byte großen PostgreSQL-Dump, eine 12.288 Byte große Registry-Sicherung und eine Keyring-Datei. Die gemessene Zeit bis zur Betriebsbereitschaft nach dem Restore lag bei 4,4 s, davon 1,1 s für die Wiederherstellung und 3,3 s für den Anlauf. In der Zieldatenbank waren die Instanz, die offene Aufgabe und der Timer vorhanden. Die API verarbeitete die Aufgabe nach dem Restore.

Auf SQL Server bestanden beide Inbox-Verträge sowie die vier ergänzenden Migrationsprüfungen für Mandanten, Simulation, Process Mining und Entscheidungen. Ein Upgrade mit eingefrorenen Unicode-Formularen bestätigte die Hashes nach dem Schließen und Wiederöffnen der Datenbank. Die native SQL-Sicherung umfasste im abschließenden Lauf 10.314.240 Byte. Die älteste Teständerung lag höchstens 14,81 s vor der simulierten Unterbrechung. Die Wiederherstellung einschließlich Abschluss der offenen Aufgabe über die API dauerte 7,50 s. Ein weiterer Lauf unter höherer Systemlast dauerte 44,11 s. Der Test normalisiert auch einen mit Schrägstrichen angegebenen, vollständig qualifizierten Windows-Pfad für den SQL-Befehl `RESTORE … WITH MOVE`. [SQL-Server-Restore](../../tests/VertexBPMN.Tests/Acceptance/SqlServerRecoveryAcceptanceTests.cs) · [Historische Formular-Hashes](../../tests/VertexBPMN.Tests/Unit/Infrastructure/LegacyTaskFormHashMigrationTests.cs)

Die Live-Migrationsfälle auf PostgreSQL und SQL Server führen zuerst die EF-Migrationskette auf einer eigenen Datenbank aus. Ein Dry-Run erhält den Quellzustand. Die echte Migration erzeugt einen Snapshot und bindet die wartende Aufgabe an die Zieldefinition. Nach Rollback schließt die Instanz auf der Quelldefinition ab. Eine zweite Instanz setzt auf der migrierten Zieldefinition fort. [HTTP-Vertrag](../../tests/VertexBPMN.Tests/Acceptance/LiveProcessMigrationScenario.cs) · [Providerabnahme](../../tests/VertexBPMN.Tests/Acceptance/ProviderLiveProcessMigrationAcceptanceTests.cs)

## Voraussetzungen und Grenzen

Die PostgreSQL-/RabbitMQ-Gruppen verwenden `VERTEXBPMN_TEST_POSTGRES_ADMIN`, `VERTEXBPMN_TEST_RABBITMQ` und für die Wiederherstellung den lokalen Containerbefehl und -namen aus `VERTEXBPMN_TEST_WSLC` und `VERTEXBPMN_TEST_POSTGRES_CONTAINER`. LC09 verlangt zusätzlich eine eigens angelegte Datenbank über `LC09_TEST_CONNECTION` und den Testbroker über `LC09_TEST_RABBIT`. Die globale Aufbewahrungsprüfung läuft ausschließlich auf dieser Testdatenbank. Kafka benötigt einen eigenen erreichbaren Broker über `VERTEXBPMN_TEST_KAFKA` sowie Rechte zum Anlegen und Entfernen eines Testtopics. [Lokale Betriebsabnahme](../runbooks/local-production-readiness.md)

E11 benötigte 111,027 s mit Ollama 0.40.19 und `qwen3:8b` auf acht zugewiesenen CPU-Kernen mit 8 GiB Arbeitsspeicherlimit. Der Test startet einen eigenen OIDC-Realm und einen eigenen PostgreSQL-Container. Bei Bedarf legen `-KeycloakPort` und `-PostgresPort` freie lokale Ports fest. Das Skript erzeugt eindeutige Namen für Container, Realmprofil und Volume und räumt sie nach der Prüfung auf. [E11-Lauf](../../scripts/test-external-agent-recovery-local.ps1) · [Prozessvertrag](../../tests/VertexBPMN.Tests/Acceptance/ExternalAgentProcessRecoveryAcceptanceTests.cs)

Die gemessenen Wiederherstellungszeiten gelten für die hier beschriebenen lokalen Datenmengen. Die Freigabe einer konkreten Kundenumgebung erfordert Größenordnung, Backup-Zeitplan, Bestandsdaten und Infrastruktur dieses Kunden. Azure Service Bus und ein Azure-Staging-Rollout benötigen separat autorisierte Ressourcen. [Azure-Prüfprofil](../runbooks/azure-service-bus-integration-tests.md)

## Lokaler Modellvertrag aus Q3

Der zweite Referenzfall verwendet einen synthetischen Vertrag mit Klauseln zu Haftung und Kündigung. Der echte Worker prüft Dokumentversion, belegtes Zitat, Abschnitt und Zeilen sowie die Übergabe an die menschliche Prüfung. Auf dem Acht-CPU-Profil bestand er in **96,679 s** innerhalb des unveränderten 180-s-Budgets. Das lokal ausgeführte Modell hatte 8,2 Milliarden Parameter, Quantisierung `Q4_K_M`, Manifest-SHA256 `500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41` und 5.225.388.164 Byte. [Fachlicher Referenzfall](../../tests/VertexBPMN.Tests/Acceptance/ContractReviewOllamaAcceptanceTests.cs)

Mit vier CPU-Kernen erreichte der erste Versuch nach 180,444 s das Zeitbudget. Der frühere Adapter entlud die Modellgewichte nach jeder Antwort und lud sie für die nächste Werkzeugrunde erneut. Der Worker hält die Gewichte nun ausschließlich zwischen unmittelbar aufeinanderfolgenden Werkzeugrunden für höchstens zehn Sekunden bereit. Abschluss und Einzelanfragen fordern die sofortige Freigabe an. Damit bestanden 19/19 Worker-Verträge. Der Vier-CPU-Fall erreichte weiterhin nach 181,583 s das Zeitlimit. Die erfolgreiche Acht-CPU-Messung verwendet dieselbe Obergrenze von 8 GiB. [Worker-Verträge](../../tests/VertexBPMN.Tests/Unit/AgentWorker/ContractReviewExternalTaskHandlerTests.cs)

Der isolierte Inferenzcontainer erreichte auf acht CPU-Kernen während der beiden Referenzprüfungen höchstens 6.156.021.760 Byte (5,73 GiB). Die cgroup meldete keine Speicherüberschreitung und keinen OOM-Abbruch. Unmittelbar nach dem Fachvertrag meldete Ollama null geladene Modelle, die cgroup belegte noch 44.806.144 Byte. Der CPU-Laufzeitbestand und der Modellcache lagen in einem separaten Verzeichnis auf D:. Für die Ausführung war keine Hostinstallation erforderlich.
