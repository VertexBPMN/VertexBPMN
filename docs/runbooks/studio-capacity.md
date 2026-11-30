# Studio-Kapazität lokal messen

Der Kurzlauf verwendet einen Release-Prozess für Studio, einen für die API, PostgreSQL, RabbitMQ und drei getrennte Chromium-Browserkontexte. API und Studio laufen als native .NET-Prozesse mit den auf dem Windows-Prüfhost verfügbaren Ressourcen. Die drei Testkonten authentifizieren sich mit Keycloak. Jedes Konto öffnet den BPMN- und DMN-Editor und führt einen visuellen Debug-Schritt an einer eigenen Prozessinstanz aus. Parallel laufen 45 Starts einer ausführbaren BPMN-Definition mit einer Zielrate von einem Start je Sekunde.

## Lokale Voraussetzungen

Windows, WSLC, Python 3.11 oder neuer, das SDK aus `global.json` und die restaurierten Projektabhängigkeiten werden vorausgesetzt. Die lokalen PostgreSQL- und RabbitMQ-Instanzen verwenden dieselben explizit gewählten Testzugangsdaten wie das bestehende Studio-E2E-Profil. `VERTEXBPMN_WSLC_PASSWORD` enthält das Passwort ausschließlich im aufrufenden Prozess. Der PostgreSQL-Testbenutzer benötigt die Rechte zur Erstellung und Entfernung der laufbezogenen E2E-Datenbanken.

Im Beispiel laufen PostgreSQL und RabbitMQ auf den Ports 55436 und 55676. Der Lauf benötigt die freien Loopback-Ports 5263 für Studio und 58080 für Keycloak. Der Zielpfad muss neu oder leer sein. Für die Messung ausreichend freien Speicher für die temporären Release-Veröffentlichungen von API und Studio sowie die lokalen Container einplanen.

```powershell
./scripts/test-studio-capacity.ps1 -PostgresPort 55436 -RabbitMqPort 55676 -User vertexbpmn -ResultsDirectory D:/VertexBPMN-qualification/capacity-run
```

Der Starttreiber erzeugt ein eigenes WSLC-Netz, zwei benannte Container und ein Volume mit zufälligem Laufnamen über `keycloak-oidc-test.ps1`. Keycloak 26.7.3 verwendet einen eigenen PostgreSQL-17-Container. Die drei Browserkonten stammen aus dem lokalen SecurityAcceptance-Realm. Der Test-Administrator bezieht für die Abnahmedaten ein kurzlebiges Token des lokalen Testclients. Alle Realm-Passwörter und Client-Secrets entstehen im Prozess. Die Runtime verwendet fünf laufbezogene PostgreSQL-Datenbanken. Der Treiber entfernt die eigenen Container, das Volume, die Datenbanken und die temporären Veröffentlichungen nach dem Lauf. Das gleiche OIDC-Profil ist mit einem eigenen Testinstanznamen für die getrennte Passkey-Abnahme verfügbar. [Lokaler Keycloak-Treiber](../../scripts/keycloak-oidc-test.ps1)

## Messfenster und Budgets

Für einen gemeinsam genutzten Prüfhost kann während der Infrastrukturvorbereitung eine Datei namens `hold-before-warmup` im Ergebnisverzeichnis angelegt werden. Nach dem Entfernen beginnt die Messung. Die Wartezeit ist auf 15 Minuten begrenzt.

Vor der Last läuft ein Prozessstart zum Aufwärmen mit zehn Sekunden Basismessung. Nach dem Schließen der drei Browserkontexte läuft die Beobachtung 195 Sekunden weiter. Die Standardaufbewahrung getrennter Blazor-Circuits beträgt drei Minuten. Die Sonde erfasst alle zwei Sekunden private Bytes, Arbeitssatz, geschätzte aktuell belegte verwaltete Bytes, Heapgröße beim letzten GC, kumulierte Allokationen sowie GC-Zähler für beide Prozesse. Sie zählt aktive und verbundene Studio-Circuits und die vom API-Debugger gemeldeten Instanzsperren. Die Datenbankstichproben zählen aktive BPMN-Abonnements, ausstehende beziehungsweise bereits übernommene Outbox-Einträge und Dead Letters. Jede Prozessreihe endet nach spätestens 4.096 Stichproben.

Für die 45 Prozessstarts gelten p95 unter einer Sekunde und p99 unter drei Sekunden. Login-, Editor- und Debug-Latenzen werden separat ausgewiesen. Das lokale Kurzlaufbudget für die Zunahme des privaten Speichers gegenüber der warmen Basis beträgt 256 MiB je API-Prozess und 384 MiB je Studio-Prozess. Für die geschätzte verwaltete Belegung liegen die Grenzen bei 96 beziehungsweise 192 MiB. Der Vergleich verwendet den Median der Basismessungen und den Median der letzten fünf Stichproben. Nach Ablauf der Aufbewahrung müssen Circuits, Debuggersperren, aktive Abonnements und Outbox-Rückstand freigegeben sein. Jede gemessene Anwendung muss genau eine Prozess-ID behalten.

`summary.json` enthält Perzentile, Rohdaten-Dateinamen, Phase, Spitzenwerte, Abkühlwerte und geprüfte Budgets. Die CSV-Dateien enthalten Messwerte und Zeitstempel. Für die förmliche Abnahme mit 50–500 Nutzern und 24–72 Stunden Laufzeit werden Replikazahl, Containerlimits, Lastmix und der zulässige Speicheranstieg in MiB je Prozess und Stunde vor dem Lauf im Zielsystem festgelegt. [Produktionsprofil](production-deployment.md)

Der lokale Kurzlauf vom 30. November 2026 enthält beide Prozesszeitreihen, Datenbankstichproben und die Latenzen aller gemessenen Operationen. [Messergebnis und Rohdaten](../reviews/2026-11-30-studio-kapazitaet.md)
