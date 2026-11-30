# Lokaler Studio-Kapazitätslauf am 30. November 2026

Der Kurzlauf erreichte mit drei authentifizierten Studio-Sitzungen bei 45 Prozessstarts in 45 Sekunden eine Startlatenz von 37,8 ms am p95 und 74,2 ms am p99. Die drei gleichzeitig verbundenen Blazor-Circuits und eine Outbox-Spitze von sechs offenen Einträgen waren nach Entlastung vollständig abgebaut. Die API behielt gegenüber der warmen Basis 27,48 MiB zusätzliche private Bytes, Studio 51,82 MiB. Beide Prozesse liefen während der gesamten Messung mit derselben PID. Der Browsertest bestand mit einem ausgeführten Fall, ohne Fehler oder Überspringen. [Auswertung](evidence/2026-11-30-studio-kapazitaet/summary.json)

## Prüfprofil

Auf dem Windows-11-Enterprise-Prüfhost standen 16 logische Prozessoren und 31,7 GiB physischer RAM zur Verfügung. Je ein veröffentlichter nativer .NET-11-Release-Prozess bediente API und Studio. PostgreSQL, RabbitMQ und ein eigener Keycloak-Realm liefen lokal. Die Messung erfasste 170 API- und 156 Studio-Stichproben im Abstand von zwei Sekunden. Die fünf Laufdatenbanken, die beiden OIDC-Container und die temporären Veröffentlichungen wurden im Anschluss entfernt. Die sechs archivierten Messdateien einschließlich Zusammenfassung belegen zusammen 39.692 Byte. [Wiederholung und vorab festgelegte Budgets](../runbooks/studio-capacity.md)

Nach dem Aufwärmen meldeten sich drei verschiedene Konten im Chromium an. Jedes Konto wechselte über die Studio-Navigation in den BPMN- und DMN-Editor und wartete auf deren Initialisierung. Jedes führte einen visuellen Schritt aus, dessen Zielaktivität die API bestätigte. Alle drei eigenen Prozessinstanzen setzten ihren Nachrichten-Wartezustand durch reale Korrelation fort. Die Browserkontexte schlossen nach der Last. Die anschließenden 195 Sekunden überschritten die dreiminütige Circuit-Aufbewahrung. [Phasen](evidence/2026-11-30-studio-kapazitaet/phases.csv) · [Einzellatenzen](evidence/2026-11-30-studio-kapazitaet/latency.csv)

| Vorgang | Anzahl | p50 | p95 | p99 |
| --- | ---: | ---: | ---: | ---: |
| OIDC-Login bis interaktives Dashboard | 3 | 7.143 ms | 7.194 ms | 7.194 ms |
| Editorwechsel bis initialisierte Zeichenfläche | 6 | 341 ms | 635 ms | 635 ms |
| Debug-Schritt einschließlich Bestätigung der Zielaktivität | 3 | 244 ms | 259 ms | 259 ms |
| API-Prozessstart | 45 | 24,6 ms | 37,8 ms | 74,2 ms |

## Speicher und Freigabe

Alle Größen sind MiB. Die Messung vergleicht den Median der warmen Stichproben mit dem Median der letzten fünf Stichproben. Der Arbeitssatz umfasst zusätzlich gemeinsam genutzte Seiten. Die verwaltete Belegung stammt aus `GC.GetTotalMemory(false)`, die Heapgröße vom letzten GC. [API-Zeitreihe](evidence/2026-11-30-studio-kapazitaet/VertexBPMN.Api-126776.csv) · [Studio-Zeitreihe](evidence/2026-11-30-studio-kapazitaet/VertexBPMN.Studio-41948.csv)

| Prozess und Messgröße | Warm | Lastspitze | Nach Entlastung | Änderung |
| --- | ---: | ---: | ---: | ---: |
| API, Arbeitssatz | 286,12 | 340,29 | 333,02 | +46,89 |
| API, privater Speicher | 147,77 | 183,47 | 175,25 | +27,48 |
| API, verwaltete Belegung | 66,38 | 113,12 | 51,04 | −15,33 |
| API, GC-Heap | 47,17 | 52,12 | 51,66 | +4,49 |
| Studio, Arbeitssatz | 107,98 | 201,70 | 197,09 | +89,10 |
| Studio, privater Speicher | 45,88 | 104,52 | 97,70 | +51,82 |
| Studio, verwaltete Belegung | 11,26 | 34,87 | 36,16 | +24,90 |
| Studio, GC-Heap | 13,74 | 53,47 | 53,47 | +39,73 |

Die API allokierte während Anmeldung und Last 2,792 MiB/s, Studio 1,127 MiB/s. Zwischen Basis und Entlastung registrierte die API 4/1/1 Sammlungen der Generationen 0/1/2, Studio 2/2/2. Die API-Debuggersperren und die aktiven Datenbank-Abonnements lagen bei den Stichproben bei null. Ihre kurzzeitige Belegung zwischen zwei Messpunkten lässt sich aus diesem Lauf nicht beziffern. Die drei bestätigten Debug-Schritte und Korrelationen belegen die ausgeübten Operationen. Die Outbox erreichte in den Stichproben sechs offene Einträge und abschließend null offene Einträge und null Dead Letters. [Datenbank-Zeitreihe](evidence/2026-11-30-studio-kapazitaet/database.csv)

Die freizugebende Kapazität bei 50–500 Benutzern, 1–10 Prozessstarts/s und 24–72 Stunden Laufzeit bleibt im Zielprofil zu prüfen. Der lokale Lauf belegt die oben angegebenen kurzen Last- und Entlastungsphasen. [Produktionsprofil](../runbooks/production-deployment.md)

Die gemessene API-Assembly hatte den SHA-256-Wert `F83113F109895AC0C5D0807F53C7D02E514243FD2AF6C5E0221C8E55971D22F1`, die Studio-Assembly `3415C1ADED494164324532AD601D76E9E90FDAFD5AAFD5141BA29DDC22C305EA`.
