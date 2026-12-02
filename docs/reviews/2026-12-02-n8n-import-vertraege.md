# N5 – Importbericht in den öffentlichen Clients

| ID | Ziel | Gemessenes Ergebnis und Beleg | Status |
|---|---|---|---|
| N5-1 | REST, SDK und CLI liefern den Code und erhalten die bisherigen Verträge | Beide SDK-Überladungen lesen den Bericht vom echten REST-Controller. Eine ältere Antwort ohne `code` ergibt `Code == null`. Der CLI-Dispatcher schreibt das Diagramm, die bisherige Erfolgs- und Meldungszeile sowie eine zusätzliche Codezeile. Der OpenAPI-Diff zur Basisrevision umfasst vier hinzugefügte Zeilen für ein optionales Stringfeld. [Vertragstests](../../tests/VertexBPMN.Tests/Integration/Api/N8nPublicContractTests.cs) | lokal getestet |
| N5-2 | Modeler zeigt die drei Zähler und pro Meldung Code und Text, HTTP 400 ist sichtbar | Fünf Chromium-Szenarien prüfen den gemischten Import, ausschließlich migrierte Knoten, eine ungültige Datei nach erfolgreichem Import und verspätete Antworten nach Datei- und Mandantenwechsel. Auch das jeweils sichtbare BPMN-Diagramm wird geprüft. [Browsertests](../../tests/VertexBPMN.Studio.UiTests/N8nImportReportTests.cs) | lokal getestet |

Der BPMN Modeler verwendet den typisierten SDK-Client mit dem Autorisierungshandler des Studios. Beim Dateiwechsel und beim Wechsel des Mandanten kann eine frühere Antwort weder den aktuellen Bericht noch das geöffnete Modell überschreiben. Die CLI ergänzt den Code auf einer eigenen Zeile. Die öffentlichen Verträge beschreiben die Erweiterung im [CLI-Bericht](2026-11-29-public-cli-vertraege.md) und im [Q5-Bericht](2026-11-29-q5-oeffentliche-vertraege.md).

Geändert wurden `BpmnModelerPage.razor`, `CliApplication.cs`, die beiden Vertragsdokumente, `StudioUiTestHost.cs` und das UI-Testprojekt. Die neuen Tests stehen in den beiden oben verlinkten Dateien. Das UI-Testprojekt referenziert den vorhandenen Application-Importer. Der isolierte HTTP-Testhost ruft ihn für Uploads auf. Der separate SDK-Vertragstest durchläuft den REST-Controller.

## Prüfungen

- `dotnet build VertexBPMN.sln -c Release --no-restore -p:SkipBpmnIoAssetBuild=true -m:1 --disable-build-servers` ergab 0 Warnungen und 0 Fehler.
- `dotnet test --project tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-restore --no-build` mit Klassenfiltern für `N8nPublicContractTests`, `CliApplicationTests`, `VertexBpmnClientTests` und `OpenApiCompatibilityTests` bestand mit 18/18 Fällen.
- `dotnet test --project tests/VertexBPMN.Studio.UiTests/VertexBPMN.Studio.UiTests.csproj -c Release --no-restore --no-build --filter-class '*N8nImportReportTests'` bestand mit 5/5 Fällen im lokalen Chromium.
- Der fokussierte Lauf im Haupttestprojekt mit `--filter-class '*N8n*' --filter-class '*ImportedConnectorBindingExecutionTests'` und Cobertura bestand mit 142/142 Fällen. Die Importer-Quelldateien erreichten 90,4 bis 100 % Zeilenabdeckung.
- Die schnelle Suite mit der unveränderten Filterliste aus `.github/workflows/ci.yml` bestand in 4 min 33 s mit 3.066 bestandenen, acht übersprungenen und null fehlgeschlagenen Fällen. Die Formatprüfung meldete null Befunde in neuen Dateien und geänderten Zeilen. Sechs bestehende Leerraumdiagnosen in anderen Zeilen von `CliApplication.cs` bleiben bestehen.
- Das unabhängige Review mit GPT-6 Astra (medium) wurde nach der Korrektur des Dokumentwechsels akzeptiert.

Die externe Abnahme und eine Veröffentlichung der Pakete stehen aus. Der nächste Schritt ist die Dokumentation der Betriebsgrenzen in N6.
