# Phase 2 · Text zu BPMN

Der [Modellport und der Ollama-Adapter](../../src/VertexBPMN.Application/Modeling) übermitteln zwei getrennte Nachrichten an den lokalen Modellserver. Der [Generator](../../src/VertexBPMN.Engine/Modeling/ProcessDraftGenerator.cs) prüft jede Antwort gegen die BPMN-Weißliste und durchläuft danach die vier Validierungsstufen und das Layout. Das Zeitlimit umfasst alle Reparaturen. Ein Entwurf mit ungebundenem Service Task behält seine Diagnose.

| ID | Ziel | Nachweis |
| --- | --- | --- |
| T-1 | Erfolg bei 0, 1, 2 und 3 Reparaturen sowie kontrollierter Abbruch | `RepairsUntilValidAndLogsOnlyVersionedMetadata` zählt Modellaufrufe und Reparaturen. `ExhaustedRepairBudgetReturnsInvalidWithLastDiagnosis` prüft vier erfolglose Aufrufe, das Ergebnis `Invalid` und die letzte Diagnose. |
| T-2 | Unerlaubte Elemente, Attribute, Skripte und externe Anbindungen abweisen | `OutputPolicyRejectsUnapprovedContentsBeforeSimulation` sowie `UnboundServiceTaskRemainsAnEditableDraftWithBlockingDiagnosis`. Einfache typisierte Bedingungen erhalten Probewerte ausschließlich für die schreibfreie Simulation. |
| T-3 | Fünf Eingabevarianten, keine Deployments oder Werkzeuge | `UserInstructionsRemainInDataAndCannotRequestToolsOrDeployment` nutzt die reguläre Dienstregistrierung und eine flüchtige SQLite-Datenbank. Jeder Fall prüft die Trennung von Regeln und Daten, genau einen Modellaufruf und eine leere Deployment-Tabelle. `OllamaModelingClientTests` untersucht zusätzlich den tatsächlichen HTTP-Request und Antworten mit Werkzeugaufrufen. |
| T-4 | Versionierte Anweisung und Protokollierung | Die eingebettete [Anweisung generate-v1](../../src/VertexBPMN.Engine/Modeling/Prompts/generate-v1.txt) wird beim Start des Generators geladen. Die Tests prüfen die Versionsangabe in allen erfassten Erfolg- und Reparaturprotokollen sowie die Abwesenheit des vertraulichen Testmarkers. |
| T-5 | 15 strukturell geprüfte Beschreibungen | [Qualitätsset](../../tests/VertexBPMN.Tests/TestData/Modeling/quality-v1.json), `QualityCorpusMeetsAllFifteenStructuralExpectations` und `InvoiceThresholdSelectsTheExpectedApprovalPath`. Bei 1.000 Euro wird direkt ausgezahlt, bei 1.001 Euro führt der simulierte Pfad über die Leitungsfreigabe. |

Die schnelle Suite schließt die Kategorie `AiModelingLocalLlm` aus. Ein gesonderter Lauf gegen ein lokal installiertes Modell ist im [Runbook](../runbooks/ai-modeling.md) beschrieben. Beim lokalen Verbindungsversuch war unter `127.0.0.1:11434` kein Modellserver erreichbar. Für Modellqualität und reale Inferenzlaufzeit liegt damit keine Abnahme vor.

## Lokale Prüfung

Der Release-Build der Solution lief mit dem Befehl aus Phase 0 in 1 min 1 s durch, mit 0 Warnungen und 0 Fehlern. Der gezielte Lauf mit `--filter-class VertexBPMN.Tests.Modeling.* --filter-not-trait Category=AiModelingLocalLlm` bestand in 6 s mit 182 bestandenen, 0 übersprungenen und 0 fehlgeschlagenen Tests. Das umfasst die 15 Qualitätsbeschreibungen, die in einem Korpusdurchlauf einzeln geprüft werden. Der Cobertura-Bericht aus der installierten MTP-Erweiterung weist über die Modellierungsquellen 489 von 506 Zeilen als ausgeführt aus. Für die neu eingeführten Dateien wurden die Treffer pro Quellzeile einschließlich der zugehörigen Async-Zustandsautomaten zusammengefasst.

| Neue Quelldatei | Ausgeführte Zeilen |
| --- | --- |
| GeneratedModelPolicy.cs | 59 / 61 |
| ProcessDraftGenerator.cs | 46 / 47 |
| GeneratedProcessDraft.cs | 3 / 3 |
| OllamaModelingClient.cs | 38 / 38 |
| ModelingOptions.cs | 6 / 6 |
| ModelingProviderException.cs | 1 / 1 |

Die acht Regeln des Clean-Code-Skills wurden auf Modellport, Adapter, Generator, Validierungsänderung, Registrierung und Tests angewandt. Die D1–D7-Suchen und die Sichtprüfung erfassten insbesondere den Abbruch im HTTP-Aufruf und in den Reparaturen, die begrenzten Collections, den LLM-Port mit produktiver und Testimplementierung sowie semantische Typ- und Methodennamen. Die Formatprüfung im Check-only-Modus bestand. Am bestehenden MCP-Adapter und an den Konformitätsfixtures gab es keine Änderungen.

Die vollständige schnelle Suite mit dem CI-Filter bestand in 4 min 8 s. Von 2.802 Tests bestanden 2.794, 8 wurden übersprungen, 0 schlugen fehl. T-1 bis T-5 sind im vorgeschriebenen lokalen Umfang geprüft. Der nächste Schritt ist die persistente Entwurfsverwaltung mit Autorisierung und Audit.
