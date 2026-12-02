# n8n-Workflows importieren

Im Studio unter **BPMN Modeler → Import n8n** den JSON-Export wählen. Der Bericht zählt Meldungen. Ein Knoten kann mehrere Meldungen auslösen. Er zeigt die Anzahl je Disposition und zu jeder Meldung Knotenname, Typ, Code und Text. Das Diagramm lässt sich bearbeiten und als BPMN speichern. Eine gespeicherte Prozessdefinition entsteht erst beim Deployment.

Die CLI schreibt die BPMN-Datei und druckt denselben Bericht. Bei älteren Serverantworten kann der optionale Code im SDK fehlen.

```text
vertexbpmn import-n8n workflow.json output.bpmn tenant-a
```

Der REST-Einstieg ist `POST /api/import/n8n` mit der Policy `ProcessManager`. Der Body enthält den JSON-Export als String `workflowJson` und optional `tenantId`. Für Benutzer gilt ihr authentifizierter Mandant. Admins können den Zielmandanten angeben, ohne Angabe gilt für sie `default`. Die Antwort enthält `bpmnXml` und `report`. Ungültige Workflows und überschrittene Importgrenzen liefern HTTP 400 mit ProblemDetails.

## Abbildung und Berichtscodes

Die Kurzformen stehen für exakte Typnamen mit dem Präfix `n8n-nodes-base.`. Die Tabelle beschreibt die Standardkonfiguration. Zusätzliche Ausführungsoptionen können auch beim manuellen Start oder bei `noOp` eine manuelle Prüfung erfordern.

| n8n-Knoten | BPMN und Disposition | Berichtscode und Handlung |
|---|---|---|
| manualTrigger | Einfacher Start, Migrated | `N8N_MANUAL_START` |
| webhook | Markierter Start, NeedsReview | `N8N_WEBHOOK_START` oder `N8N_WEBHOOK_SETTINGS`. Empfang, Authentifizierung und Antwort im Zielmandanten einrichten. |
| respondToWebhook | Markierter Service Task, NeedsReview | `N8N_WEBHOOK_RESPONSE`. Synchrone Antwort manuell modellieren. |
| httpRequest | Service Task mit HTTP-Connector, Migrated bei statischer URL und unterstützter Methode | `N8N_HTTP_BOUND`. GET, POST, PUT, PATCH, DELETE und HEAD sind möglich. Abweichende Requestoptionen, dynamische URLs, Benutzerinfo, Query und Fragment ergeben `N8N_HTTP_UNMAPPED`. |
| httpRequest mit Credentials | Service Task, NeedsReview | `N8N_HTTP_CREDENTIAL_LINKED` oder `N8N_HTTP_CREDENTIAL_UNRESOLVED`. Referenz im Zielmandanten und Authentifizierungsschema kontrollieren. Header-, Body- und Authwerte aus sicherer Quelle konfigurieren. |
| if | Exklusives Gateway, Migrated bei vollständigem Filter und genau einem Ziel je Ausgang | `N8N_IF_TRANSLATED` oder `N8N_IF_UNTRANSLATABLE`. Zuordnung der beiden Ausgänge und Standardfluss prüfen. |
| switch | Exklusives Gateway mit priorisierten Regeln und Standardfluss | `N8N_SWITCH_TRANSLATED` oder `N8N_SWITCH_UNTRANSLATABLE`. Unterstützt werden regelbasierte Exporte der Versionen 3, 3.1 und 3.2 mit vollständigen Filtern. Der erste Treffer gewinnt. Fehlende Ziele können die Ausführung beenden. |
| scheduleTrigger, cron, interval | Start, NeedsReview. Ein darstellbares festes Intervall enthält einen ISO-Zyklus. | `N8N_SCHEDULE_REVIEW`. Bekannte Bestandteile der Originalregel stehen im Bericht. Ausdrücke und unbekannte Zeichenketten sind ausgeblendet. Zeitzone, Kalenderregeln und periodische Auslösung separat einrichten und testen. |
| wait | Timer-Catch mit timeDuration, Migrated bei fester Dauer | `N8N_WAIT_DURATION`. Sekunden, Minuten, Stunden und Tage werden bis zur Millisekunde abgebildet. Webhook, Datum oder nicht darstellbare Dauer ergeben eine manuelle Aufgabe mit `N8N_WAIT_REVIEW`. |
| merge | Konvergierendes paralleles Gateway, NeedsReview | `N8N_MERGE_REVIEW`. Die Synchronisation der Tokens und die Zusammenführung der Daten konfigurieren. |
| noOp | Zwischenereignis (Throw) ohne Definition, Migrated | `N8N_NOOP` |
| set | Markierter Service Task, NeedsReview | `N8N_SET_FIELDS`. Der Bericht enthält erkennbare statische Feldnamen. Werte selbst konfigurieren. |
| executeWorkflow | Call Activity | `N8N_CALL_RESOLVED` bei genauer Übereinstimmung mit einem vorhandenen Prozessschlüssel im selben Mandanten. Sonst `N8N_CALL_UNRESOLVED` mit Platzhalter. Ziel und Eingaben auswählen. Der synchrone Import ohne Repository liefert für diesen Typ den Prüfhinweis. |
| code, splitInBatches, errorTrigger | Markierter Service Task, Unsupported | `N8N_CODE_UNSUPPORTED`, `N8N_BATCH_UNSUPPORTED`, `N8N_ERROR_TRIGGER_UNSUPPORTED`. Verhalten fachlich neu modellieren. |
| Unbekannter Typ | Markierter Service Task, Unsupported | `N8N_NODE_UNSUPPORTED` |

