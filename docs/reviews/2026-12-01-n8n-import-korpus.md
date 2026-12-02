# N4 – Korpus, Determinismus und Leistung

| ID | Ziel | Gemessen und belegt | Status |
|---|---|---|---|
| N4-1 | ≥25 synthetische Fixtures und verfügbare anonymisierte Beispiele | 46 synthetische Workflows und 1 anonymisierter Nutzerexport mit insgesamt 102 Knoten. Hinzu kommen 6 Ablehnungsfälle. Dateien und Goldens unter `tests/VertexBPMN.Tests/TestData/Fixtures/n8n`. | lokal geprüft |
| N4-2 | 100 % passende Goldens und reproduzierbarer Import | 47/47 Workflows zweimal importiert, XML und Berichte identisch. 106 Meldungen, davon 68 Migrated, 26 NeedsReview und 12 Unsupported. Alle 47 Parserprüfungen erfolgreich, 0 Deploymentfehler bei den 41 Workflows ohne Unsupported. Alle Shapes und Kanten bestehen die DI-Prüfung. 6/6 Grenzverletzungen erwartungsgemäß abgelehnt. | lokal getestet |
| N4-3 | Reproduzierbare Tabelle je Typ und Disposition | `AllFixturesMatchTheirGoldensAndProduceReproducibleModels` erzeugt die [Abdeckungstabelle](2026-12-01-n8n-import-abdeckung.md) im Testausgabeverzeichnis und vergleicht sie mit der versionierten Datei. | lokal getestet |
| N4-4 | 500 Knoten, P95 ≤2.000 ms aus 20 Importen | Im isolierten Release-Testlauf 33,46 ms. Ein Warm-up, 20 gemessene Importe, 19. sortierter Wert. Der Test erzeugt die Messdatei `n8n-import-performance.txt` im Testausgabeverzeichnis. | lokal getestet |

Der bereitgestellte Export hatte neun Knoten und keine Verbindungen. Das anonymisierte Beispiel erhält Typen, Versionen, Koordinaten und Verbindungsstruktur. Bei Cron und Set bleiben die Parameterstrukturen erhalten. Namen und fachliche Werte sind ersetzt. Code, Zugangsdaten, Notizen und anwendungsspezifische Nutzlasten sind entfernt. Die sieben nicht abbildbaren Knoten bleiben im Bericht sichtbar.

## Prüfungen

- Vollständiger Release-Build wie in N1 mit 0 Warnungen und 0 Fehlern.
- `dotnet test --project tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore --filter-class '*N8nCorpusTests'` bestand mit 3/3 Tests. Bei der Ersterzeugung der Referenztabelle war nur der Vergleich mit der noch fehlenden Datei offen. Danach wurde die erzeugte Tabelle übernommen und der vollständige Vergleich wiederholt.
- 140/140 fokussierte Import- und Connectortests mit Cobertura bestanden. Importer-Hauptdatei 96,8 %, Bedingungsübersetzung 96,5 %, Zeitregeln 90,4 %, Entscheidungen 94,4 %, Layout 100 %, Knotenabbildung 98,6 %, Optionen und Berichtsrecord 100 %.
- Schnelle Suite mit der unveränderten Filterliste aus .github/workflows/ci.yml, lokaler Release-Build: 3.064 bestanden, 8 übersprungen, 0 fehlgeschlagen in 5 min 48 s.
- Formatprüfung bestanden. Unabhängiges Review mit GPT-6 Astra (medium) akzeptiert. Der UTF-8-Fall unterscheidet 60 Zeichen von 80 Bytes mit einer Grenze von 70 Bytes.

Die externe Abnahme ist offen. Der nächste Schritt ist die Überprüfung der öffentlichen Clients und der Studio-Berichtsanzeige im Browser.
