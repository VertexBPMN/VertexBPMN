# Öffentliche CLI-Verträge von VertexBPMN 2.0.0

Der Treiber prüft das veröffentlichte NuGet-Tool über seinen Systemprozess. Jeder einzelne Aufruf erhält einen eigenen Prozess. Eine interaktive Hilfesitzung prüft zusätzlich den REPL-Einstieg. Das gesamte Profil verwendet laufbezogene SQLite-Datenbanken. Die API führt deren normale Migrationen aus. Namen, Zugangsdaten und Payloads des Trigger- und Credential-Tests bleiben im temporären Lauf. Der JSON-Bericht enthält Fallname, Rückgabecode und Ergebnis. [Vertragstreiber](../../scripts/verify-public-cli-contracts.py)

## Lokale Ergebnisse vom 30. November 2026

Windows 11 und SDK 11.0.100 führten 72 Vertragsfälle mit der unveränderten CLI 2.0.0 sowie sechs Fälle mit der korrigierten Branch-CLI aus. Der Paketlauf lieferte 46-mal Exit 0, viermal Exit 1 und 22-mal Exit 2. Sechs Prozessinstanzen waren in SQLite als abgeschlossen gespeichert. Das frisch von nuget.org installierte Paket hatte den SHA-256-Wert `BF5F3E4DE55631FC076A539A78458595243FD74EDDB591C85713BB2D15796CF9`. [Ausgeführte Fälle und Rückgabecodes](evidence/2026-11-30-public-cli-vertraege.json)

| Funktion | Beobachteter Vertrag |
| --- | --- |
| Kommandozeile und Terminal | Hilfe, unbekannter Befehl, interaktives `help`/`exit` sowie `clear`/`quit` mit echtem Konsolenausgabehandle |
| Modelle und Runtime | BPMN validieren, registrieren, über Datei und gespeicherten Schlüssel ausführen. BPMN, DMN und Formular deployen, normalen und aufgezeichneten Testlauf starten, DMN/CMMN registrieren und CMMN-Datei ausführen |
| Status und Konfiguration | Verteilte Engine, Worker und wartende Tokens abfragen. Worker- und Pending-Abfragen unter Simple ablehnen. Konfiguration in einem Prozess schreiben, in neuen Prozessen lesen, auflisten und entfernen |
| Trigger | Webhook anlegen, aufrufen, deaktivieren, aktivieren und entfernen. Falsches Secret, deaktivierter sowie gelöschter Trigger zurückgewiesen. Polling-Trigger mit Delay-Ausführung und erfolgreichem `poll-now` geprüft |
| Integration | Credentials anlegen, auflisten und rotieren. Fremdmandant zurückgewiesen. Connector mit Credential anlegen und Konfiguration testen, OpenAPI-Operation als Template importieren, n8n-Datei in eine lesbare BPMN-Definition konvertieren |
| Dashboard | Beide Aliasnamen bei erreichbarer API erfolgreich, bei beendeter API klarer Fehler und Exit 1 |

## Lauf wiederholen

Dafür werden ein veröffentlichter Release-Host der API, Python 3.11 oder neuer und das Repository-SDK benötigt. Die Pfade im Beispiel bezeichnen eigene temporäre Arbeitsverzeichnisse. Die NuGet-Konfiguration enthält ausschließlich die Paketquelle nuget.org.

```powershell
Set-Content ./nuget.org.config '<configuration><packageSources><clear/><add key="nuget.org" value="https://api.nuget.org/v3/index.json" protocolVersion="3"/></packageSources></configuration>'
dotnet tool install VertexBPMN.Cli --version 2.0.0 --tool-path ./q5-tool --configfile ./nuget.org.config --no-cache
python ./scripts/verify-public-cli-contracts.py --tool ./q5-tool/vertexbpmn.exe --api ./publish/VertexBPMN.Api.dll --branch-cli ./src/VertexBPMN.Cli/bin/Release/net11.0/VertexBPMN.Cli.dll --report ./cli-contracts.json
```

Das Werkzeug verwendet die eingebettete Engine. Für `dashboard` und `studio` verwendet der Treiber einen echten bereits gestarteten API-Prozess auf einem eigenen Loopback-Port. Er prüft den Aufruf vor und nach dem Beenden der API. Der automatische Browserstart und die Projektstarter sind im Prüfprofil deaktiviert. `connector test` prüft die gespeicherte Konfiguration und den zugeordneten Credential-Verweis. Der Aufruf sendet dafür keine Credentials an den konfigurierten Endpunkt.

## Paket und aktueller Branch

`validate` meldet die fehlerhafte Referenz einer BPMN-Sequenzkante im veröffentlichten Paket über die Konsole und liefert Exit 0. Die korrigierte CLI setzt fachliche Validierungsfehler auf Exit 1. Fehlende Pflichtargumente oder Dateien verwenden Exit 2.

Die paketierte CLI bestätigt `register-dmn` und `register-cmmn` an der Konsole. In beiden Fällen blieb die entsprechende Definition nach Prozessende in der Datenbank aus. Auf dem korrigierten Branch liest der Treiber das registrierte XML bytegenau über eine neue Datenbankverbindung zurück. Die CLI verwendet für DMN das Decision-Repository ohne Mandantenangabe und für CMMN die persistente Case-Runtime im Mandanten `default`. `deploy-dmn` verwendet den eigenständigen Deployment-Vertrag mit explizitem Mandanten.

`execute-case` wird über den Dateieinstieg und den erzeugten verteilten Case-Verlauf belegt. Für einen vollständigen persistenten Case-Lifecycle gelten die separaten Tests der Case-API. [CMMN-Laufzeit](../../src/VertexBPMN.Engine/Execution/PersistentCaseExecutionRuntime.cs)

## n8n-Bericht im Featurebranch vom 2. Dezember 2026

`import-n8n <workflow-json> [output-bpmn] [tenant]` schreibt weiterhin die BPMN-Datei und die bisherige Ergebniszeile. Auf jede bestehende Berichtszeile mit Disposition, Knotennamen und Nachricht folgt bei vorhandenem Code eine zusätzliche, eingerückte Zeile, zum Beispiel `  Code: N8N_MANUAL_START`. Der reguläre erfolgreiche Import liefert weiterhin Exit 0. Die lokale Vertragsprüfung ruft den CLI-Befehl über denselben Dispatcher auf und prüft Ausgabe und BPMN-Datei. [Vertragsprüfung](../../tests/VertexBPMN.Tests/Integration/Api/N8nPublicContractTests.cs)
