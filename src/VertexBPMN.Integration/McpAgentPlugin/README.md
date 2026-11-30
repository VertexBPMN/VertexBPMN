# HTTP-Agenten im Plug-in-Host

Der API-Host lädt die freigegebene, signierte Assembly `VertexBPMN.McpAgentPlugin.dll`. Der Konfigurationswert `agentsConfigPath` bezeichnet die JSON-Datei mit den zugelassenen Agenten. Der Client wählt den symbolischen Namen. Der Betreiber legt den Zielendpunkt fest. [Vertrauenskonfiguration](../../../docs/runbooks/trusted-plugins.md)

```json
{
  "agents": [
    { "name": "classification", "type": "REST", "url": "https://agent.example/jobs" }
  ]
}
```

Ein authentisierter ProcessManager oder Admin kann `POST /api/plugins/execute/vertexbpmn-mcp-agent-plugin/ExecuteAsync` mit folgendem Inhalt aufrufen.

```json
{
  "parameters": [{
    "configuration": { "agentName": "classification" },
    "variables": { "documentId": "document-42" }
  }]
}
```

Der Agent erhält die Variablen als JSON per POST. Eine direkte erfolgreiche JSON-Antwort liefert das Ergebnis. Ein asynchroner Agent antwortet mit HTTP 202, einem gleichursprünglichen `Location`-Header und einem JSON-Objekt wie `{"correlationId":"remote-42"}`. Bei einer Abfrage dieses Statusendpunkts bedeutet HTTP 202, dass der Auftrag läuft. HTTP 200 beendet ihn mit dem zugehörigen Ergebnis, beispielsweise `{"correlationId":"remote-42","result":"accepted"}`. Eine abweichende Korrelation gilt als Fehler. Der Client wiederholt den initialen POST bei Fehlern nicht automatisch.

Das Plug-in wartet innerhalb der Hostoperation auf die Antwort. Beim direkten .NET-Aufruf liefert `CallAgentAsync` für einen angenommenen Auftrag ein neu erzeugtes, einmalig nutzbares Ticket. Der Aufrufer übergibt dessen `correlationId` an `WaitForAgentResponseAsync` derselben Hostinstanz. Der Transport begrenzt laufende oder ausstehende Aufträge auf 128, Antwortinhalte auf 1 MiB und die Wartezeit ab Annahme auf 30 Sekunden. Standardmäßig liegen 250 ms zwischen Statusabfragen. Abbruch, Timeout, Verbrauch und Entladen geben die Zuordnung frei. Tickets gelten pro Hostprozess und werden bei einem Neustart verworfen.

Die lokale Abnahme ruft das signierte Plug-in über die veröffentlichte API auf. Zwei überlappende Aufträge erhalten die Ergebnisse in umgekehrter Reihenfolge von einem echten Loopback-HTTP-Agenten.

```powershell
./scripts/verify-published-plugin.ps1 -PublishedApi D:/qualification/plugin-api/VertexBPMN.Api.dll -AgentPlugin D:/qualification/agent/VertexBPMN.McpAgentPlugin.dll -WorkDirectory D:/qualification/plugin-runs
```
