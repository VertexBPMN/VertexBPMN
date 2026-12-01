# N1 – Korrekturen am n8n-Import

Die Änderungen betreffen den Importer, die Übersetzung der IF-Filter, die Konfiguration seiner Eingabegrenzen und die optionale Berichtseigenschaft `Code` in Application und SDK. Der HTTP-Controller gibt für ungültige Workflows eine bereinigte Problembeschreibung zurück. Die vollständigen öffentlichen Felder und die positionalen Konstruktoren bleiben erhalten.

Die Basislinie und die Entscheidung zur historischen IF-Testfixture sind in der [Bestandsaufnahme](2026-12-01-n8n-import-bestandsaufnahme.md) dokumentiert. Die Prüfung umfasst die hier aufgeführten Kriterien.

| ID | Zielwert | Gemessenes Ergebnis und Beleg | Status |
|---|---|---|---|
| N1-1 | ≥6 ähnliche Typen, kein eingehender Startfluss | 7/7 Fälle in `IncomingConnectionsCannotCreateStartEvents` | lokal getestet |
| N1-2 | 12 Format-/Verknüpfungsfälle, 4 Laufzeitentscheidungen | 12/12 Kombinationen mit allen Belegungen der Eingaben, 4/4 persistente Prozessläufe über den erwarteten HTTP-Handler. Zusätzliche Tests prüfen Numerik, Null, Typfehler und den Negativfall V1/equals. | lokal getestet |
| N1-3 | ≥5 ID-Kollisionsfälle und deterministisches XML | 6/6 in `AllXmlIdsIncludingDiagramAndSyntheticIdsAreStable` mit XML-Namensprüfung und doppeltem Import | lokal getestet |
| N1-4 | ≥4 Ablehnungen mit HTTP 400, keine Zustandsänderung | 6/6 Grenzen in `RejectedInputReturnsSafeProblemDetails`, inklusive UTF-8-Bytes und Kantenanzahl | lokal getestet |
| N1-5 | ≥4 Canary-Fälle, 0 Treffer | 6/6 API-Fälle für XML, Bericht, Fehler und Logs, zusätzlich doppelter Propertyname im direkten Import | lokal getestet |
| N1-6 | Codes und kompatible Verträge | Alle Berichte in der Typmatrix mit Code, bestehende positionale Konstruktoren erhalten. OpenAPI-Snapshot erweitert ausschließlich um optionales `code`. | lokal geprüft |
| N1-7 | ≥2 Arten oder Fälle nicht abgebildeter Verbindungen | 2/2 Portfälle in `EachNonMainConnectionGetsADiagnostic`, mit jeweils einem Eintrag für jede Kante | lokal getestet |
| N1-8 | Vorhandene Import-/Connectorprüfungen erfolgreich | Beide Testklassen vollständig im fokussierten und schnellen Lauf enthalten. Autorisierte Korrektur des nachweislich falschen Operators in der historischen IF-Fixture, siehe Bestandsaufnahme. | lokal getestet |

## Befehle und Abnahme

- `dotnet build VertexBPMN.sln --configuration Release --no-restore -p:SkipBpmnIoAssetBuild=true -m:1 --disable-build-servers` meldete 0 Warnungen und 0 Fehler.
- `dotnet test --project tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore --filter-class '*N8n*' --filter-class '*ImportedConnectorBindingExecutionTests'` mit Microsoft Code Coverage (Cobertura) ergab 78 bestanden, 0 fehlgeschlagen, 0 übersprungen. Die Messung beschränkt sich auf VertexBPMN.Application. Pro Quelldatei und Zeile wurden die Treffer vereinigt.
- Zeilenabdeckung: `N8nWorkflowImporter` 261/278 (93,9 %), `N8nConditionTranslator` 109/113 (96,5 %), `N8nImportLimits` 5/5, `N8nImportReportItem` 1/1.
- Der CI-safe-Schritt aus .github/workflows/ci.yml lief lokal mit DOTNET_PROCESSOR_COUNT=4 in 4 min 02 s: 3.010 Fälle, 3.002 bestanden, 8 übersprungen, 0 fehlgeschlagen. Die Basislinie hatte 2.931 bestandene Fälle. Formatprüfung der neuen C#-Dateien und git diff --check erfolgreich. Keine Änderungen an Engine oder MIWG-Fixtures.
- Unabhängiges Review mit GPT-6 Astra (medium) akzeptiert. Vier ursprüngliche Befunde zu Filtersemantik, Laufzeitvariablen, Fehlertexten und Ressourcenbegrenzung sind behoben.

Die externe Abnahme ist offen. Der nächste Schritt ist die Abbildung der weiteren Knotentypen einschließlich Zeitplänen, Wait, Switch und mandantengebundenen Unterprozessen.
