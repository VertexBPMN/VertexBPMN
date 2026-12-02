# N0 – Bestandsaufnahme zum n8n-Import

Ausgangspunkt ist `master` bei `b4a2b692`. N0 untersucht den unveränderten Produktcode. Die Untersuchungen verwenden isolierte Testdaten und die persistente Runtime. Es erfolgte keine externe Abnahme.

## Befunde

| Nr. | Beobachtung auf dem Ausgangsstand | Beleg |
|---|---|---|
| 1 | Bestätigt. Eine Kante von Webhook zu Respond endet an einem zweiten Startereignis. Die HTTP-Bindung prüft später zwar den genauen Typ, die Knotenauswahl akzeptiert weiterhin Teiltreffer. | `Application/Import/N8nWorkflowImporter.cs`, Test „Response becomes start with incoming sequence flow“ |
| 2 | Bestätigt. Die zweite Bedingung verschwindet. Der Bericht weist den Knoten als migriert aus. | Historischer Test „Partial predicate reported as migrated“, `TryTranslateIfCondition` und `AddGatewayConditions` |
| 3 | Bestätigt. „A-B“ und „A B“ ergeben beide die XML-ID `n8n_A_B`. Die Namen der generierten Endereignisse und Flüsse verwenden denselben bereinigten String. | Historischer Test „Distinct names share XML ID“, `BuildProcess` |
| 4 | Bestätigt. `ParseNode` liest vier Felder. `CreateDiagram` setzt x auf 120 + 180i und y abwechselnd auf 120 und 220. | `src/VertexBPMN.Application/Import/N8nWorkflowImporter.cs` |
| 5 | Bestätigt. `ParseConnections` navigiert ausschließlich zum Feld `main` und überspringt unbekannte Quell- und Zielnamen. | Dieselbe Importerdatei |
| 6 | Teilweise korrigiert. Route und Policy stimmen. Admins können das Mandantenfeld weglassen und erhalten „default“. Für andere Benutzer zählt der authentifizierte Mandantenclaim. Die beiden positionalen Records haben in Application und SDK jeweils dieselbe Feldanzahl. Der SDK-Bericht verwendet für die Disposition einen String. Die CLI ruft den Importer auch direkt auf. | `N8nImportController.ResolveTenant`, `VertexBPMN.Sdk/N8nImportReportItem.cs`, `CliApplication.RunImportN8nCommandAsync`, `BpmnModelerPage.ImportN8nAsync` |
| 7 | Präzisiert. Drei Unit-Testmethoden ergeben wegen einer Theory fünf Fälle. `ImportedConnectorBindingExecutionTests` importiert OpenAPI und baut den Connector aus dem Template. Die zweite Methode derselben Klasse, `N8nStaticHttpNodeExecutesItsOriginalMethodAndUrl`, führt ein n8n-Importergebnis gegen einen lokalen HTTP-Server aus und prüft Methode und URL. | `tests/VertexBPMN.Tests/Unit/Application/N8nWorkflowImporterTests.cs`, `Acceptance/ImportedConnectorBindingExecutionTests.cs` |
| 8 | Der Parser übernimmt Timertexte. Die persistente Runtime berechnet eine Fälligkeit aus der ISO-Dauer. Für einen Zyklus sucht sie das letzte mit P beginnende Segment. Ihr Jobpfad schließt den Job nach Ausführung ab. Ein Call löst den Schlüssel im Mandanten auf. Skript-Tasks können tatsächlich Code ausführen (`ExecuteScriptTaskAsync` und `ScriptTaskExecution.TryHandleScriptTaskAsync`). DN5 schließt die Ausgabe solcher Tasks aus. Der Bedingungsauswerter verwendet Jint und entfernt einen äußeren `${…}`-Rahmen. | `PersistentProcessExecutionRuntime.ResolveDueDate`, `ExecuteJobAsync`, `StartCallActivityAsync`; siehe Laufzeitmessungen unten |
| 9 | Bestätigt. Engine referenziert Application. Eine in Application definierte Schnittstelle wäre technisch injizierbar. Der Layoutdienst kennt keine n8n-Koordinaten. DN4 legt deshalb den Layoutpfad in Application fest. | `src/VertexBPMN.Engine/VertexBPMN.Engine.csproj`, `src/VertexBPMN.Application/VertexBPMN.Application.csproj`, `ProcessDiagramLayout.cs` |

## Versionsnachweis und Testkorrektur

