# Phase 1 · Modellierungskern

Der Kern ergänzt die sichere XML-Eingangsprüfung, die vierstufige Validierung, ein deterministisches Diagrammlayout und eine atomare Vorschau für Änderungen. Die Implementierung liegt in [Engine/Modeling](../../src/VertexBPMN.Engine/Modeling), die ausführbaren Nachweise in [Tests/Modeling](../../tests/VertexBPMN.Tests/Modeling). Der bestehende persistente Ausführungspfad ist unverändert. Die Anbindung der Dienste an Erzeugung und Freigabe gehört zu den Folgephasen.

| ID | Ziel | Lokaler Nachweis | Status |
| --- | --- | --- | --- |
| V-1 | Vier Prüfungen mit Code, Schweregrad, Element und Hinweis | `ProcessModelValidatorTests` prüft fehlerhafte und gültige Eingaben, Referenzen und Semantik. Ein echter `DeterministicSimulationService` erkennt eine blockierte Zusammenführung und eine Verzweigung ohne wählbaren Ausgang. Ein implementierungsloser Service Task liefert `MODEL-SERVICE-UNBOUND` mit Task-ID, auch auf einem im Probelauf unbenutzten Zweig. | Lokal getestet |
| V-2 | Start, Ausgänge, bedingte Verzweigung, Erreichbarkeit, Sackgassen | `SemanticFailuresPointToTheirElement`, `ConditionalGatewaysWithAnExitCanFinish`. Die Rückwärtssuche vom Ende erkennt auch einen geschlossenen Zyklus ohne erreichbares Ende. | Lokal getestet |
| V-3 | 0 Datenbankänderungen | `DryRunCreatesNoRuntimeRecords` vergleicht SQLite `total_changes()` vor und nach dem Lauf und prüft Instanz- und Tasktabellen in einer flüchtigen SQLite-Datenbank. | Lokal getestet |
| V-4 | DTD und externe Entitäten zurückweisen, maximal 512 KiB und 500 Elemente | `InvalidXmlReturnsOnlySafeSyntaxDiagnostic`, `LimitsCountUtf8BytesAndEveryXmlElement`. Der Zähler erfasst auch Metadaten und Erweiterungen, bevor ein Baum materialisiert wird. | Lokal getestet |
| L-1 | 20 Modelle mit vollständigem, kollisionsfreiem, idempotentem DI | `EveryVisibleNodeAndFlowHasStableGeometry` prüft pro Fall alle sichtbaren Knoten, alle Flüsse, positive Abmessungen, Kollisionen, Waypoints und Bytegleichheit bei Wiederholung. Eingeklappte Subprozesse behalten ihre inneren Elemente im Modell. | Lokal getestet |
| L-2 | Vorhandenes DI unverändert | `ExistingDiagramIncludingCommentsAndWhitespaceIsPreserved` vergleicht den gesamten Eingabestring mit der Rückgabe. | Lokal getestet |
| O-1 | Vier Operationen mit ID- und Extension-Erhalt, mindestens 8 negative Fälle | `OperationsPreserveAllExistingIdsAndUnknownExtensions` und neun Varianten von `InvalidOperationsRollBackTheEntireBatch`. Ein später Fehler nimmt auch die vorhergehende Änderung der Vorschau zurück. | Lokal getestet |
| O-2 | 8 Diffs mit erwarteten Mengen | `DiffsReportOnlyTheAffectedIds` vergleicht hinzugefügte, entfernte und geänderte IDs, einschließlich Verschiebung zum neuen Elternknoten. | Lokal getestet |
| R-1 | 56 positive Roundtrips, 3 verbindliche Negativtests | [Fixture-Test](../../tests/VertexBPMN.Tests/Modeling/RepositoryBpmnRoundtripTests.cs). 56 Modelle durchliefen Parse → Serialize → Parse. Für die zwei Skript-Fixtures und das XML mit ungebundenem Präfix prüft der Test die Ablehnung im ersten Parse-Aufruf und die jeweilige Diagnose. Die drei Dateipfade werden unabhängig von der Positivliste geladen. | Lokal getestet |

## Messverfahren

Der gezielte Lauf mit `dotnet test --project tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore --filter-class 'VertexBPMN.Tests.Modeling.*' --coverage` verwendete Cobertura-Ausgabe und einen Quellpfadfilter für den Modellierungskern. Auf dem geprüften Stand bestanden 84 Tests, 0 wurden übersprungen und 0 schlugen fehl. Die abschließende Messung erfasste 333 von 347 ausführbaren Zeilen (95,97 Prozent). Der Layoutdienst erreichte 93,41 Prozent, der Editor 95,60 Prozent. Die anderen handgeschriebenen Typen meldeten 100 Prozent. Der Release-Build der Solution mit dem Befehl aus Phase 0 dauerte 1 min 48 s und endete mit 0 Warnungen und 0 Fehlern.

