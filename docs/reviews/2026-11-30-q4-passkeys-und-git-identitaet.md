# Q4 · Lokale Passkeys und Git-Identität auf .NET 11

Die Browserabnahme am 30. November 2026 verwendete Chromium, eine veröffentlichte Studio-Assembly, die API auf Kestrel und einen eigenen Keycloak-26.7.3-Realm mit PostgreSQL unter WSLC. Die drei Browserbenutzer und alle Zugangsdaten wurden für diesen Lauf erzeugt. Chromium stellte einen virtuellen CTAP2-Authentikator mit residentem Schlüssel und Benutzerverifikation für die Relying Party `localhost` bereit.

| Fall | Fachliches Ergebnis | Laufzeit |
| --- | --- | ---: |
| T13 | Registrierung erzeugt genau ein Passkey-Credential. Nach Abmeldung gelang die Anmeldung ohne Passwort. Der Signaturzähler stieg, Mandant und lesender API-Zugriff blieben korrekt. | 88,556 s |
| T14 | Die von Studio initiierte Registrierung verwendet eine Pushed Authorization Request. Ein Abbruch lässt die Sitzung nutzbar. Der nächste Versuch legt das Credential an. Ein externer Rücksprung wird abgefangen. | 77,894 s |
| T15 | Nach Entfernen des Mandanten wurde der Passkey erneut verwendet. Studio verweigerte die Sitzung, der Refresh-Endpunkt antwortete mit HTTP 401. | 66,685 s |

Das xUnit-Ergebnis enthält drei bestandene Fälle, null Fehler und null Skips in 233,454 Sekunden. Der Test verwendet echte OIDC-Anfragen, Browser-Cookies, WebAuthn-Operationen und die API. Physische Sicherheitsschlüssel, die Ziel-Relying-Party, Geräteverlust, Recovery und die dort geltenden MFA-Regeln bleiben offen. [T13](../../tests/VertexBPMN.Studio.UiTests/KeycloakOidcSecurityAcceptanceTests.Passkeys.cs) · [T14 und T15](../../tests/VertexBPMN.Studio.UiTests/KeycloakOidcSecurityAcceptanceTests.PasskeyActions.cs)

## Git-Identität

Der separat gestartete MTP-Vertrag `Real_keycloak_rechecks_roles_user_state_tenant_and_protected_credentials` bestand mit einem ausgeführten Fall, null Fehlern und null Skips in 1 Minute 58,406 Sekunden. Er prüft direkt zugewiesene und geerbte Client-Rollen, deaktivierte oder gelöschte Benutzer, Mandantenwechsel sowie ungültige und rotierte Credentials gegen den echten lokalen Keycloak. Nach Berechtigungsentzug lehnt der Executor den bereits angenommenen und beanspruchten Commit-Auftrag vor dem Git-Zugriff ab. Die Testdaten für Credentials und Audit liegen in relationalen SQLite-Speichern. Ein erfolgreicher Remote-Push oder die Wiederherstellung nach Neustart gehört zu einem anderen Vertrag. [Git-Identitätsabnahme](../../tests/VertexBPMN.SourceControl.Tests/KeycloakGitLocalAcceptanceTests.cs)

Der Runner bestätigte beide Testprozesse nach 11 Minuten 23,591 Sekunden. Anschließend waren beide zugehörigen Container, das Netzwerk und das Datenvolume laut WSLC-Inspektion entfernt. Auf allen drei Hostports gab es keinen Listener mehr. Der äußere lokale Sammelaufruf gab den letzten WSLC-Status 1 für das erwartungsgemäß fehlende Containerobjekt weiter. Eine separate Abschlussprüfung wertete die Browser-XML, das MTP-Protokoll, die vier erwarteten WSLC-Fehlmeldungen und die drei freien Ports aus und endete mit Exitcode 0. Die einschließlich Studio-Veröffentlichung aufbewahrten lokalen Abnahmedateien belegen 133.947.320 Byte.

## Wiederholen

Nach aktuellem Release-Build von API, Studio, UI- und SourceControl-Tests genügt folgender Aufruf mit den vier im lokalen Runbook beschriebenen, temporären Prozess-Secrets. Das Ergebnisverzeichnis enthält die Studio-Veröffentlichung und `acceptance.xml`. Ein frischer Instanzname isoliert die Container, das Netzwerk und das Datenvolume. Die Ports 51870, 5263 und 58080 müssen frei sein.

```powershell
./scripts/keycloak-oidc-e2e.ps1 -TestInstance $newInstanceName -PasskeyAcceptance -GitIdentityAcceptance -NoBuild -ResultsDirectory $newEvidenceDirectory
```

Für diesen Lauf lagen `TEMP`, die API-Datenbanken und die Prüfausgaben auf dem Datenlaufwerk. [Runner](../../scripts/keycloak-oidc-e2e.ps1) · [Voraussetzungen und Git-Vertrag](../testing/git-keycloak-local-acceptance.md)
