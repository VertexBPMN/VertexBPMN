# KI-Modelle im Studio betreiben

Unter **Konfiguration → KI-Modelle** registrieren Administratoren Modelle für ihren Mandanten. Der API-Server sendet die Modellanfragen. Eine Loopback-Adresse im Studio bezeichnet deshalb den Rechner oder Container der API. Der Bereich ist unter `/configuration` erreichbar. [Architekturentscheidung ADR 004](../decisions/004-ki-modellregistrierung.md)

## Freischaltung und Zugang

| Feature-Flag | Auslieferungswert | Wirkung |
| --- | --- | --- |
| `ai-models` | `false` | Aktiviert den Registrierungsbereich, die API unter `/api/ai-models` und die Auflösung registrierter Modelle. |
| `ai-modeling` | `false` | Aktiviert die vorhandene KI-Modellierung für Entwürfe und Änderungen. Für Modellierung mit einer Zuordnung beide Flags einschalten. |

Die Flags gelten installationsweit und liegen in der BPMN-Datenbank. Ein Administrator liest den Zustand über `GET /api/feature-flags` und setzt das jeweilige Flag mit `PUT /api/feature-flags/{flag}` und dem JSON-Wert `true` oder `false`. Danach die Studio-Konfiguration neu öffnen. Mit ausgeschaltetem `ai-models` verwendet die Modellierung wieder den bisherigen Ollama-Client. Seine Basisadresse und Modellkennung müssen für diesen Rückweg eingerichtet sein. [Flag-Vertrag](../../src/VertexBPMN.Api/Controllers/FeatureFlagController.cs) · [Ollama-Betriebsprofil](ai-modeling.md)

Die Registry-API verwendet die authentifizierte Identität mit `tenant_id` und `sub` beziehungsweise `NameIdentifier`. Die Rolle `Admin` darf verwalten, Verbindungen testen und einwilligen. `ProcessManager` liest Verbindungen, Zuordnungen und Einstellungen. `ReadOnly` allein gewährt keinen Registry-Zugriff. Das Studio zeigt den angemeldeten Mandanten an. Ein abweichender `tenantId`-Abfrageparameter führt zu HTTP 403. [Zugangsprüfung](../../src/VertexBPMN.Api/Controllers/AiModelAccessAttribute.cs)

## Verbindung anlegen und prüfen

Unter **Verbindung hinzufügen** eine Vorlage wählen, einen im Mandanten eindeutigen Namen und die tatsächlich verfügbare Modellkennung eintragen. Das Feld **Basisadresse** enthält das Verzeichnis vor dem Protokollpfad. Die API ergänzt einen fehlenden abschließenden Schrägstrich.

| Vorlage | Art · Protokoll | Vorgegebene Basisadresse | Relativer Aufruf |
| --- | --- | --- | --- |
| Ollama | `LocalEndpoint` · `ollama` | `http://127.0.0.1:11434/` | `api/chat` |
| LM Studio | `LocalEndpoint` · `openai-chat` | `http://127.0.0.1:1234/v1/` | `chat/completions` |
| llama.cpp-Server | `LocalEndpoint` · `openai-chat` | `http://127.0.0.1:8080/v1/` | `chat/completions` |
| OpenAI | `ApiKey` · `openai-chat` | `https://api.openai.com/v1/` | `chat/completions` |
| Anthropic | `ApiKey` · `anthropic-messages` | `https://api.anthropic.com/v1/` | `messages` |
| OpenAI-kompatibler Cloud-Dienst | `ApiKey` · `openai-chat` | Öffentliche HTTPS-Basisadresse des Dienstes eintragen | `chat/completions` |