Für die Laufzeitmessung erstellt `TwoHundredModelElementsMeetLatencyBudget` eine Kette mit 101 Knoten und 100 Flüssen. Die Messung umfasst Validierung und Layout nach einem Aufwärmlauf. Beim separaten lokalen Aufruf des xUnit-Runners mit `-method VertexBPMN.Tests.Modeling.ProcessDiagramLayoutTests.TwoHundredModelElementsMeetLatencyBudget -showLiveOutput` lag der 19. der 20 sortierten Messwerte auf dem abschließenden Stand bei 8,86 ms. Zielwert sind 500 ms.

Vor Aufnahme der 59 Fixture-Fälle endete die schnelle Suite aus dem CI-Workflow in 3 min 58 s mit 2.696 bestandenen, 8 übersprungenen und 0 fehlgeschlagenen Tests. Gegenüber der Basislinie sind 84 bestandene Tests hinzugekommen. Zu diesem Zeitpunkt waren auf C: 25,87 GiB frei.

Der Auftraggeber hat die drei [in der Basislinie ausgewiesenen Dateien](2026-11-30-ki-modellierung-bestandsaufnahme.md) am 30. November 2026 als verpflichtende Negativtests bestätigt. Der Release-Build einschließlich der geänderten Prüfung endete nach 1 min 29 s mit 0 Warnungen und 0 Fehlern. Der Einzelbefehl `dotnet test --project tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore --filter-class VertexBPMN.Tests.Modeling.RepositoryBpmnRoundtripTests` meldete 59 bestanden, 0 fehlgeschlagen und 0 übersprungen. Alle 58 versionierten BPMN-Dateien und das BPMN-XML des Studios sind erfasst. Die anschließende schnelle Suite mit dem vollständigen CI-Filter bestand in 4 min 31 s mit 2.755 bestandenen, 8 übersprungenen und 0 fehlgeschlagenen Tests. Damit sind die Pflichtkriterien der Phase 1 lokal erfüllt.

Es erfolgte keine externe Abnahme. Das Speichern von Entwürfen sowie die Sperren der Freigabe- und Deployment-Endpunkte müssen in Phase 3 mit echten Aufrufen nachgewiesen werden.


## Selbstprüfung

Geprüft wurden die acht neuen C#-Dateien im Engine-Projekt und die vier neuen Testdateien. Basis ist `4f4ef969`. Der Clean-Code-Skill wurde auf diesen Umfang angewandt. Die Kandidatensuchen D1 bis D7 wurden mit `rg` auf die über Git ermittelten Dateien begrenzt. Hinzu kam die Sichtprüfung der Methoden und der Aufrufer in den neuen Tests. Die Formatprüfung mit `dotnet format whitespace VertexBPMN.sln --no-restore --verify-no-changes --include` endete sowohl für die ersten elf Dateien als auch für die anschließend ergänzte Fixture-Testdatei mit Exitcode 0.

| Regel | Ergebnis | Befund im geprüften Umfang |
| --- | --- | --- |
| Async-Verträge und Abbruch | Geprüft | Parser und Simulator erhalten den aufrufenden CancellationToken. Der XML-Zähler prüft ihn beim Einlesen. |
| Collections | Geprüft | Diagnosen und Diff-Listen werden materialisiert. Die Scope-Aufzählung im Validator ist für den direkten Schleifendurchlauf vorgesehen. |
| Boolesche Modusschalter | Geprüft | Die Operationstypen sind explizit. Die booleschen Rückgaben prüfen Knotentyp bzw. Überlappung. |
| Benennung | Geprüft | Validator, Layout, Editor und Diff sind getrennt benannt und getestet. |
| Regionen | Geprüft | Keine Region in den neuen Dateien. |
| Schnittstellen | Geprüft | Der Kern verwendet die vorhandenen Ports für Parser und Simulator. |
| Vererbung | Geprüft | Vier abgeschlossene Record-Typen repräsentieren die erlaubten Operationen. Die Element-ID liegt im gemeinsamen Basistyp. |
| Lesbarkeit | Geprüft | Die Geometrieerzeugung wurde aus der Eingangsprüfung ausgegliedert. Negative Editorfälle prüfen stets den unveränderten Originaltext. |
