# Studio-Abnahme der KI-Prozessmodellierung

## Änderungen

Die Seite `AiModeling.razor` unter `/ki-entwurf` verwendet den typisierten SDK-Client mit dem angemeldeten Studio-Benutzer. Nach dem Erzeugen steht die Entwurfs-ID in der URL. Der separate bpmn-js-Viewer zeigt die gespeicherte Revision. Die Aktion „Im Modeler öffnen“ lädt dieselbe Revision im vorhandenen Editor. Freigabe und Bereitstellung laufen über die revisionsgebundenen Aktionen der Modeling-API.

Die Implementierung betrifft die Navigation, den BPMN-Modeler, `BpmnViewerSurface`, den JavaScript-Wrapper `bpmn-viewer.js` sowie die API- und Studio-Clientregistrierung. Die Szenarien in `tests/VertexBPMN.Studio.UiTests/ModelingStudioTests*.cs` starten Chromium, Studio, API und einen deterministischen lokalen Inferenzserver. Die Testumgebung legt sechs SQLite-Dateien in einem temporären Verzeichnis an. Bei Rollenwechsel startet das Studio mit der entsprechenden Testidentität neu.

## Prüfkriterien

| ID | Ziel | Nachweis |
| --- | --- | --- |
| S-1 | Entwurf erzeugen, fünf sichtbare Shapes, Übergabe an den Modeler, Bereitstellung erst nach Freigabe | `InvoiceShowsFiveShapesAndOpensInModeler`, `OnlyApprovedRevisionCanBeDeployed` |
| S-2 | Diagnose markiert das betroffene BPMN-Element | `InvalidAndUnboundModelsShowActionableDiagnostics` prüft den DOM-Marker am Element `check`. |
| S-3 | Deutsche Bedienelemente und Fehlermeldungen | Playwright sucht anhand der gerenderten Beschriftungen. `ModelFailureShowsGermanMessageWithinDeadline` misst die Zeit bis zur tatsächlichen Meldung. |
| S-4 | Lesezugriff ohne Freigaberecht, Flag sperrt Seite und Navigation | `ReadOnlyUserCanViewButCannotApprove`, `FlagOffHidesPageAndNavigation` |
| S-5 | Asset-Pipeline beachtet | Die neuen Markierungen liegen im handgeschriebenen Viewer-Wrapper. Die von den Studio-Buildtargets erzeugten Editor-Bundles sind unverändert. |

Der Browserlauf deckte drei Integrationsfehler auf. Der Browser konnte Eingaben bereits vor dem Start des Blazor-Circuits annehmen. Transportwiederholungen verzögerten die Rückmeldung bei einem Ausfall des lokalen Modells. Außerdem konnte der Editor das Beispieldiagramm initialisieren, während die gespeicherte Revision noch geladen wurde. Die Eingabe wird jetzt erst im interaktiven Renderer freigegeben, die Modellierungsclients verwenden einen einzelnen Transportversuch und beim Öffnen eines Entwurfs wartet der Modeler auf dessen XML.

## Messergebnisse

Der Release-Build der Solution endete mit 0 Warnungen und 0 Fehlern. Der MTP-Befehl aus dem CI-Schritt „Test (CI-safe suite)“ bestand mit 2.879 erfolgreichen Tests, 8 Übersprüngen und 0 Fehlern in 5 min 30,227 s. Der separate Chromium-Lauf mit `VERTEXBPMN_MODELING_BROWSER=1` und `dotnet test --project tests/VertexBPMN.Studio.UiTests/VertexBPMN.Studio.UiTests.csproj -c Release --no-build --no-restore --filter-trait Category=AiModelingBrowser` bestand in 64,452 s. Alle neun Szenarien liefen, darunter die sechs Pflichtfälle. Die drei zusätzlichen Fälle decken eine unbekannte Entwurfs-ID, ein verkleinertes Eingabelimit sowie konkurrierende Tabs ab.

Microsoft.CodeCoverage.Console 18.12 erfasste im realen Studio-Kindprozess 68 von 79 ausführbaren Zeilen der neuen Razor-Seite (86,1 %). Die Prüfung war lokal. Ein externer Inferenzanbieter war nicht beteiligt.
