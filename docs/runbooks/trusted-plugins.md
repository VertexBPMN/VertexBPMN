# Signierte Plug-ins betreiben

Ein freigegebenes Plug-in läuft mit den Rechten des API-Prozesses. Betreiber geben die konkrete DLL über ihren SHA-256 und den Herausgeber über den SHA-256-Fingerabdruck seines Signaturzertifikats frei. Die Einstellungen werden beim Laden aus der Hostkonfiguration gelesen.

```json
{
  "Modules": { "Plugins": true },
  "Dependencies": {
    "Plugins": {
      "Enabled": true,
      "Directory": "plugins",
      "Files": [ "ReferencePlugin.dll" ],
      "Sha256": { "ReferencePlugin.dll": "<64 Hexzeichen des DLL-SHA-256>" },
      "TrustedPublisherSha256": [ "<64 Hexzeichen des Zertifikat-SHA-256>" ]
    }
  }
}
```

Der Herausgeber ergänzt die vorhandenen Plug-in-Metadaten um `AssemblySha256`. Das Feld enthält den SHA-256 der fertig gebauten DLL. `Id` und `Version` sind Pflichtfelder. Das UTF-8-kodierte JSON wird als eingebetteter CMS-Inhalt vom Typ `data` signiert. Die Datei mit der Signatur und dem eingebetteten Manifest heißt beispielsweise `ReferencePlugin.dll.p7m` und liegt neben der DLL. Ein zusätzliches ungeschütztes Manifest hat keinen Einfluss auf die Aktivierung.

Der CMS-Container muss genau einen Signierer mit SHA-256, SHA-384 oder SHA-512 enthalten. Sein Zertifikat muss eingebettet, zum Ladezeitpunkt gültig und für digitale Signaturen und Code Signing ausgewiesen sein. Die Anwendung verwendet den konfigurierten Fingerabdruck des konkreten Zertifikats als Vertrauensanker. Der Betreiber aktualisiert die zugelassenen Fingerabdrücke bei Zertifikatswechsel oder Widerruf und entlädt bereits aktive betroffene Plug-ins. Interne Zertifizierungsstellen und eigens ausgestellte Zertifikate lassen sich auf diese Weise ohne Änderung des Maschinen-Zertifikatsspeichers einsetzen.

Der Host prüft maximal 128 KiB signierte Metadaten und 50 MiB Assembly-Inhalt. Er prüft die Signatur mit `SignedCms.CheckSignature`, vergleicht beide Hashfreigaben und lädt die geprüften Bytes aus dem Speicher. Der Hoststart und der administrative Ladeendpunkt verwenden denselben Prüfer. Eine fehlende Freigabe sperrt die Aktivierung. In Stage und Production beendet ein fehlerhaft konfiguriertes Start-Plug-in den Start mit einem Fehler. Ein gleichzeitiger weiterer Lade- oder Entladeversuch kann nach Abschluss des laufenden Vorgangs wiederholt werden.

## Lokale Abnahme

Die Abnahme benötigt das .NET-11-SDK, PowerShell ab 7.4, eine veröffentlichte Release-API und ein beschreibbares Arbeitsverzeichnis. Sie startet die Release-Dateien im Entwicklungsprofil auf Loopback mit isolierten SQLite-Datenbanken und einem nur für diesen Lauf erzeugten API-Schlüssel. Herausgeber und Fremdherausgeber verwenden temporäre Schlüssel im Speicher.

```powershell
dotnet publish src/VertexBPMN.Api/VertexBPMN.Api.csproj -c Release -o D:/qualification/plugin-api
./scripts/verify-published-plugin.ps1 -PublishedApi D:/qualification/plugin-api/VertexBPMN.Api.dll -WorkDirectory D:/qualification/plugin-runs
```

Das Skript baut das Referenz-Plug-in gegen den veröffentlichten Vertrag, beobachtet Konstruktor, Initialisierung, Ausführung und Shutdown und prüft die Ablehnung fehlerhafter Dateien vor dem ersten weiteren Callback. Es gibt die Version des veröffentlichten Hosts und die Version des Referenz-Plug-ins aus. Das Skript enthält ein vollständiges Signierbeispiel mit .NET `SignedCms`. [Abnahmeskript](../../scripts/verify-published-plugin.ps1) · [Referenz-Plug-in](../../tests/Fixtures/TrustedPlugin/ReferencePlugin.cs)
