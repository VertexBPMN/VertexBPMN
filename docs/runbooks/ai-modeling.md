# KI-gestützte BPMN-Modellierung

## Lokale Inferenz

Für den Studiotest mit Qwen2.5-Coder 3B lässt sich das getestete Profil im Repository-Stamm anlegen. Die vier Beispielnachrichten im [Modelfile](../../sdk-examples/ai-modeling/Modelfile) verwenden die Gewichte des Basismodells gemeinsam.

```powershell
ollama pull qwen2.5-coder:3b
ollama create vertexbpmn-coder:3b -f sdk-examples/ai-modeling/Modelfile
$env:AiModeling__Model = 'vertexbpmn-coder:3b'
```

Die API übernimmt die Einstellung beim Start. Im lokalen Studiotest erzeugte dieses Profil den Urlaubsantrag mit einer strukturierten Reparatur. Die Simulation mit `genehmigt = true` durchlief den Kalendereintrag, die Simulation mit `genehmigt = false` die Mitteilung des Ablehnungsgrundes. Beide erreichten das Endereignis. Der Qualitätslauf für den vollständigen Korpus ist unten beschrieben.

Der Textgenerator nutzt einen lokalen Ollama-Dienst mit `POST /api/chat`. Der Betreiber wählt über `AiModeling:Model` ein bereits installiertes Modell aus. Der Standardendpunkt ist `http://127.0.0.1:11434/`. Der Adapter akzeptiert Loopback-Adressen, folgt keinen Weiterleitungen und sendet pro Aufruf eine Systemnachricht und eine getrennte Datennachricht. Er stellt dem Modell keine Werkzeuge bereit.

| Einstellung | Standard | Wirkung |
| --- | --- | --- |
| `AiModeling:Model` | leer | Modellname aus der lokalen Ollama-Installation |
| `AiModeling:OllamaEndpoint` | `http://127.0.0.1:11434/` | Basisadresse der lokalen Inferenz |
| `AiModeling:MaxRepairAttempts` | 3 | Zusätzliche Modellaufrufe nach der ersten Antwort |
| `AiModeling:EnableServiceDecisionRepair` | `false` | Die API kann beim ersten Reparaturversuch für eine numerische Entscheidung einen strukturierten Aufgabenplan vom Modell anfordern. Unterstützt sind automatisierte Schritte und zwei getrennte Endzustände. Die reguläre BPMN-Prüfung bleibt aktiv. |
| `AiModeling:GenerationTimeout` | `00:01:00` | Zeitbudget für Erzeugung und Reparaturen. Bei getrennten Hosts denselben Wert in API und Studio setzen. Studio wartet eine zusätzliche Minute auf Speicherung und Antwort. |
| `AiModeling:MaxDescriptionLength` | 8.000 Zeichen | Obergrenze für die Beschreibung |
| `AiModeling:MaxResponseBytes` | 1 MiB | Obergrenze für die HTTP-Antwort einschließlich JSON |
| `AiModeling:XmlLimits:MaxBytes` | 512 KiB | Budget für BPMN-XML einschließlich erzeugtem Layout |
| `AiModeling:XmlLimits:MaxElements` | 500 | Elementbudget für das Eingabemodell |
| `AiModeling:GenerationsPerHour` | 20 | Gemeinsames Kontingent pro Mandant in einem gleitenden Zeitfenster von einer Stunde |
| `AiModeling:RequireSeparateApprover` | `false` | Bei `true` müssen Ersteller und Freigebender verschiedene Benutzer sein |

Ein erfolgreicher Aufruf liefert einen Entwurf mit Diagramm. Ein Service Task ohne Implementierung bleibt sichtbar und erhält die Diagnose `MODEL-SERVICE-UNBOUND` mit Element-ID. Bei ausgeschöpftem Reparaturbudget lautet das Generierungsergebnis `Invalid`. `MODEL-LLM-UNAVAILABLE` weist auf fehlende lokale Konfiguration, einen Verbindungsfehler oder eine unvollständige Modellantwort hin. `MODEL-LLM-TIMEOUT` bedeutet, dass das Zeitbudget abgelaufen ist.

