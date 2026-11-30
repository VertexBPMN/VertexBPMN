# Aufgaben im veröffentlichten Portal offline abschließen

Der Benutzer meldet sich online an und öffnet den Posteingang. Bei unterbrochener Verbindung speichert **Complete** die Absicht, die zuvor geladene Aufgabe abzuschließen. Die lokale Queue enthält die Aufgaben-ID, Revision, den Hash des Formularschemas und den Idempotenzschlüssel. Die Obergrenze beträgt 50 Einträge je Benutzer und Mandant. Ein Abschluss, für den neue Formularwerte erforderlich sind, benötigt die Online-Eingabe.

Bei aktiviertem OIDC wendet der Portalhost für seine lokale SQLite-Sitzungsdatenbank standardmäßig die vorhandenen EF-Migrationen beim Start an. Für PostgreSQL übernimmt der Betreiber die Migration im Deployment. `Database:ApplyMigrationsOnStartup` legt das Verhalten explizit fest. Der Prozess benötigt bei aktivierter Startmigration die passenden Datenbankrechte.

Beim Wiederverbinden bestimmt der Portalserver den aktuellen Benutzer und Mandanten. Für diesen Besitzer holt der Browser einen Antiforgery-Token und überträgt die offenen Abschlüsse. Nach erfolgreicher Bestätigung entfernt er den Eintrag. Eine abgelaufene Sitzung lässt den Entwurf stehen. Konflikte bleiben im Posteingang sichtbar, bis der Benutzer sie verwirft und die aktuelle Aufgabe erneut lädt.

## Lokale Browserabnahme

Die Prüfung benötigt den früher veröffentlichten Portalstand, den aktuellen Portalstand und eine weitere Veröffentlichung mit eigener Service-Worker-Version. Die dritte Veröffentlichung dient dem Upgrade bei gefüllter Queue. Den Wert setzt die SDK-Eigenschaft `ServiceWorkerAssetsManifestVersion`. Hinzu kommen das gebaute UI-Testprojekt mit Playwright, eine lokale Chromium-Installation und der isolierte Keycloak-Testrealm mit `-SecurityAcceptance`. Der Realm benötigt den Portal-Callback `http://localhost:5264/signin-oidc`. Die Anwendung verwendet standardmäßig die OIDC-Scopes `openid` und `profile`. Der lokale Realm liefert Mandant und Rollen über seinen voreingestellten Client-Scope `vertexbpmn-claims`. Weitere Scopes lassen sich über `Oidc:Scopes` konfigurieren.

Im selben Prozess müssen `VERTEXBPMN_KEYCLOAK_STUDIO_CLIENT_SECRET` und `VERTEXBPMN_KEYCLOAK_TEST_USER_PASSWORD` die Werte des isolierten Realms enthalten. Das Skript legt pro Lauf eigene SQLite-Datenbanken im Ergebnisverzeichnis an. Es startet den API-Prozess und nacheinander die drei Portalversionen am selben Origin.

```powershell
./scripts/test-portal-offline.ps1 -PreviousPublish $previousPortal -CurrentPublish $currentPortal -NextPublish $nextPortal -ResultsDirectory $results -LocalAuthority $localRealm -ChromiumExecutable $chromium
```

Der Browser prüft Installation und Offline-Neuladen der Shell, den Wechsel des Service-Worker-Caches, die Anmeldung über den Posteingang und die Queue bei Benutzer- und Mandantenwechsel. Nach einem erfolgreichen Replay zählt er die gespeicherten Task- und Prozessabschlussereignisse. Ein konkurrierender Claim erzeugt einen sichtbaren Revisionskonflikt. [Browservertrag](../../tests/VertexBPMN.Studio.UiTests/published-portal-offline.mjs)