Lokale Modelle benötigen keinen Schlüssel. Bei Cloud-Verbindungen den API-Schlüssel in das maskierte Feld einfügen. Der Editor entfernt äußere Leerzeichen und ein eingefügtes Bearer-Präfix. Nach **Speichern** zeigt die Liste Schlüsselstatus und Änderungszeitpunkt. Mit **Schlüssel ersetzen** lässt sich ein Schlüssel rotieren. Die Registry referenziert ein mandantengebundenes Credential vom Typ `ai-model-api-key`. Der Adapter löst den geschützten Wert pro Aufruf auf und überträgt ihn ausschließlich im Autorisierungsheader. Der Betrieb benötigt einen für die API-Instanzen verfügbaren ASP.NET-Core-Data-Protection-Schlüsselring. [Credential-Speicher](../../src/VertexBPMN.Infrastructure/Persistence/Services/PersistentCredentialService.cs) · [Produktionsbetrieb](production-deployment.md)

**Testen** sendet die synthetische Eingabe `OK` mit einem Ausgabetoken an das eingetragene Modell. Das Ergebnis enthält Status, Zeitpunkt und Latenz. Cloud-Tests verbrauchen Anbieterbudget. Die API erlaubt zehn gestartete Tests pro Mandant im gleitenden Zeitfenster von einer Minute. Das Zeitlimit ist der kleinste Wert aus zehn Sekunden, `AiModeling:GenerationTimeout` und dem optionalen positiven Verbindungslimit in Sekunden. Ein erfolgreicher Verbindungstest prüft Erreichbarkeit, Anmeldung und eine Inferenz. Die Qualität eines BPMN-Entwurfs prüfen Sie mit der gesonderten Live-Abnahme.

## Funktionen zuordnen und Cloud-Nutzung steuern

1. Im Bereich **Modellzuordnung** die Verbindung neben der gewünschten Funktion wählen und **Zuordnung übernehmen** drücken.
2. Bei Cloud-Zielen Basisadresse, Modell und Datenklassen im Dialog prüfen. Mit **Einwilligen und zuordnen** wird die Einwilligung für diese Funktion, dieses Ziel und diesen Mandanten mit Administrator und Zeitpunkt gespeichert. Der Dialog bestätigt die gelesene Verbindungsversion. Meldet die API einen Konflikt, die aktuellen Angaben erneut prüfen.
3. Im **AI Modeler** einen Entwurf erzeugen oder eine Änderung anfordern. Die Zuordnung gilt auch für Reparaturaufrufe der Funktion. Eine fehlende Zuordnung verwendet das bisherige Ollama-Profil. Eine gesperrte Zuordnung stoppt den Aufruf.

| Funktion im Studio | Feature-Schlüssel | Daten für den Cloud-Anbieter |
| --- | --- | --- |
| Prozessentwurf erzeugen | `modeling.generate` | Beschreibungstext, bei Reparaturen außerdem Entwurf und Diagnosen |
| Prozessmodell ändern | `modeling.change` | Prozessmodell und Änderungsanweisung |
| Chat-Zuordnung (reserviert) | `chat.routing` | Nutzernachricht als vorgesehene Datenklasse. Derzeit löst diese Zuordnung keinen Chat-Aufruf aus. |

- **Einwilligung widerrufen** sperrt die bestehende Zuordnung. Über **Einwilligung erteilen** prüfen und bestätigen Sie die Datenklassen erneut. Bei Änderungen an Modell, Protokoll oder Basisadresse werden bestehende Cloud-Einwilligungen für das geänderte Ziel widerrufen. Eine geänderte Cloud-Basisadresse einschließlich Pfad erfordert einen neuen Schlüssel.
- **Nur lokale Modelle** sperrt für diesen Mandanten die Auswahl und Nutzung von Cloud-Verbindungen einschließlich Verbindungstest. Vorhandene Cloud-Zuordnungen bleiben sichtbar. Nach dem Ausschalten werden aktive Ziele mit weiterhin gültiger Einwilligung wieder nutzbar.
- **Deaktivieren** sperrt die Verbindung. Mit **Aktivieren** wird sie bei erfüllten Mandanten- und Einwilligungsregeln wieder nutzbar. Änderungen an Schlüssel oder Testparametern löschen den bisherigen Teststatus. Erneut **Testen**.
- Vor **Entfernen** oder einem Wechsel der Verbindungsart jede abhängige Funktion auf ein anderes Ziel oder **Keine Zuordnung** setzen und **Zuordnung übernehmen** drücken. Gebundene Verbindungen ergeben beim Löschen HTTP 409. Eine ungebundene Verbindung wird zusammen mit ihrem eigens angelegten, exklusiven Credential gelöscht. Fremde oder mit anderen Registry-Verbindungen geteilte Credentials bleiben erhalten.