## Entwürfe und Freigabe

Das Feature-Flag `ai-modeling` ist standardmäßig deaktiviert. Der Zugriff benötigt eine angemeldete Identität mit Benutzerkennung, Mandantenkennung und Rolle. `ReadOnly` darf Entwürfe des eigenen Mandanten lesen und validieren. `ProcessManager` und `Admin` dürfen zusätzlich generieren, zur Freigabe einreichen, freigeben, ablehnen und bereitstellen. Auch bei deaktiviertem Vier-Augen-Prinzip ist ein eigener Freigabeschritt erforderlich.

Beim Einreichen, Freigeben und Bereitstellen prüft der Dienst den Entwurf erneut. Die Aktion bezieht sich auf seine Revision. Bei einem Revisionskonflikt muss der Aufrufer den Entwurf erneut lesen. Ein abgelehnter Entwurf bleibt einsehbar. Das zentrale Audit erhält pro Änderung einen Eintrag mit Benutzer, Mandant, Aktion, Entwurfs-ID, Versionen, Ergebnis sowie Hash und Länge der Beschreibung. Bis zur erfolgreichen Übermittlung bleibt der Eintrag in der Datenbank des Entwurfs gespeichert.

## Zugriff über REST und MCP

Die Modeling-API liegt unter `/api/modeling`. Der SDK-Client `VertexBpmnClient` verwendet dieselben Endpunkte und die konfigurierte Benutzeridentität.

| HTTP | Pfad relativ zu `/api/modeling` | Ergebnis |
| --- | --- | --- |
| POST | `drafts` | Ein Entwurf für die übergebene `description` |
| GET | `drafts/{id}` | XML, Status, Revision und Diagnosen |
| POST | `drafts/{id}/validate` | Aktuelle Diagnosen |
| POST | `drafts/{id}/preview` | XML-Vorschau und hinzugefügte, entfernte oder geänderte IDs für die Liste `operations` |
| POST | `drafts/{id}/request-approval`, `approve`, `reject`, `deploy` | Die Aktion erwartet `revision` im JSON-Body. Freigabe und Bereitstellung sind getrennte Aufrufe. |
| GET | `definitions?offset=0&limit=50` | Metadaten einer Seite des eigenen Mandanten, höchstens 100 Definitionen |
| GET | `definitions/{id}` | Metadaten und exportiertes BPMN-XML |

Der eigenständige Host `src/VertexBPMN.Integration/McpModeling` bietet Streamable HTTP unter `/mcp`. Er benötigt `Mcp:RuntimeApiBaseUrl` sowie die zur Runtime passenden JWT-Einstellungen für Aussteller, Audience und Signaturprüfung. Die API-Adresse muss HTTPS oder lokales HTTP verwenden. Der Host reicht den Bearer-Token des angemeldeten Benutzers an die Runtime weiter. Das Flag wird auf jeder MCP-Anfrage geprüft. Eine deaktivierte Modellierung liefert HTTP 503.

Der MCP-Client kann Definitionen auflisten und lesen, Entwürfe erzeugen, validieren, Änderungen als Vorschau ausgeben und eine Revision zur menschlichen Freigabe einreichen. Ein erfolgreicher Werkzeugaufruf zum Einreichen liefert den Status `Validated`.

## AI Modeler im Studio

Bei aktivem Flag erscheint **AI Modeler** (`/ai-modeler`) im Modellierungsmenü. Auf der Seite **Text to BPMN** erzeugt **Generate** aus der Prozessbeschreibung einen Entwurf mit eigener Adresse. Der Viewer zeigt das Diagramm. Über die Element-ID einer Diagnose lässt sich die betroffene Stelle markieren. **Im Modeler öffnen** übernimmt das XML in den vorhandenen BPMN-Modeler. Freigabe und Bereitstellung beziehen sich auf die gespeicherte Entwurfsrevision. Wer den Entwurf prüft, kann seine Adresse direkt öffnen.

