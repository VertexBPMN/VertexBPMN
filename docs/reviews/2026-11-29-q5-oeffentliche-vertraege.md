# Q5 · Öffentliche Verträge auf .NET 11

## Prüfumgebung

Der Verbraucher lädt `VertexBPMN.Sdk` 2.0.0 für `net11.0` aus dem lokalen Paketbestand der verifizierten NuGet.org-Installation. Er spricht mit einem separat veröffentlichten Kestrel-Prozess. Der Prozess verwendet frische SQLite-Datenbanken, eine nur für den Lauf erzeugte JWT-Signatur und zwei Loopback-Ports für HTTP/1.1 und HTTP/2. Die CLI verwendet eine eigene eingebettete Engine. Der Paketnachweis für beide Zielframeworks des SDK steht im [Releasebericht](2026-11-28-dotnet11-abnahme.md#nachtrag-zur-paketabnahme-am-29-november-2026).

Das Skript kopiert den kleinen Prüfclient in ein neues Arbeitsverzeichnis. Für jeden HTTP-Aufruf sendet der Client denselben Pfad und Inhalt zuerst ohne Bearer-Token und ohne Webhook-Geheimnis. Das Protokoll enthält Pfad, Methode und Status. Beim gRPC-Aufruf folgt der Aufruf mit Bearer-Metadaten auf den anonymen Versuch. Alle Datenbanken und der gestartete Prozess gehören dem jeweiligen lokalen Lauf. Die Prüfausgaben können auf ein separates Datenlaufwerk gelegt werden. [Skript](../../scripts/verify-public-contracts.ps1) · [Prüfclient](../../tests/Fixtures/PublicContracts/Program.cs)

```powershell
./scripts/verify-public-contracts.ps1 -PublishedApi $publishedApiDll -SdkAssembly $nugetSdkDll -WorkDirectory $localEvidenceDirectory
```

**Ergebnis am 29. November 2026.** Der Prüfclient bestand mit .NET 11.0.0 alle elf ausgewählten Familien. Er führte 94 HTTP-Aufrufe jeweils mit und ohne die vorgesehenen Zugangsdaten aus. Hinzu kamen vier Ablehnungen wegen fehlender Mandantenbindung, eine fremde Benutzerabfrage, zehn gRPC-Aufrufpaare und zwei fachliche gRPC-Fehlerfälle. Der Release-Build des Prüfclients meldete null Warnungen und Fehler. Das lokale Laufprotokoll trägt den Namen `q5-final.log`.

## SDK 2.0.0

Die 52 öffentlichen asynchronen Signaturen in `VertexBpmnClient` umfassen 51 Methodennamen. Die Tabelle verwendet die Namen ohne die gemeinsame Endung `Async`. Die beiden Überladungen von `ImportN8nWorkflow` werden einzeln aufgerufen. [Öffentlicher Client](../../src/VertexBPMN.Sdk/VertexBpmnClient.cs) · [Ausführbare Operationen und Assertions](../../tests/Fixtures/PublicContracts/SdkCases.cs)

| Familie und öffentlicher HTTP-Einstieg | Aufgerufene SDK-Methoden | Beobachtetes Fachverhalten |
| --- | --- | --- |
| BPMN, Repository, Runtime, Tasks, visueller Debugger und Testläufe | `GetEngineCapabilities`, `ValidateBpmn`, `DeployProcess`, `ListProcessDefinitions`, `GetProcessDefinition`, `StartProcess`, `ListProcessInstances`, `GetProcessInstance`, `ListTasks`, `ClaimTask`, `GetTaskFormSchema`, `CompleteTask`, `GetRuntimeTrace`, `StartTestRun` | Definition, Geschäftsschlüssel, Formular, Aufgabe und Trace sind über ihre IDs verknüpft. Der typisierte Client schließt eine User Task ohne Formularbindung ab. Eine unbekannte Instanz liefert `null`. |
| Webhooks unter `/api/triggers` | `CreateWorkflowTrigger`, `ListWorkflowTriggers`, `UpdateWorkflowTrigger`, `InvokeWorkflowTrigger`, `DeleteWorkflowTrigger` | Der aktualisierte Trigger startet das gebundene Modell. Nach dem Löschen verschwindet er aus der Liste. Die Auslösung verlangt das Trigger-Geheimnis. |
| Formulare unter `/api/forms` | `CreateForm`, `GetFormRevision`, `ListFormRevisions` | Erzeugte ID, Version und eingefrorener Inhalt stimmen beim Wiederlesen überein. |
| Credentials, Konnektoren und Vorlagen | `CreateCredential`, `RotateCredentialSecret`, `ListCredentials`, `CreateConnector`, `ListConnectors`, `TestConnector`, `ListConnectorTemplates` | Die Rotation über `POST /api/credentials/{id}/rotate` funktioniert mit dem veröffentlichten SDK. Die Konfigurationsprüfung meldet den gebundenen Credential-Datensatz und einen gültigen Endpunkt. Die Anbindung realer Fremddienste ist Gegenstand von Q3. |
| DMN unter `/api/decision` | `DeployDmn`, `EvaluateDecision` | Das deployte Literal `2 + 3` liefert den Wert 5. |
| CMMN unter `/api/case-definitions` | `DeployCmmn`, `StartCase`, `TriggerCaseEvent`, `UpdateCaseFileItem`, `ActivateDiscretionaryItem`, `CompleteCasePlanItem` | Ein Ereignis, eine Änderung des Case File, die Aktivierung eines discretionary item und der Abschluss eines Plan Items wirken auf dieselbe Instanz. |
| Anwendungsentwurf und Freigabe unter `/api/applications` | `CreateApplication`, `GetApplication`, `UpdateApplication`, `GetApplicationRevision`, `CreateApplicationReleaseCandidate`, `GetApplicationReleaseCandidate`, `ReleaseApplication`, `GetApplicationReleasedRevision` | Zwei Revisionen sind unterscheidbar. Der Freigabekandidat verweist auf Revision 2. Die veröffentlichte Fassung lässt sich wiederlesen. |
| Aktivierung unter `/api/applications/{id}/releases` | `PrepareApplicationRelease`, `ActivateApplicationRelease`, `GetApplicationReleaseStatus`, `GetApplicationReleaseActiveStart`, `RollbackApplicationRelease` | Vorbereiten und Aktivieren liefern den erwarteten Zustand und Prozesseinstieg. Nach zwei Aktivierungen schaltet der Rollback auf die ursprüngliche Revisions-ID zurück. |
| n8n unter `/api/import/n8n` | `ImportN8nWorkflow` mit Mandant aus Optionen sowie mit explizitem Mandantenargument | Beide Varianten übersetzen denselben unterstützten Webhook in BPMN mit Startereignis. |

**Formulargebundene Aufgaben.** `CompleteTaskAsync` des Pakets 2.0.0 übermittelt nur die Prozessvariablen. Auch mit gültigem Feldwert lehnt der Server diesen Aufruf bei einer formulargebundenen Aufgabe mit HTTP 400 ab. Für den direkten REST-Abschluss liest der Client den Aufgaben-Snapshot nach der Übernahme über `GET /api/task?processInstanceId=…`. Er sendet die gelesene `expectedRevision`, den `formSchemaHash` und die validierten `variables` an `POST /api/task/{id}/complete`, zusammen mit einem eindeutigen Header `Idempotency-Key`. Der Vertrag prüft HTTP 204 und den danach erreichten Prozesszustand. [Abschlussprüfung der Runtime](../../src/VertexBPMN.Engine/Execution/PersistentProcessExecutionRuntime.Completion.cs)

## CLI

Der separate CLI-Nachweis ordnet die Befehle ihrem Einstiegspunkt in der installierten Anwendung zu und weist Ausgangsdaten, Exitcodes und persistente Effekte pro Befehlsfamilie aus. [CLI-Vertragsprüfung](2026-11-29-public-cli-vertraege.md)

## Identitätsressourcen

| Öffentlicher Pfad | Aufgerufene Operationen und Abgrenzung |
| --- | --- |
| `/api/vertex/user` | Anlegen, Liste, Einzelabfrage, aktualisieren und löschen. Eine fremde Leseridentität erhält bei der Einzelabfrage HTTP 404. Der gelöschte Datensatz liefert ebenfalls 404. |
| `/api/vertex/group` | Anlegen, Liste, Einzelabfrage, Mitglied hinzufügen und Mitglied entfernen. |
| `/api/vertex/authorization` | Berechtigung für Benutzer und Gruppe anlegen, auflisten und löschen. |
| `/api/tenant` | Mandant anlegen, auflisten, ändern, erneut lesen und löschen. |
| `/api/identity` | Administratoren können Mandanten auflisten. `password-management` meldet `external-oidc`. `validate-user` meldet mit HTTP 501 die Delegation der Kennwortprüfung an den externen Identitätsanbieter. |

Das sind 21 verschiedene HTTP-Operationen. Bei den vier Listen für Benutzer, Gruppen, Berechtigungen und Mandanten wird ein gültiger ReadOnly-Token ohne Mandantenbindung mit HTTP 403 abgelehnt. Drei Controller verwenden dafür die vorhandene Richtlinie `TenantReadOnly`. Der Umfang bezieht sich auf die aufgeführten Camunda-orientierten Ressourcen. [HTTP-Verträge](../../tests/Fixtures/PublicContracts/IdentityAndGrpc.cs)

## gRPC und JSON-RPC

| Öffentlicher gRPC-Dienst | Aufgerufene Methoden |
| --- | --- |
| `VertexBPMNService` | `RegisterCmmnModel`, `ExecuteCase`, `TriggerUserEvent`, `UpdateCaseFileItem`, `GenerateAdHocSubprocess` |
| `VertexBPMNMCPService` (Managed Case Processing) | `ExecuteCase`, `TriggerUserEvent`, `UpdateCaseFileItem`, `GenerateAdHocSubprocess`, `GetHistoricalContext` |

Alle zehn Methoden werden über HTTP/2 ausgeführt. Die zwei gestarteten Instanzen haben unterschiedliche IDs. Die History der zweiten enthält die gespeicherte Case-File-Änderung und ausschließlich ihre eigene Instanz-ID. Jeder anonyme Aufruf endet mit gRPC-Status `Unauthenticated`. Ein leerer Modellschlüssel liefert `InvalidArgument`, die History einer unbekannten Instanz liefert `NotFound`. Das lokale Transportprofil verwendet h2c. [CMMN-Protokoll](../../src/VertexBPMN.Api/Protos/vertexbpmn.proto) · [Managed-Case-Protokoll](../../src/VertexBPMN.Api/Protos/vertexbpmn_mcp.proto) · [Prüfclient](../../tests/Fixtures/PublicContracts/IdentityAndGrpc.cs)

Der eigenständige JSON-RPC-Adapter stellt fünf Methoden bereit. `bpmn.listProcesses`, `bpmn.startInstance`, `bpmn.getInstanceState`, `bpmn.sendInstanceEvent` und `bpmn.instanceEvent` gehören zur Transport- und Runtime-Abnahme in A1. [Adapter](../../src/VertexBPMN.Integration/McpAdapter/McpServer.cs) · [Maßnahmenplan](2026-11-29-dotnet11-massnahmenplan.md)

## Normumfang

Dieser Vertragslauf umfasst die in den Fixtures definierten BPMN-, DMN- und CMMN-Modelle. Die separate Normabnahme dokumentiert 3.391 bestandene Level-2/3-Fälle des DMN-TCK an Revision `20274cd2ba9cad805db6114f331c743f4b2603a1`, 20 ausgewählte ausführbare MIWG-Modelle und die Ablehnung fehlender Abhängigkeiten. Für CMMN umfasst dieser Lauf den oben beschriebenen Lifecycle eines Modells mit Event Listener, Case File, Human Task und discretionary item. [Norm- und Runtime-Nachweis](2026-11-28-dotnet11-abnahme.md)

## n8n-Import im Featurebranch vom 2. Dezember 2026

Beide SDK-Überladungen verwenden weiterhin POST auf `/api/import/n8n`. Die Antwort enthält `bpmnXml` und `report`. Für jeden Eintrag bleiben `nodeName`, `nodeType`, `disposition` und `message` erhalten. Das zusätzliche optionale Stringfeld `code` identifiziert die Meldung unabhängig von ihrem Text. Der vierparametrige Berichtskonstruktor wird weiter unterstützt. Ältere Serverantworten werden mit `Code == null` gelesen. Die OpenAPI-Änderung beschränkt sich auf diese Eigenschaft. Die Tests im Checkout verwenden den SDK-Projektstand. [Vertragsprüfung](../../tests/VertexBPMN.Tests/Integration/Api/N8nPublicContractTests.cs)
