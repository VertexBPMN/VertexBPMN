# Einbettung und Instanzfortschritt

| ID | Ziel | Nachweis |
| --- | --- | --- |
| E-1 | Eigenständiger ASP.NET-Core-Host, drei Schritte, SQLite und Hintergrundverarbeitung im selben Prozess | `EmbedsPersistentEngineAndCompletesWorkInProcess` deployt einen Prozess mit Start, User Task und Ende. Der Test prüft den Abschluss und drei besuchte Knoten. Anschließend löst der registrierte JobExecutor einen echten Zeitgeber aus. `ExampleEntryPointRunsToCompletion` startet den ausführbaren Beispieleinstieg mit `--once`. |
| E-2 | Keine Abhängigkeit von API, Studio oder Grpc.AspNetCore | Sechs Projekte im MSBuild-Restore-Graph, 100 Pakete einschließlich transitiver Abhängigkeiten. Keine der drei ausgeschlossenen Referenzen gefunden. |
| E-3 | Schematrennung je Provider bewerten | Der [ADR zur Einbettung](../decisions/002-ki-prozessmodellierung.md) dokumentiert SQLite, PostgreSQL, SQL Server und EF InMemory mit Istzustand und Aufwand. |
| E-4 | Tatsächlicher Packversuch für vier Kernprojekte | `dotnet pack` erzeugte alle vier NuGet-Archive lokal. Die DLLs unter `lib/net11.0` und die Projektabhängigkeiten in den Paketmanifesten wurden geprüft. NuGet wies auf das fehlende Paket-README hin. |
| P-1 | Genau ein Zustand je Knoten, getrennt vom Definitions-XML | `InspectorReportsOneStatePerNodeAcrossBothParallelBranches` prüft acht Knoten vor und nach jedem Zweigabschluss, den nie genommenen Zweig, das unveränderte XML, mandantenfremden Zugriff, historische Lücken und abgebrochene Aufgaben. |

Der Inspector lieferte bereits das Definitions-XML und Ausführungstokens. Die Historie listete Ereignisse und Element-IDs. Durchlaufene Start-, End- und Gateway-Knoten ohne Wartezustand hatten jedoch keinen verlässlichen Einzelnachweis. Die Runtime erfasst einen Besuch pro Instanz und Knoten in der bestehenden Historie. Wiederholte Durchläufe und parallele Tokens liefern im Inspector denselben Schlüssel. Der Lesezugriff verarbeitet das Definitions-XML mit einem vorwärts lesenden XML-Reader. Alte Instanzen ohne vollständige Aufzeichnung kennzeichnet er bei fehlendem Nachweis mit `Unknown`.

Die Änderungen liegen im [Beispielhost](../../sdk-examples/EmbeddedWorkflow), im [InspectorController](../../src/VertexBPMN.Api/Controllers/InspectorController.cs), in [InstanceNodeProgress](../../src/VertexBPMN.Engine/Execution/InstanceNodeProgress.cs) und in der persistenten Ausführung unter `src/VertexBPMN.Engine/Execution`. Die Tests befinden sich in `tests/VertexBPMN.Tests/Modeling`. Der Beispielhost verwendet vorhandene DI-Erweiterungen und legt seine sechs SQLite-Dateien unter einem pro Lauf neu erzeugten temporären Verzeichnis an.
## Unabhängige Prüfung

GPT-6 Astra mit mittlerem Denkaufwand fand einen Fehler in der Fortschrittsanzeige. Die Runtime schließt wartende Tokens sowohl bei einem fachlichen Abschluss als auch bei einer Unterbrechung. Der Inspector konnte diese beiden Ergebnisse bei Timern und externen Service Tasks zunächst nicht unterscheiden. Die Runtime protokolliert jetzt die ID des abgebrochenen Tokens. Die Projektion berücksichtigt diesen Nachweis sowie tatsächlich ausgelöste Timer und korrelierte Ereignisse. Zwei Laufzeittests terminieren eine Instanz bzw. einen eingebetteten Scope mit laufendem Timer. Zwei weitere Fälle unterbrechen einen wartenden externen Service Task per Boundary-Timer bzw. -Nachricht. Das statische Follow-up des Reviewers akzeptierte die Korrektur.
## Lokale Messungen

