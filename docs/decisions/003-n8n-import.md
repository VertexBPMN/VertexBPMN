# ADR 003 – n8n-Import ohne implizite Verhaltensänderungen

**Stand** 1. Dezember 2026. **Geltung** n8n → BPMN in Application, REST, SDK, CLI und Studio. **Status** Entscheidungen für die Umsetzung.

| Entscheidung | Begründung | Verworfene Alternative |
|---|---|---|
| DN1 Ein Knoten erhält nur bei vollständiger Umsetzung seines unterstützten Verhaltens `Migrated`. Bekannte, manuell zu ergänzende Semantik ergibt `NeedsReview`, nicht unterstützte Implementierungen `Unsupported`. | Die Disposition steuert die manuelle Abnahme. Eine einzelne übersetzbare Teilbedingung kann den falschen Zweig freigeben. | Bestmögliche Teilübersetzung als Erfolg zählen. |
| DN2 Vollständige Typnamen vergleichen und unterstützte Parameterformen prüfen. | Der Namensbestandteil „webhook“ bezeichnet sowohl Auslöser als auch Antworten. | Substring-, Suffix- oder Plugin-Heuristiken. |
| DN3 Den Code als zusätzliche optionale Eigenschaft führen. | Alte Aufrufer können Konstruktoren, Dekonstruktion und bestehende JSON-Felder weiterverwenden. Vorhandene Meldungstexte sind Bestandteil der Ausgabe. | Positionale Records um einen Parameter erweitern. |
| DN4 Positionen im Importer übernehmen und bei fehlenden, ungültigen oder überlappenden Koordinaten das bestehende Raster verwenden. | Der vorhandene Layoutdienst liegt in Engine, verarbeitet BPMN und kennt keine n8n-Quellpositionen. Engine referenziert Application. Für diese Geometrie ist kein weiterer Port nötig. | Umgekehrter Projektverweis (Zyklus), neuer DI-Port oder Layoutbibliothek. |
| DN5 Nur ausdrücklich erlaubte Metadaten ausgeben. | Code- und Credentialwerte, Header und Bodies gehören weder ins Diagramm noch in Berichte. Referenzen aus dem Zielmandanten von gelieferten Credentialparametern unterscheiden. | Unbekannte Parameter zur späteren Rekonstruktion als JSON anhängen. |
| DN6 Nur geprüfte Referenzen auf JSON-Felder und vollständig unterstützte Operatoren übersetzen. Konfiguration und Literalwerte validieren, bevor ein Ausdruck entsteht. | Importierte Zeichenketten dürfen keine ausführbaren Anweisungen liefern. | n8n-Ausdrücke ausführen, JavaScript kopieren oder unbekannte Operatoren weglassen. |
| DN7 Versionierte synthetische Fixtures und gesondert ausgewiesene reale Abdeckung verwenden. | Synthetische Fälle können Grenzbedingungen isolieren. Ein realer Export belegt ausschließlich die darin vorkommenden Formate. | Ungeprüfte Vorlagen übernehmen oder synthetische Fälle als reale Abdeckung zählen. |

Die persistente Engine löst ein `calledElement` als Definitionsschlüssel im Mandanten auf. Eine n8n-Workflow-ID ist kein Nachweis für eine solche Zuordnung. Wiederkehrende Auslöser erfordern den Nachweis der selbstständigen Auslösung und Wiederholung. Eine beim manuellen Start durchlaufene Timer-Startdefinition genügt dafür nicht.

Keine neue Paketabhängigkeit. Timer-Scheduling und die Ausführung importierter Skripte bleiben außerhalb des Auftrags.