## Netzwerkziele und Betreiberkonfiguration

Die API prüft die URL beim Speichern und die aufgelösten Adressen beim tatsächlichen Verbindungsaufbau. Lokale Verbindungen erlauben Loopback. Private IPv4-Adressen nach RFC 1918 und IPv6-ULA benötigen eine exakte Betreiberfreigabe. So trägt der Betreiber einen privaten Inferenzserver in der API-Konfiguration ein.

```json
{
  "AiModels": {
    "AllowedHosts": ["inferenz.intern.example"]
  }
}
```

`AiModels:AllowedHosts` ist standardmäßig leer. Ein Eintrag ist ein Hostname oder ein IP-Literal, ohne Schema, Port, Pfad, Platzhalter oder Netzmaske. Die entsprechende .NET-Umgebungsvariable für den ersten Eintrag lautet `AiModels__AllowedHosts__0`. Alle DNS-Ergebnisse müssen der Zielklasse entsprechen. Für `ApiKey` sind ausschließlich öffentliche HTTPS-Ziele zugelassen. Link-local-, Metadaten- und andere gesperrte Adressen werden verworfen. Benutzerinformationen, Query, Fragment und mehrdeutige Adressschreibweisen sind unzulässig. Der Transport verbindet direkt mit einer geprüften Adresse, validiert TLS-Zertifikate und folgt keinen Weiterleitungen. [Zielprüfung](../../src/VertexBPMN.Infrastructure/AiModels/AiModelEndpointValidator.cs) · [HTTP-Transport](../../src/VertexBPMN.Infrastructure/AiModels/AiModelEndpointValidator.Transport.cs)

| API-Konfigurationsschlüssel | Standard | Verwendung |
| --- | --- | --- |
| `AiModeling:OllamaEndpoint` | `http://127.0.0.1:11434/` | Loopback-Basisadresse des bisherigen Clients |
| `AiModeling:Model` | leer | Lokal installiertes Modell für den bisherigen Client |
| `AiModeling:GenerationTimeout` | `00:01:00` | Gesamtfrist der Modellierung, Obergrenze für einzelne registrierte Aufrufe |
| `AiModeling:MaxRepairAttempts` | `3` | Zusätzliche Reparaturversuche bei der Entwurfserzeugung, zulässig sind 0 bis 10 |
| `AiModeling:MaxDescriptionLength` | `8000` | Maximale Länge von Beschreibung und Änderungsanweisung in Zeichen |
| `AiModeling:MaxResponseBytes` | `1048576` | Größenlimit einer Modellantwort in Bytes |
| `AiModeling:GenerationsPerHour` | `20` | Gemeinsames stündliches Generierungskontingent je Mandant |
| `AiModeling:RequireSeparateApprover` | `false` | Bei `true` muss eine andere Person als der Ersteller den Entwurf freigeben |
| `AiModeling:XmlLimits:MaxBytes` | `524288` | Größenlimit für BPMN-XML in Bytes |
| `AiModeling:XmlLimits:MaxElements` | `500` | Elementgrenze der XML-Prüfung |

## Modellprotokolle

