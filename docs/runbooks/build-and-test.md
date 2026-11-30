# Reproduzierbarer Build und Test

## Voraussetzungen

- Git-Checkout ohne versionierte `bin`-/`obj`-Artefakte
- .NET SDK `11.0.100` gemäß `global.json`
- Node.js 22 für die Studio-Web-Assets

`dotnet --version` zeigt im Repository ein SDK aus dem Featureband `11.0.1xx`. Die Einstellung `latestPatch` erlaubt dessen Wartungsupdates.

## Sauberer Lauf unter Linux/WSL und Windows

Die Befehle sind in Bash und PowerShell identisch:

```text
dotnet restore VertexBPMN.sln --force --no-http-cache --disable-parallel
dotnet build VertexBPMN.sln --configuration Release --no-restore -p:SkipBpmnIoAssetBuild=true -m:1 --disable-build-servers
```

Den anschließenden Testaufruf einschließlich aller Ausschlüsse enthält der Schritt **Test (CI-safe suite)** in der [CI-Konfiguration](../../.github/workflows/ci.yml). Er zielt auf das zentrale Testprojekt. Ein Solution-weiter `dotnet test` würde auch den interaktiven `PerformanceRunner` starten, der in einer nicht interaktiven CI-Session auf `Console.ReadKey()` scheitert.

Die Studio-Assets werden separat reproduziert:

```text
cd src/VertexBPMN.Studio
npm ci
npm run build:bpmnio
npm run test:vertex-moddle
```

## Wechsel zwischen Windows und WSL/Linux

`obj/project.assets.json` ist plattformspezifisch. Ein Windows-Restore kann unter WSL beispielsweise einen Visual-Studio-Fallbackpfad wie `C:\Program Files (x86)\Microsoft Visual Studio\Shared\NuGetPackages` enthalten. In diesem Fall keinen `--no-restore`-Build starten, sondern zuerst den erzwungenen Restore aus dem vorherigen Abschnitt ausführen. Dadurch werden die Assets für das aktive Betriebssystem neu erzeugt.

Build-Ausgaben dürfen nie committed werden. Das Repository-Gate kann lokal so geprüft werden:

```text
bash scripts/verify-no-tracked-build-artifacts.sh
```

## Persistente BPMN-Acceptance-Verträge

Die Phase-1-Kernverträge werden als separates, grünes Blocker-Gate ausgeführt (der historische Skriptname bleibt aus Kompatibilitätsgründen bestehen):

```text
bash scripts/verify-phase1-acceptance-baseline.sh
```

Das Gate führt `P1-AC-01` bis `P1-AC-05` mit sieben konkreten Testmethoden aus und akzeptiert ausschließlich einen erfolgreichen Lauf. Die zusätzlichen Phase-2-Verträge sind Bestandteil der regulären grünen Suite und können gezielt ausgeführt werden:

```text
dotnet test tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj --configuration Release --no-build --no-restore --filter-trait "Category=Phase2Acceptance" --max-parallel-test-modules 1
```

Das Phase-4-Gate qualifiziert den öffentlich freigegebenen DMN-Subset und erzwingt mit neun konkreten Testfällen die fail-closed Verträge für CMMN-Lifecycle, Simulation und Prozessmigration:

```text
bash scripts/verify-phase4-acceptance.sh
```

Die Phase-3-Akzeptanzverträge für Outbox-Leasing, Retry, Readiness, persistente Metriken und Deployment-Härtung laufen in der regulären Suite. Vier zusätzliche externe Verträge prüfen bei Bedarf echte RabbitMQ- und PostgreSQL-Dienste; der schnelle GitHub-Workflow startet diese Infrastruktur nicht. Der lokale Lauf benötigt:

```text
VERTEXBPMN_TEST_RABBITMQ=amqp://...
VERTEXBPMN_TEST_POSTGRES_ADMIN=Host=...;Database=postgres;Username=...;Password=...
dotnet test tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj --configuration Release --no-build --no-restore --filter-trait "Category=Phase3ExternalAcceptance" --max-parallel-test-modules 1
```

Für den lokalen Wiederherstellungstest `Category=Phase5RecoveryAcceptance` muss `VERTEXBPMN_TEST_POSTGRES_ADMIN` auf den Testcontainer zeigen. Der Test startet dort `pg_dump` und `pg_restore` als Datenbankbenutzer aus der Verbindungszeichenfolge. Standardmäßig verwendet er Docker und den Container `vertexbpmn-e2e-pg`. Für einen eigenen WSLC-Container `VERTEXBPMN_TEST_WSLC` auf den Pfad von `wslc.exe` und `VERTEXBPMN_TEST_POSTGRES_CONTAINER` auf den Namen dieses Containers setzen. Der Benutzer benötigt `CREATEDB` und muss sich für die PostgreSQL-Werkzeuge im Container lokal anmelden können.