Weitere Diagnosen können auch bei erfolgreich abgebildeten Knoten auftreten.

| Code | Prüfung |
|---|---|
| `N8N_CONNECTION_UNMAPPED` | Jede Verbindung über einen anderen Ausgangstyp als `main` separat zuordnen. |
| `N8N_CONNECTION_INPUT` | Der ursprüngliche Zieleingang benötigt eine manuelle Zuordnung. |
| `N8N_TRIGGER_INCOMING` | Eingehenden Fluss am n8n-Trigger prüfen. Der BPMN-Platzhalter ist ein Task. |
| `N8N_NODE_SETTINGS` | Ausführungsoptionen wie Deaktivierung, Wiederholungen oder abweichende Fehlerbehandlung klären. |
| `N8N_WORKFLOW_SETTINGS` | Workflowweite Ausführungsoptionen im Zielsystem prüfen. |

## Filter und Ausführung

Der Importer erkennt feste Datenpfade wie `={{ $json.order.status }}` und `={{ $json['order'].status }}`. Die Positivliste umfasst typisierte Vergleiche mit statischen Zeichenketten, Zahlen und booleschen Werten. Altes IF-Gruppenformat und modernes Filterformat verwenden unterschiedliche Operatornamen, etwa `equal` bzw. `equals`. AND/OR verbindet alle Terme. Ein unübersetzbarer Term macht den gesamten Filter prüfbedürftig. Die Verzweigung bleibt dann an einer manuellen Entscheidung stehen. Komplexe Ausdrücke und Skriptinhalte aus dem Export werden nicht ausgeführt.

Vor dem Deployment jeden Eintrag mit `NeedsReview` bearbeiten und alle `Unsupported`-Knoten ersetzen. Für Verzweigungen jeweils die gewünschten Treffer und den Fallback mit repräsentativen Variablen ausführen. Für einen Webhook den tatsächlichen Empfang, für einen Zeitplan mehrere aufeinanderfolgende Auslösungen im Zielsystem prüfen. Die lokalen Importtests für diese Startereignisse verwenden einen manuellen Start.

## Grenzen und Diagramm

| Konfigurationsschlüssel | Standard | Bedeutung |
|---|---:|---|
| `N8nImport:MaxBytes` | 2.097.152 | UTF-8-Bytes des inneren Workflow-JSON |
| `N8nImport:MaxNodes` | 500 | Anzahl der n8n-Knoten |
| `N8nImport:MaxDepth` | 64 | JSON-Verschachtelung |
| `N8nImport:MaxConnections` | 2.000 | Anzahl aller Zielverbindungen einschließlich nicht abgebildeter Ports |
| `N8nImport:MaxLabelLength` | 256 | Länge von Workflowname, Knotenname und Typ in UTF-16-Codeeinheiten |

Die Werte müssen positiv sein. ASP.NET-Core-Umgebungsvariablen verwenden doppelte Unterstriche, zum Beispiel `N8nImport__MaxNodes=750`. Die CLI liest zusätzlich Variablen mit `VERTEXBPMN_`-Präfix. Das Studio hat eine eigene Dateiobergrenze von 10 MiB. Bei einer Erhöhung der API-Grenze bleibt diese Uploadgrenze wirksam. Für Switch prüft der Importer bis zu 100 Regeln pro Knoten. Exakt doppelte Knotennamen sind als Verbindungsziel mehrdeutig und führen zu HTTP 400. Unterschiedliche Namen mit gleicher bereinigter Darstellung erhalten reproduzierbare Zähler.

Enthält jeder Knoten ein darstellbares Koordinatenpaar, multipliziert der Importer beide Koordinaten mit 0,75. Auch negative Positionen bleiben erhalten. Synthetische Knoten erhalten freien Platz rechts. Bei fehlenden, ungültigen oder überlappenden Positionen verwendet der gesamte Prozess das bestehende Raster. Rückwärts- und Selbstkanten folgen Wegpunkten oberhalb der Shapes.

Die [Bestandsaufnahme](../reviews/2026-12-01-n8n-import-bestandsaufnahme.md), der [Fixturebericht](../reviews/2026-12-01-n8n-import-abdeckung.md) und [ADR 003](../decisions/003-n8n-import.md) enthalten die lokalen Nachweise.