Die OpenAI-Vorlage schlägt `gpt-6.2-astra` mit Denkaufwand `medium` vor. Für GPT‑6.2 sendet der Chat-Completions-Adapter `reasoning_effort` bei eingetragenem Wert. Ein leeres Feld entfällt. Astra und Sol unterstützen `low`, `medium`, `high`, `xhigh` und `max`. Der Adapter lässt `temperature`, `top_p`, `logprobs` und `top_logprobs` weg. Bei JSON-Anfragen aktiviert er `response_format.type=json_object` für dokumentierte Modelle am Host `api.openai.com`, darunter die exakten Kennungen `gpt-6.2-astra` und `gpt-6.2-sol`. Bei anderen kompatiblen Diensten greift die JSON-Anweisung mit anschließender Prüfung durch den Modellierungsablauf. Ollama erhält bei JSON-Anfragen `format=json`. [OpenAI-Migrationsleitfaden](https://developers.openai.com/api/docs/guides/latest-model?model=gpt-6.2-astra) · [Denkaufwand](https://developers.openai.com/api/docs/guides/deployment-checklist) · [JSON-Modus](https://developers.openai.com/api/docs/guides/structured-outputs#json-mode)

Für Anthropic einen **workspacegebundenen Developer API Key** verwenden. Der direkte Messages-Aufruf sendet `Authorization: Bearer …`, `anthropic-version: 2026-10-21` und `Content-Type: application/json`. Die Systemanweisung steht im eigenen Feld `system`. Die Registry nutzt Textblöcke und prüft angeforderte JSON-Inhalte. Organisationsweite Schlüssel benötigen bei Anthropic zusätzlich `anthropic-workspace-id`. Der Adapter unterstützt workspacegebundene Schlüssel. Stand des Protokollabgleichs ist der 3. Dezember 2026. [Anthropic-Authentisierung](https://platform.claude.com/docs/en/api/overview#authentication) · [Messages](https://platform.claude.com/docs/en/api/messages/create) · [Versionsvertrag](https://platform.claude.com/docs/en/api/migration-2026-10-21)

## Fehlersuche und Audit

| Beobachtung | Prüfung und Maßnahme |
| --- | --- |
| Bereich fehlt, API liefert 401, 403 oder 503 | Anmeldung, Rollen, Mandantenclaim und beide Flags entsprechend dem gewünschten Vorgang prüfen. `AI-MODEL-FLAG-OFF` bezeichnet die ausgeschaltete Registry. `AI-MODEL-KEYSTORE` weist auf Probleme beim Entschlüsseln hin. |
| Speichern ergibt 400 oder 404 | Basisverzeichnis, Zielklasse, DNS, private Hostfreigabe und Pflichtfelder prüfen. 404 kann auf eine entfernte Verbindung oder eine für diesen Mandanten unbekannte Kennung hinweisen. |
| Änderung ergibt 409 | Eindeutigen Namen, verbliebene Zuordnungen und Einwilligung prüfen. Bei Versionskonflikt das Formular schließen, erneut öffnen und auf aktuellem Stand speichern. |
| Verbindungstest ergibt HTTP 429 | Das Testkontingent des Mandanten ist ausgeschöpft. `Retry-After: 60` beachten. |
| HTTP 200 beim Test, `Authentication` oder `ModelNotFound` im Ergebnis | `status` auswerten. Bei `Authentication` Schlüssel, Workspace und Berechtigungen prüfen. Bei `ModelNotFound` Modellkennung und Basisverzeichnis prüfen. |
| `Network` oder `Timeout` | Vom API-Host aus Namensauflösung, Zielklasse, Erreichbarkeit, TLS-Vertrauen und Modellladezeit prüfen. Das Verbindungslimit kann die zehn Sekunden zusätzlich verkürzen. |
| `RateLimit` | Anbieterbudget und Anbieterkontingent prüfen. Das Feld `retryAfterSeconds` enthält den Anbieterhinweis, wenn dieser vorliegt. |
| `InvalidResponse`, `ResponseTooLarge` oder `ProviderError` | Protokoll und Modell prüfen, Größe gegen `MaxResponseBytes` abgleichen, gegebenenfalls den Dienststatus des Anbieters prüfen. Der Test gibt eine bereinigte Fehlerklasse zurück. |

`LastTestAt`, `LastTestStatus` und `LastTestLatencyMs` beschreiben die letzte Probe. `LastUsedAt` dokumentiert eine erfolgreiche Modellnutzung. Für Nachweise im zentralen Audit nach Ressource `AiModelRegistry`, Mandant, Administrator, Aktion und Ressourcen-ID suchen. Das fachliche Ereignis wird transaktional vorgemerkt. Bei einer Störung der Audit-Zustellung weisen die Logereignisse 4013 und 4014 auf einen ausstehenden Wiederholungsversuch hin. Für Supportmeldungen genügen Zeitpunkt, Statusklasse, Latenz, Modellkennung und Korrelations-ID. Schlüssel, Headerwerte und Promptinhalte gehören weder ins Ticket noch in Konsolenmitschnitte. [Audit-Zustellung](../../src/VertexBPMN.Infrastructure/AiModels/AiModelAuditDelivery.cs)

## Optionale Live-Abnahme

Die Kategorie `AiModelsLive` ist in der schnellen CI-Suite ausgeschlossen. Einen bestätigten lokalen Ollama-Dienst mit installiertem Modell sowie je einen freigegebenen OpenAI- und Anthropic-Testzugang separat prüfen. Pro Anbieter den folgenden Befehl einmal ausführen. Voraussetzung für `--no-build` ist ein aktueller erfolgreicher Release-Build des Testprojekts.

| Prozessvariable | Wert für den Lauf |
| --- | --- |
| `VERTEXBPMN_AI_MODELS_LIVE_PROVIDER` | `ollama`, `openai` oder `anthropic` |
| `VERTEXBPMN_AI_MODELS_LIVE_MODEL` | Installierte beziehungsweise für diesen Anbieterzugang freigeschaltete Modellkennung |
| `VERTEXBPMN_AI_MODELS_LIVE_OLLAMA_ENDPOINT` | Optional für Ollama. Loopback-Basisadresse, standardmäßig `http://127.0.0.1:11434/` |
| `VERTEXBPMN_AI_MODELS_LIVE_API_KEY` | Nur für den gewählten Cloud-Anbieter. Geheimnis über die Prozessumgebung bereitstellen. |

Beispiel für ein eigenes PowerShell-7-Terminal im Repository-Stamm. Die maskierte Eingabe hält den Schlüssel aus der Befehlshistorie heraus.

```powershell
$env:VERTEXBPMN_AI_MODELS_LIVE_PROVIDER = Read-Host 'Anbieter (ollama, openai oder anthropic)'
$env:VERTEXBPMN_AI_MODELS_LIVE_MODEL = Read-Host 'Modellkennung'
if ($env:VERTEXBPMN_AI_MODELS_LIVE_PROVIDER -in 'openai', 'anthropic') {
    $env:VERTEXBPMN_AI_MODELS_LIVE_API_KEY = Read-Host 'API-Schlüssel für diesen Anbieter' -MaskInput
}
try {
    dotnet test --project tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore --filter-trait Category=AiModelsLive --show-live-output on --output Detailed
} finally {
    $env:VERTEXBPMN_AI_MODELS_LIVE_API_KEY = $null
}
```

Der Test verwendet eine eigene flüchtige SQLite-Registry und eine synthetische Rechnungsbeschreibung. Nach erfolgreicher Probe, Zuordnung und Entwurf parst er das BPMN-XML und verlangt mindestens fünf Prozessknoten. Den ausgegebenen Ergebnisdatensatz mit Anbieter, Modell, Laufzeiten für Registrierung, Probe, Zuordnung und Entwurf sowie Knotenzahl in den Abnahmebericht übernehmen. Die beiden anderen Anbieter werden bei diesem Aufruf übersprungen. Ein ausgelassener Anbieter bleibt als **nicht abgenommen** vermerkt. [Live-Test](../../tests/VertexBPMN.Tests/AiModels/AiModelLiveTests.cs) · [CI-Filter](../../.github/workflows/ci.yml)