Der Release-Build der Solution (`--no-restore -p:SkipBpmnIoAssetBuild=true -m:1 --disable-build-servers`) für die gezielte Verifikation dauerte 89,83 s und meldete 0 Warnungen und 0 Fehler. Der MTP-Lauf über `VertexBPMN.Tests.Modeling.*` bestand mit 305 von 305 Tests in 13,675 s. Der separate Lauf über `VertexBPMN.Tests.Acceptance.ExternalTaskBoundaryAcceptanceTests` bestand mit 35 von 35 Tests in 8,872 s.

Nach den abschließenden Whitespace-Korrekturen bestand der vollständige Release-Build erneut mit 0 Warnungen und 0 Fehlern in 2 min 8,25 s. Der exakte Befehl des Workflow-Schritts „Test (CI-safe suite)“ bestand mit **2.919 erfolgreichen Tests, acht Übersprüngen und null Fehlern** in 4 min 23,788 s. Gegenüber der Basislinie ergeben sich 307 zusätzliche bestandene Tests bei unveränderter Zahl der Übersprünge. Im Laufprotokoll finden sich 88 Anwendungen der Migration `20261130190235_ProcessModelDrafts` auf temporären SQLite-Testdatenbanken. Die Zahl zählt Anwendungen, nicht verschiedene Datenbanken.

Die zusammengeführten Cobertura-Zeilentreffer dieser zwei Läufe decken 128 von 134 ausführbaren Quellzeilen der neuen Fortschritts- und Beispielhostdateien ab (95,5 %). Für `InstanceNodeProgress` wurden 58/63 Zeilen erreicht, für die Fortschrittserfassung in der Runtime 22/22, für `EmbeddedWorkflowHost` 36/36 und für den Programmeinstieg 12/13.

Im separaten Aufruf des kompilierten Windows-Beispielhosts mit `--once` erreichte der Prozess den Status `Completed` und endete mit Exitcode 0. Bei einer Laufzeit von 4,34 s betrug der vom Betriebssystem gemeldete maximale Arbeitssatz 155,9 MiB. Dieser Einzelwert umfasst Kestrel, CLR, JIT, EF Core, SQLite und die Hintergrunddienste. Ein Last- oder Dauertest war nicht Teil dieses Messlaufs.

Die Studio-Suite bestand mit 11/11 Chromium-Szenarien in 2 min 6,452 s gegen die lokal gestartete API. Der OpenAPI-Vergleich gegen den Branch-Ausgangspunkt ergab 13 zusätzliche Pfade und 11 zusätzliche Schemas. Alle 226 ursprünglichen Pfade und 236 ursprünglichen Schemas blieben im semantischen Vergleich identisch.
## Formatierung und Grenzen

`git diff --check` und die Check-only-Whitespace-Prüfung aller 80 neuen C#-Dateien bestanden. Die breitere Prüfung aller 93 betroffenen C#-Dateien endete mit Exitcode 2. Von den Meldungen liegen 1.282 außerhalb der geänderten Zeilen. Die verbleibende Meldung in `VertexBPMN.Studio/Program.cs` fordert an der gemeldeten Position einen einzelnen LF-Zeilenumbruch. Der Bytevergleich ergab dort bereits LF. Die Prüfung hat keine Dateien umgeschrieben.

Die lokale Abnahme verwendet Testidentitäten, einen deterministischen Modellserver und temporäre SQLite-Datenbanken. Beim abschließenden Verbindungsversuch war Ollama auf `127.0.0.1:11434` nicht erreichbar. Reale Modellqualität und Latenz, der Betrieb mit PostgreSQL oder SQL Server und eine Integration im KiFZ-Zielsystem bleiben extern unbestätigt.
