# KI-Prozessmodellierung – API, SDK und MCP

## Änderungen

`ModelingController` bedient den Entwurfslebenszyklus. `ModelingQueriesController` liefert die Vorschau sowie Definitionen des angemeldeten Mandanten. Der SDK-Client und die API teilen die Datentypen in `src/VertexBPMN.Sdk/Modeling`. Der Abruf einer Definitionsliste lädt nur Metadaten. Die Einzelabfrage verwendet die bestehende Exportredaktion.

`src/VertexBPMN.Integration/McpModeling` enthält den Streamable-HTTP-Host mit dem im ADR festgelegten Paket `ModelContextProtocol.AspNetCore` 2.4.0. Der Host verwendet die JWT-Prüfung der API, den vorhandenen OIDC-Claims-Normalisierer und dieselben SDK-Methoden wie ein externer .NET-Client. Der bestehende Adapter und seine Tests haben keine Änderungen.

## Lokale Abnahme

| ID | Zielwert | Gemessen und belegt |
| --- | --- | --- |
| A-1 | REST-Erfolg und -Fehler je Endpunkt, additive OpenAPI-Änderung | 10 neue Pfade, 8 neue Schemas. Alle 226 bisherigen Pfade und 236 bisherigen Schemas stimmen mit der laufenden API überein. `TypedSdkExercisesEverySuccessfulRestContract`, die 10 Fälle in `RestErrorsReachSdkWithExpectedStatus` und der Snapshot-Test decken die Verträge ab. |
| A-2 | Integrationstest je SDK-Methode | Die 10 Methoden liefen gegen die echte API auf Kestrel mit temporärem SQLite. Sie umfassen Einreichen, menschliche Freigabe und explizites Deployment. Auch der wieder gelesene XML-Inhalt, die Vorschau ohne Speicherung und die Mandantentrennung wurden geprüft. |
| M-1 | Initialisierung, 6 Werkzeuge mit Schema, Erfolg und Fehler | Der offizielle SDK-Client initialisierte die Verbindung und fand genau die sechs erwarteten Werkzeuge. Vier trugen den Nur-Lesen-Hinweis. Das Anfordern einer unbekannten Definition lieferte einen Werkzeugfehler. `McpNegotiatesSixTypedToolsAndReturnsToolErrors` |
| M-2 | 6 Werkzeuge × 4 Identitäten | Alle 24 Fälle in `McpEnforcesAuthorizationForEveryTool` bestanden. Für drei Rollen liefen echte Aufrufe über MCP, SDK und API. Anonyme Aufrufe erreichten bei allen sechs Werkzeugnamen HTTP 401. |
| M-3 | Bestehender Adapter unverändert, schnelle Suite grün | CI-Befehl unverändert mit den vorgesehenen Ausschlüssen. 2.879 bestanden, 8 übersprungen, 0 fehlgeschlagen in 5 min 42,674 s. |
| D-5 | API und MCP bei deaktiviertem Flag gesperrt | Die API lieferte HTTP 503 mit `application/problem+json` und `MODEL-FLAG-OFF`. Der MCP-Client konnte keine Sitzung initialisieren. `DisabledFeatureReturnsProblemDetailsAndBlocksMcpHandshake` |

Der Release-Build der Solution endete mit 0 Warnungen und 0 Fehlern. Der gezielte MTP-Lauf mit `--filter-class VertexBPMN.Tests.Modeling.* --filter-not-trait Category=AiModelingLocalLlm` bestand mit 267 von 267 Tests. Die Cobertura-Auswertung erfasste 170 von 179 ausführbaren Quellzeilen der neuen API-, SDK-, Engine- und MCP-Klassen. Der niedrigste Einzelwert betrug 90,3 %. Generierter OpenAPI-Code ist aus dieser Auswertung ausgenommen.

Für die Selbstprüfung wurden die geänderten Modellierungsklassen anhand von `dotnet-clean-code-review` geprüft. Der HTTP-Aufruf übernimmt das Abbruchsignal, Authentisierungsheader sind an den jeweiligen Aufruf gebunden, und ungefangene Backend-Fehlertexte gelangen nicht in MCP-Werkzeugfehler. Beide Hosts liefen für die Vertragsprüfung auf Loopback. Eine externe Betriebsabnahme steht aus.
