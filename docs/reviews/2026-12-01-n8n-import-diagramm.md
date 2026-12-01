# N3 – Diagrammlayout

`N8nWorkflowImporter.cs` liest die Koordinaten jedes Originalknotens. Die DI-Erzeugung liegt in `N8nWorkflowImporter.Diagram.cs`. Beide Achsen verwenden den Faktor 0,75. Negative Koordinaten bleiben erhalten. Die hochgeladene Reihenfolge bestimmt weiterhin das Raster, sobald einem Knoten ein darstellbares Koordinatenpaar fehlt oder sich zwei Original-Shapes überlappen. Synthetische Knoten liegen im positionsbasierten Layout rechts der Originale.

Für rückwärts gerichtete Flüsse und Selbstschleifen ermittelt der Importer einen freien horizontalen Weg oberhalb des Modells. Die beiden Zuleitungen folgen bei Bedarf dem Rand der jeweils nächsten rechteckigen Shape-Grenze. `N8nDiagramTests.cs` prüft auch einen Weg mit dazwischenliegenden Shapes.

| ID | Zielwert | Nachweis | Status |
|---|---|---|---|
| N3-1 | ≥6 Fälle, x-Reihenfolge erhalten, keine Überlappungen | 6 Raster-Rückfälle sowie 16 Paarvergleiche für negative, gebrochene, gleiche und unterschiedliche x-Positionen | lokal getestet |
| N3-2 | 1 Shape je Flow-Node, ≥2 Wegpunkte je Kante, 0 Nullsegmente | `AssertGeometry` prüft Abmessungen, Referenzen, alle Segmentlängen und Überlappungen. `BackwardAndSelfEdgesAvoidInterveningShapes` prüft jedes Segment beider Umwege gegen die Shape-Innenflächen. Die Korpusprüfung verwendet in N4 dieselben Invarianten. | lokal getestet |
| N3-3 | 0 bestehende Layouttests geändert | Neue separate Testklasse. Der bestehende Rasterpfad beginnt weiter bei (120,120) und setzt sich bei (300,220) fort. | lokal geprüft |

Beim ersten Build des N3-Standes hat der Methodenlängen-Analyzer auch die abschließende Formatierung des N2-Aufrufmappings beanstandet. `MapCall` in `N8nWorkflowImporter.Nodes.cs` enthält jetzt dieselbe Zuordnung als eigene Methode. Das separate Review mit GPT-6 Astra (medium) hat Layout und Extraktion akzeptiert.

## Messwerte

Der vollständige Release-Build mit unveränderten Editor-Assets meldete 0 Warnungen und 0 Fehler. Der fokussierte Lauf mit den Klassenfiltern aus N1 und Microsoft Code Coverage bestand mit 137/137 Fällen. In der Layoutdatei wurden 82/82 Zeilen erreicht (100 %), in der Importer-Hauptdatei 231/248 (93,1 %) und in der Knotenzuordnung 72/73 (98,6 %). Für die übrigen Importdateien ergaben sich erneut 90,4–100 %. Formatprüfung der Layoutdateien und git diff --check erfolgreich.

Der CI-safe-Schritt bestand in 4 min 21 s mit 3.061 bestandenen Fällen, 8 übersprungenen Fällen und 0 Fehlern.

Die externe Abnahme ist offen. Der nächste Schritt ist die Golden-Prüfung aller Importergebnisse im Fixturekorpus, inklusive Leistungs- und Abdeckungsmessung.