Für IF und Switch hat der Auftraggeber den offiziellen n8n-Code und synthetische Fixtures freigegeben. Referenz ist n8n 1.100.1, Commit `7e870b8f7f5a39bb8bf82d1f42b6d44febc0082c`. Der bereitgestellte Workflow enthält neun Knoten, darunter Cron und Set, und keine IF- oder Switch-Knoten. Seine unveränderten Inhalte gehören nicht in einen öffentlichen Fixturekorpus.

Der bisherige Unit-Test benutzt in der alten Gruppe `conditions.string` den Operator `equals`. IF V1 definiert dort `equal` und führt den Operator per exaktem Schlüssel aus. Die Entscheidung für N1 ist, den historischen Test auf den belegten Operator und dessen Semantik zu korrigieren. Ein zusätzlicher Negativfall soll die fälschliche Freigabe des alten Operators verhindern. Beide Formate bekommen gesonderte Testfälle. [IF V1](https://github.com/n8n-io/n8n/blob/7e870b8f7f5a39bb8bf82d1f42b6d44febc0082c/packages/nodes-base/nodes/If/V1/IfV1.node.ts) · [IF V2](https://github.com/n8n-io/n8n/blob/7e870b8f7f5a39bb8bf82d1f42b6d44febc0082c/packages/nodes-base/nodes/If/V2/IfV2.node.ts) · [Switch V3](https://github.com/n8n-io/n8n/blob/7e870b8f7f5a39bb8bf82d1f42b6d44febc0082c/packages/nodes-base/nodes/Switch/V3/SwitchV3.node.ts)

## Nachweise und Messung

- Die Befunde 1–3 sind mit dem archivierten [Baseline-Treiber](evidence/n8n-baseline/Program.cs) auf der Ausgangsrevision reproduziert. Der Aufruf `dotnet run --file docs/reviews/evidence/n8n-baseline/Program.cs -c Debug -p:NuGetAudit=false` ergab drei PASS-Meldungen. Zur historischen Wiederholung den Treiber mit derselben Verzeichnisstruktur im Stand b4a2b692 verwenden.
- Der vollständige Release-Build der Ausgangsrevision mit `dotnet build VertexBPMN.sln --configuration Release --no-restore -p:SkipBpmnIoAssetBuild=true -m:1 --disable-build-servers` meldete 0 Warnungen und 0 Fehler.
- [ADR 003](../decisions/003-n8n-import.md) enthält alle sieben Entscheidungen, ihre Begründungen und Alternativen.

| ID | Ziel | Gemessen und belegt | Status |
|---|---|---|---|
| N0-1 | 9 Befunde und 3 historische Verhaltenstests | 9 Beobachtungen oben, 3/3 Charakterisierungen reproduziert | lokal geprüft |
| N0-2 | 7 Entscheidungen | 7/7 mit Alternative und Begründung in ADR 003 | dokumentiert |
| N0-3 | Build und schnelle Suite der Ausgangsrevision | Release-Build 0 Warnungen / 0 Fehler. CI-safe-Schritt aus `.github/workflows/ci.yml` unverändert mit `DOTNET_PROCESSOR_COUNT=4` ausgeführt. 2.939 Fälle, davon 2.931 bestanden, 8 übersprungen, 0 fehlgeschlagen (5 min 37 s). | lokal getestet |
| N0-4 | Laufzeitgrenzen | 10/10 Fälle in `N8nRuntimeCapabilityTests` bestanden. Dauer bis zur Fälligkeit für Minuten/Stunden/Tage geprüft. Catch mit PT0S, R/PT0S und R3/PT0S erzeugt jeweils einen Job und schließt genau einmal ab. Cron im Catch wird abgewiesen. Beim manuellen Start mit wiederkehrender Timerdefinition entstand kein periodischer Job. Der Elternprozess konnte einen als BPMN gespeicherten n8n-Import über den Schlüssel aufrufen. | lokal getestet |
| N0-5 | Projektgrenze | Direkte Projektverweise und Layoutimplementierung geprüft, keine Engine-Änderung erforderlich | lokal geprüft |

Die zehn neuen Proben liefen getrennt von der unveränderten Baseline mit `dotnet test --project tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Debug --no-build --no-restore --filter-class VertexBPMN.Tests.Acceptance.N8nRuntimeCapabilityTests` nach dem Build des Testprojekts. Das erste Release-Testartefakt war bereits vor Aufnahme dieser Tests gebaut und enthielt die Klasse noch nicht. Der separate Debug-Build ist der Nachweis für die zehn Fälle.

**Nächster Schritt.** In N1 die Typauswahl und ID-Vergabe korrigieren, vollständige IF-Übersetzung an die belegten Versionen binden sowie Grenzen, Berichte und Secret-Hygiene durch die öffentlichen Einstiegspunkte prüfen.