Der Browser-Test startet einen lokalen HTTP-Dummy für Ollama, die API und das Studio. Die SQLite-Dateien gehören zum temporären Testverzeichnis. Nach dem Release-Build startet der gesonderte Lauf mit diesen Befehlen:

```powershell
$env:VERTEXBPMN_MODELING_BROWSER = '1'
dotnet test --project tests/VertexBPMN.Studio.UiTests/VertexBPMN.Studio.UiTests.csproj -c Release --no-build --no-restore --filter-trait Category=AiModelingBrowser
```

## Qualitätsmessung mit lokalem Sprachmodell

Das feste [Qualitätsset](../../tests/VertexBPMN.Tests/TestData/Modeling/quality-v1.json) umfasst zehn deutsche und fünf englische Beschreibungen. Der CI-Test verwendet vorbereitete Modellantworten, prüft die komplette Generierungspipeline sowie die Struktur des Ergebnisses. Die Rechnungsfreigabe wird zusätzlich mit Beträgen unmittelbar an und über der Freigabeschwelle durchlaufen.

Der optionale Test `LocalOllamaQualifiesOnFixedCorpus` verwendet dieselben Beschreibungen mit dem tatsächlich installierten Modell. Nach einem erfolgreichen Release-Build im Repository-Stamm:

```powershell
$env:VERTEX_MODELING_OLLAMA_MODEL = '<installierter Modellname>'
dotnet test --project tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore --filter-trait Category=AiModelingLocalLlm
```

Der Runner erfasst Modellname, Prozessorarchitektur, Prozessorzahl, Ergebnis je Fall, Reparaturzahl und Dauer. Für einen ausführlichen lokalen Bericht kann der xUnit-Runner direkt mit `-method VertexBPMN.Tests.Modeling.ProcessDraftGeneratorTests.LocalOllamaQualifiesOnFixedCorpus -showLiveOutput` gestartet werden. Mindestens 12 der 15 Fälle müssen die Ausführungs- und Strukturprüfung bestehen. Beim Nearest-Rank-P95 über 15 Messungen darf der längste Lauf 60 Sekunden dauern.
## Eine Änderung prüfen und übernehmen

Im Studio öffnet der Prozessverantwortliche den gespeicherten Entwurf und trägt unter „Änderungswunsch“ beispielsweise „Freigabegrenze von 1.000 € auf 5.000 € ändern“ ein. „Änderung vorschlagen“ zeigt die betroffenen IDs, Bedingungen und Diagnosen. „Vorschlag verwerfen“ lässt die gespeicherte Revision unverändert. „Änderung bestätigen“ erzeugt die nächste Entwurfsrevision. Erst danach kann diese zur Freigabe eingereicht werden.

Die entsprechenden SDK-Methoden heißen `ProposeModelingChangeAsync` und `ConfirmModelingChangeAsync`. Die Bestätigung gilt 15 Minuten und ist an Mandant, Benutzer, Entwurf und Revision gebunden. Nach einem Revisionskonflikt muss der Benutzer den Entwurf neu laden und eine neue Vorschau prüfen. Ein Vorschlag verbraucht eine Anforderung aus dem stündlichen Generierungskontingent. Prozessbeschreibung und Änderungswunsch werden nicht protokolliert.

„Modell analysieren“ bzw. `AnalyzeModelingDraftAsync` steht auch mit Leseberechtigung zur Verfügung. Die Regeln prüfen erreichbare Endereignisse, Fehlerbehandlung an Serviceaufgaben und Entscheidungszweige. Ein gleicher Bedingungstext auf mehreren Zweigen wird als mehrdeutig gemeldet. Die Analyse ruft kein Sprachmodell auf und verändert die Revision nicht.
## Engine im eigenen ASP.NET-Core-Prozess

