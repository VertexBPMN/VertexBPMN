# N2 – Weitere Knotentypen

Der Importer bildet jetzt manuelle Starts, Wartezeiten, Switch-Regeln, Zusammenführungen, No-op, Feldzuweisungen und Unterprozessaufrufe ab. Zeitpläne und die synchrone Webhook-Antwort erhalten Prüfhinweise. Code, Batch-Schleifen und Fehlertrigger erhalten spezifische Meldungen. Details der Übersetzung liegen in `N8nWorkflowImporter.Nodes.cs`, `N8nWorkflowImporter.Decisions.cs` und `N8nTimeRules.cs`. API und CLI verwenden die neue asynchrone Überladung in `IN8nWorkflowImporter`. Die bisherigen synchronen Methoden bleiben verfügbar.

| ID | Zielwert | Gemessenes Ergebnis und Beleg | Status |
|---|---|---|---|
| N2-1 | ≥24 Fälle, ≥2 je Typ | 32 Einzelfälle in `MapsDocumentedNodeAndValidatesModel`. Weitere 13 prüfen die genaue Mandanten-/Schlüsselübereinstimmung, fehlende Switch-Ausgänge, Fallbacks und Wait-Versionsgrenzen. Jeder der 32 einzeln importierten Knoten hatte genau einen Berichtseintrag. | lokal getestet |
| N2-2 | Parser akzeptiert die Ergebnisse, 0 Deployment-Fehler für die Fixtures ohne Unsupported | Parser und `BpmnDeploymentValidator` im Einzelknotentest, für 3 Switch-Fallbacks und in allen 6 Laufzeitszenarien erfolgreich. Die Prüfung des Gesamtkorpus folgt in N4. | lokal getestet |
| N2-3 | ≥3 ausführbare Prozesse gegen einen Stub | 3 n8n-Dateien in `TestData/Fixtures/n8n`, 6/6 in `N8nWorkflowExecutionTests` abgeschlossen. SQLite-Persistenz, importiertes XML, echter HTTP-Connector und Kestrel auf dynamischem Loopback-Port. Auch bei zwei zutreffenden Switch-Regeln traf nur der erste Zweig ein. Der Wait-Pfad rief HTTP erst nach der Jobausführung auf. | lokal getestet |

Die Empfangskonfiguration für Webhooks und die periodische Registrierung von Zeitplänen erfordern manuelle Einrichtung. Die Laufzeittests verwenden explizite Starts. Ausdrücke oder unbekannte Werte einer Zeitregel werden im Bericht ausgeblendet. Bei fehlenden Bedingungen enthält das Modell keine Teilprädikate. Ein expliziter Wartezustand hält den Token bis zur manuellen Auswahl oder Korrektur an. Ein ungelöster Call erhält einen Vertex-Platzhalter und kann keinen gleichnamigen Prozess versehentlich starten.

## Lokale Prüfungen

- Vollständiger Release-Build wie in N1 mit 0 Warnungen und 0 Fehlern.
- `dotnet test --project tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore --filter-class '*N8n*' --filter-class '*ImportedConnectorBindingExecutionTests'` mit Cobertura ergab 129 bestanden, 0 übersprungen, 0 fehlgeschlagen.
- Gemessene Zeilenabdeckung je Quelldatei: WorkflowImporter 278/295 (94,2 %), Decisions 84/89 (94,4 %), Nodes 70/71 (98,6 %), TimeRules 47/52 (90,4 %), ConditionTranslator 109/113 (96,5 %), Limits und ReportItem jeweils 100 %.
- Der unveränderte CI-safe-Schritt aus .github/workflows/ci.yml ergab 3.053 bestanden, 8 übersprungen und 0 fehlgeschlagen in 4 min 09 s. Formatprüfung der neuen C#-Dateien nach Korrektur der letzten zwei Stellen bestanden. Kein Engine- oder MIWG-Diff.
- Unabhängiges Review durch GPT-6 Astra (medium) akzeptiert. Der gemeldete Fehler beim Erzeugen des synthetischen Switch-Endes ist korrigiert.

Die Referenzimplementierungen für Versionsdefaults und Ausgabeindizes sind im n8n-Commit `7e870b8f7f5a39bb8bf82d1f42b6d44febc0082c` festgelegt. [Wait](https://github.com/n8n-io/n8n/blob/7e870b8f7f5a39bb8bf82d1f42b6d44febc0082c/packages/nodes-base/nodes/Wait/Wait.node.ts) · [Switch](https://github.com/n8n-io/n8n/blob/7e870b8f7f5a39bb8bf82d1f42b6d44febc0082c/packages/nodes-base/nodes/Switch/V3/SwitchV3.node.ts) · [Execute Workflow](https://github.com/n8n-io/n8n/blob/7e870b8f7f5a39bb8bf82d1f42b6d44febc0082c/packages/nodes-base/nodes/ExecuteWorkflow/ExecuteWorkflow/ExecuteWorkflow.node.ts)

Externe Abnahme offen. In N3 folgen Positionsübernahme, Layout-Rückfall und die Wegpunkte für rückwärts laufende Sequenzflüsse.
