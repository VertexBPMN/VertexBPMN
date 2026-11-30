# VertexBPMN MCP-Adapter betreiben

Der eigenständige Host übersetzt fünf BPMN-Methoden von JSON-RPC in Aufrufe an die persistente VertexBPMN-API. Für Anwendungen stehen `POST /mcp/jsonrpc` und der WebSocket-Endpunkt `/mcp/ws` zur Verfügung. Die zwei CMMN-gRPC-Dienste laufen im API-Host. [CMMN-Protokoll](../../src/VertexBPMN.Api/Protos/vertexbpmn.proto) · [Managed Case Processing](../../src/VertexBPMN.Api/Protos/vertexbpmn_mcp.proto)

## Einrichtung

Die Runtime-API und der Adapter benötigen eine gemeinsame Vertrauenskonfiguration für Zugriffstokens. Die folgende Konfiguration verwendet Beispieladressen. Die Runtime-Basisadresse schließt einen gegebenenfalls konfigurierten API-`PathBase` ein. Für einen lokalen Runtime-Aufruf wird HTTP auf einer Loopback-Adresse akzeptiert. Den extern erreichbaren Adapter über HTTPS/WSS bereitstellen.

```json
{
  "Jwt": {
    "Authority": "https://login.example.org/realms/vertex",
    "Audience": "vertexbpmn-api"
  },
  "Mcp": {
    "RuntimeApiBaseUrl": "https://runtime.example.org/"
  }
}
```

Die Werte lassen sich über `Jwt__Authority`, `Jwt__Audience` und `Mcp__RuntimeApiBaseUrl` setzen. Für lokale Tests mit eigener signierter Identität unterstützen beide Hosts alternativ `Jwt__Issuer` und ein gemeinsames `Jwt__SecretKey` mit mindestens 32 UTF-8-Bytes. Der Test-Issuer setzt für dieses Profil dieselbe Rolle sowohl im Claim `roles` für den Adapter als auch im Rollenclaim `ClaimTypes.Role` für die Runtime-API. Ein temporär erzeugter Testschlüssel gehört in die Prozessumgebung. Aus dem Repository-Stamm startet der Adapter mit folgendem Befehl.

```sh
dotnet run --project src/VertexBPMN.Integration/McpAdapter/VertexBPMN.McpAdapter.csproj
```

## Identität und Methoden

HTTP-Anfragen und der WebSocket-Handshake verwenden `Authorization: Bearer <access-token>`. Das geprüfte Token benötigt genau einen nicht leeren `sub`, genau einen nicht leeren `tenant_id` sowie eine zulässige Rolle im Claim `roles`. Ohne gültige Identität antwortet der Host mit HTTP 401. Eine Identität ohne Zugriffsrolle erhält HTTP 403. Ein über WebSocket verbundener Client authentifiziert sich beim Ablauf des Tokens erneut durch einen neuen Handshake.

| Methode | Zulässige Rolle | Wirkung |
| --- | --- | --- |
| `bpmn.listProcesses` | ReadOnly, ProcessManager, Admin | Definitionen des eigenen Mandanten lesen |
| `bpmn.startInstance` | ProcessManager, Admin | Prozess über `processKey` starten |
| `bpmn.getInstanceState` | ReadOnly, ProcessManager, Admin | Zustand über `instanceId` lesen |
| `bpmn.instanceEvent` | ReadOnly, ProcessManager, Admin | Ereignisse einer Instanz abfragen. Über WebSocket folgt auf die Bestätigung ein Stream. |
| `bpmn.sendInstanceEvent` | ProcessManager, Admin | Eine wartende BPMN-Nachricht der eigenen Instanz über den in `type` angegebenen Namen korrelieren |

Der Adapter verwendet auch für Admin-Aufrufe den Mandanten des Tokens. Er sendet die Anmeldedaten ausschließlich an die konfigurierte Runtime-Adresse und folgt keinen Weiterleitungen. HTTP-Anfragen und WebSocket-Textnachrichten dürfen bis zu 256 KiB JSON enthalten. Fragmentierte WebSocket-Textnachrichten werden zusammengesetzt. Der .NET-Client akzeptiert je empfangener Ereignisnachricht bis zu 1 MiB. Der Adapter begrenzt die gepufferte Antwort je Runtime-Aufruf auf 8 MiB. Bei HTTP liefert `bpmn.instanceEvent` die Felder `result.events` und `result.nextCursor` mit bis zu 64 Historieneinträgen pro Seite. Der nächste Aufruf übergibt den Cursor in `params.after`. Bei einem ungültig gewordenen Cursor (RPC-Fehler `-32009`) beginnt der Client neu. Der WebSocket-Stream kann nach einer Änderung der Historie Einträge erneut liefern. Konsumenten können sie anhand der stabilen Ereignis-ID erkennen. Jede Verbindung hält höchstens ein aktives Ereignisabonnement. Ein neues erfolgreiches Abonnement ersetzt das bisherige.

```http
POST /mcp/jsonrpc HTTP/1.1
Authorization: Bearer <access-token>
Content-Type: application/json

{"jsonrpc":"2.0","id":1,"method":"bpmn.listProcesses"}
```