Im Repository-Stamm startet `dotnet run --project sdk-examples/EmbeddedWorkflow -c Release -- --once` den Beispielhost, führt Start, manuelle Freigabe und Ende aus, gibt den Instanzstatus aus und beendet den Host. Ohne `--once` bleibt der Host bis zum Beenden über Strg+C auf einer Loopback-Adresse erreichbar. Er erstellt seine SQLite-Dateien in einem neuen temporären Verzeichnis und räumt sie beim regulären Beenden auf.

Der Inspector liefert unter `GET /api/inspector/process-instance/{id}/state` das Definitions-XML und separat das Objekt `nodeStates`. Die Schlüssel sind BPMN-Knoten-IDs. Aktive Zweige haben Vorrang bei wiederholt besuchten Elementen. `Open` bezeichnet einen bislang unbesuchten Knoten einer vollständig erfassten Instanz. Bei älteren Instanzen ohne Besuchsnachweise erscheint für solche Knoten `Unknown`.

Bei einer Unterbrechung weist der Inspector einen abgebrochenen Wartezustand als `Cancelled` aus. Das gilt beispielsweise für einen lang laufenden Timer oder einen externen Service Task, den ein Boundary-Ereignis unterbricht. Ein regulär ausgelöstes Ereignis wird als `Completed` angezeigt.

## Kompakte Generierung auf CPU-Instanzen

Mit `AiModeling:EnableAutomationGraph=true` liefert das zugeordnete Modell Aufgaben, Ereignisse und Sequenzflüsse als kompakten JSON-Graphen. Der Dienst erzeugt daraus BPMN und Diagrammkoordinaten und verwendet die reguläre Struktur- und Semantikprüfung. Die Option ist standardmäßig deaktiviert. Die bereits konfigurierte numerische Entscheidungsreparatur steht nach einem ungültigen ersten Modellversuch weiterhin zur Verfügung.

Der Modus unterstützt E-Mail-Eingänge sowie tägliche und wöchentliche Starts zu einer festen Uhrzeit. Die beschriebene Ortszeit gehört in die Beschriftung. Die tatsächliche Scheduler-Zeitzone, Connectoren und Zustellzeiten sind vor einem Betrieb separat zu konfigurieren und zu prüfen. Entwürfe mit ungebundenen Service Tasks benötigen weiterhin eine fachliche Implementierung.

Das lokale Profil entsteht mit `ollama create vertexbpmn-graph:3b -f sdk-examples/ai-modeling/Modelfile.graph` aus bereits installierten Qwen-Gewichten. In Studio die Modellkennung der Generierungsverbindung auf `vertexbpmn-graph:3b` setzen. Das Profil enthält zwei fachfremde Formatbeispiele. Fehlende Bedingungen eines bestehenden Gateways kann der Generator in einem gezielten Modellaufruf nachliefern lassen. Die vorhandenen Zielknoten und alle anderen Flüsse bleiben dabei erhalten.

## Veröffentlichte Beispiele im BPMN-Editor testen

Ein Betreiber kann einen Entwurf für einen Mandanten an eine feste, separat bereitgestellte Testdefinition binden. Dazu in der API-Konfiguration unter `Playground:ExampleTestRuns:{Mandanten-GUID}:{Entwurfs-GUID}` den Wert `DefinitionId` auf die GUID dieser Prozessversion setzen. `Variables` enthält die synthetischen Startvariablen als JSON-Objekt in einem String. Beide GUIDs im Konfigurationspfad folgen dem Format mit Bindestrichen. Für einen Test ohne externe Aufrufe eine Definition mit lokalen Ersatzaufgaben bereitstellen.

Im BPMN-Editor startet **Test runs → Run example test** diese Version mit den angezeigten Variablen. Der Benutzer benötigt die Rolle für Prozessverwaltung im betreffenden Mandanten. Der Editor zeigt die Instanz-ID und den Laufzeitstatus an. Änderungen am Diagramm durchlaufen die reguläre Entwurfsfreigabe.