Für die LC09-Abnahme der Ereignisabonnements verweist `LC09_TEST_CONNECTION` auf eine eigene, leere PostgreSQL-Datenbank und `LC09_TEST_RABBIT` auf den Test-Broker. Die Testklassen verwenden die Datenbank nacheinander, da sie dieselben Tabellen migrieren und globale Retention-Jobs ausführen. Die Replikat-Tests starten weiterhin mehrere Hosts innerhalb eines Testfalls. Die Datenbank nach dem Lauf entsorgen.

```text
dotnet test tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj --configuration Release --no-build --no-restore --filter-trait "Category=Lc09PostgresContract" --max-parallel-test-modules 1
```

Für die vier LC10-Abnahmefälle zu Release-Aktivierung, Wiederanlauf und Rollback auf zwei API-Replikaten wird `VERTEXBPMN_TEST_POSTGRES_ADMIN` auf eine isolierte lokale PostgreSQL-Instanz gesetzt. Der Testbenutzer benötigt `CREATEDB`. Die Fixture erzeugt eine eigene Datenbank, migriert sie und entfernt sie nach dem Lauf. Ohne die Variable meldet der Runner die Fälle als übersprungen.

```text
dotnet test tests/VertexBPMN.Tests/VertexBPMN.Tests.csproj --configuration Release --no-build --no-restore --filter-trait "Category=Lc10PostgresContract" --max-parallel-test-modules 1
```

Migration und Modell müssen außerdem synchron sein:

```text
dotnet ef migrations has-pending-model-changes --project src/VertexBPMN.Infrastructure --startup-project src/VertexBPMN.Api --context BpmnDbContext --no-build
```

## Portal-PWA im Release-Publish

Der Chromium-Test öffnet das veröffentlichte Portal ohne konfigurierten Identity Provider. Er prüft den anonymen Posteingang, beide App-Symbole und das erneute Laden der Startseite im Offlinebetrieb. Das veröffentlichte Portal in einem Terminal auf Loopback starten:

```powershell
$portalPublish = Join-Path ([IO.Path]::GetTempPath()) ([Guid]::NewGuid().ToString("N"))
dotnet publish src/VertexBPMN.Portal/VertexBPMN.Portal.csproj -c Release -o $portalPublish
Push-Location $portalPublish
try { dotnet VertexBPMN.Portal.dll --urls http://127.0.0.1:5298 } finally { Pop-Location }
```

Im zweiten Terminal im Repository-Stamm den Browsertest ausführen und den Portalhost danach beenden:

```powershell
$env:VERTEXBPMN_TEST_PUBLISHED_PORTAL = 'http://127.0.0.1:5298/'
dotnet test tests/VertexBPMN.Studio.UiTests/VertexBPMN.Studio.UiTests.csproj -c Release --filter-trait 'Category=PublishedPortalPwa'
```

## Lokale Studio-GUI-End-to-End-Tests

Die Real-E2E-Suite startet die echte API, das echte Studio und einen echten Chromium-Browser. Sie verwendet keine Stub-API und läuft absichtlich nicht in GitHub Actions. PostgreSQL und RabbitMQ werden lokal über WSLC oder über bereits installierte Dienste bereitgestellt.

Automatische Auswahl: Wenn `wslc.exe` vorhanden ist, wird WSLC verwendet; andernfalls werden bestehende lokale Dienste erwartet:

```powershell
./scripts/test-studio-e2e.ps1 -Infrastructure Auto
```

WSLC beziehungsweise vorhandene Dienste können explizit ausgewählt werden:

```powershell
./scripts/test-studio-e2e.ps1 -Infrastructure Wslc
./scripts/test-studio-e2e.ps1 -Infrastructure Existing -PostgresPort 5432 -RabbitMqPort 5672
```

Der Runner baut API, Studio und Browser-Testprojekt vor dem Infrastrukturzugriff, prüft beide TCP-Endpunkte und führt ausschließlich Tests mit `Category=LocalStudioE2E` aus. API und Studio laufen auf freien Ports und werden nach dem Test vollständig beendet. Die WSLC-Datencontainer bleiben bestehen, damit lokale Folgeläufe ihre Infrastruktur wiederverwenden können.

Ein direkter Lauf der separaten UI-Suite startet die Real-E2E-Tests nicht: Sie sind zusätzlich durch `VERTEXBPMN_STUDIO_E2E_ENABLED=true` geschützt. Diese Variable sowie die benötigten Verbindungswerte setzt der Runner nur für die Dauer des lokalen Testprozesses.

## Optionale erweiterte Qualitätsprüfungen

Nach Restore, Release-Build und `npm ci` prüfen die folgenden Befehle die aufgelösten NuGet-/npm-Abhängigkeiten, mindestens 60% Zeilen- und 45% Branch-Coverage sowie zwei byteidentische SDK-/CLI-Paketläufe:

```text
bash scripts/verify-dependency-audit.sh
bash scripts/verify-coverage.sh
bash scripts/verify-reproducible-packages.sh 1.0.0-local.1
```

Diese Prüfungen sind für gezielte Qualifikationsläufe verfügbar, blockieren aber nicht den schnellen Standardworkflow. Der aktuelle Workflow und weitere optionale Checks sind in [Build-, Security- und Release-Prüfungen](security-and-release-gates.md) beschrieben.
