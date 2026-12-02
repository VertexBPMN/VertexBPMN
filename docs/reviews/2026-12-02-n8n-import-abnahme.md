# Abnahme des n8n-Workflowimports

Der Branch `codex/n8n-import` erweitert den Import ausgehend von `b4a2b692`. Die folgenden Ergebnisse stammen aus dem lokalen .NET-11-Checkout.

| Phase | Gemessenes Ergebnis | Nachweis |
|---|---|---|
| N0 | 9/9 Befunde geprüft, 7 Entscheidungen festgehalten. Basislinie 2.931 bestanden, 8 übersprungen, 0 fehlgeschlagen. Zehn separate Proben zur persistenten Laufzeit. | [Bestandsaufnahme](2026-12-01-n8n-import-bestandsaufnahme.md) · [ADR 003](../decisions/003-n8n-import.md) |
| N1 | Beide IF-Formate, vollständige Bedingungen, gültige IDs, Eingabegrenzen und sichere Fehlerantworten geprüft. Sechs API-Fälle mit Testwerten für sensible Daten ergaben null Treffer in Antwort und Logs. | [Korrekturen und Vertragstests](2026-12-01-n8n-import-korrekturen.md) |
| N2 | Sechs abgeschlossene Prozessläufe über drei Workflows mit SQLite, echtem HTTP-Connector und lokalem Kestrel-Gegenüber. Mandantengebundene Unterprozessauflösung separat geprüft. | [Knoten und Ausführung](2026-12-01-n8n-import-knotentypen.md) |
| N3 | Acht Layouttests zu Positionsübernahme, Raster, Überlappungen und Rückwegen. Jede Layoutzeile im fokussierten Lauf erreicht. | [Diagrammprüfung](2026-12-01-n8n-import-diagramm.md) |
| N4 | 47/47 Workflows zweimal mit identischem XML und Bericht importiert, 47/47 geparst. Bei allen 41 Workflows ohne Unsupported-Eintrag meldete der Deploymentvalidator null Fehler. Sechs ungültige Fixtures erwartungsgemäß abgelehnt. P95 für 500 Knoten über 20 Läufe im isolierten Test 33,46 ms bei einem Ziel von 2.000 ms. | [Korpus und Laufzeit](2026-12-01-n8n-import-korpus.md) · [generierte Abdeckungstabelle](2026-12-01-n8n-import-abdeckung.md) |
| N5 | 18 REST-, SDK-, CLI- und OpenAPI-Vertragstests sowie fünf Playwright-Szenarien in lokalem Chromium bestanden. Bericht und Diagramm auch nach HTTP 400, Datei- und Mandantenwechsel geprüft. | [Öffentliche Clients](2026-12-02-n8n-import-vertraege.md) |
| N6-1 | Alle 29 im Importercode gefundenen Berichtscodes und alle fünf gebundenen Konfigurationsschlüssel im Runbook. Die Tabelle nennt Standardwerte, Abbildungsgrenzen und die erforderliche manuelle Nacharbeit. | [Betriebsanleitung](../runbooks/n8n-import.md) |
| N6-2 | README und bestehender Featureplan enthalten den Stand des Workflowimports mit Einstiegspunkten, Befehlen und gemessenen Ergebnissen. | [README](../../README.md) · [aktualisierter Plan](../working/VertexBPMN-n8n-Features-Umsetzungsplan.md) |

## Prüfstand und Grenzen

Die 46 synthetischen Workflows decken unter anderem IF und Switch ab. Der einzige reale Export stammt vom Nutzer und enthält neun Knoten ohne Verbindungen. Nur die anonymisierte Fixture liegt im Branch. Für die verwendeten IF- und Switch-Formate wurden die offiziellen n8n-Quellen auf Revision `7e870b8f7f5a39bb8bf82d1f42b6d44febc0082c` und synthetische Fixtures herangezogen. Beim historischen IF-V1-Test wurde der Operator auf das von n8n verwendete `equal` korrigiert. Die Prüfung erwartet weiterhin eine ausführbare Migration. Das ungültige V1-`equals` führt zu `NeedsReview`.

Webhook-Empfang und wiederkehrende Zeitpläne brauchen Einrichtung im Zielsystem. Die lokalen Ausführungstests starten diese Prozesse explizit. Für reale Quellsysteme, empfangene Webhooks und periodische Auslösung in einer bereitgestellten Umgebung steht die externe Abnahme aus.

## Reproduktion

```text
dotnet build VertexBPMN.sln -c Release --no-restore -p:SkipBpmnIoAssetBuild=true -m:1 --disable-build-servers
dotnet test --project tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj -c Release --no-build --no-restore --filter-class "*N8n*" --filter-class "*ImportedConnectorBindingExecutionTests"
dotnet test --project tests/VertexBPMN.Studio.UiTests/VertexBPMN.Studio.UiTests.csproj -c Release --no-build --no-restore --filter-class "*N8nImportReportTests"
```

Der lokale schnelle Lauf verwendet den vollständigen Befehl aus [Test (CI-safe suite)](../../.github/workflows/ci.yml) mit `DOTNET_PROCESSOR_COUNT=4`. Der fokussierte Lauf umfasst 142 bestandene Fälle. Cobertura weist für die geänderten Importer-Quelldateien 90,4 bis 100 % Zeilenabdeckung aus. Im OpenAPI-Diff zur Basisrevision stehen ausschließlich vier zusätzliche Zeilen für `code`. Engine und MIWG-Fixtures haben im Vergleich zur Basisrevision keinen Diff.

Der vollständige Release-Build für N6 dauerte 6 min 34 s und meldete 0 Warnungen und 0 Fehler. Im abschließenden lokalen CI-safe-Lauf bestanden 3.066 Tests, acht wurden übersprungen und null schlugen fehl (4 min 26 s). Gegenüber der N0-Basislinie sind das 135 zusätzliche bestandene Fälle. Das neu gebaute Studio bestand erneut alle fünf Chromium-Szenarien in 37 s. Auf dem Featurebranch ist die lokale Abnahme damit abgeschlossen.

Für N6 wurden die Codekonstanten und die Eigenschaften von `N8nImportLimits` mit dem Runbook abgeglichen. In den Phasenberichten, der Betriebsanleitung und den neuen Verweisen aus README und Plan waren alle geprüften relativen Dateiziele vorhanden. Der strukturelle Vergleich der beiden OpenAPI-Dokumente ergab nach Abzug des optionalen `code`-Felds vollständige Gleichheit. Gegenüber der Basisrevision ergab der Testdiff null entfernte Testattribute und null neu eingeführte Überspringbedingungen. Der unveränderte Nutzerexport ist weiterhin außerhalb der Versionsverwaltung.

Jedes der sieben Arbeitspakete wurde vor dem Push unabhängig mit GPT-6 Astra (Reasoning-Stufe `medium`) geprüft. Das N6-Review hat Runbook, Plan, README und Abnahmebericht freigegeben.
