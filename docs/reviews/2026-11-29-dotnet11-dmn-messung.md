# A8 · Speicher und Laufzeit der DMN-Auswertung

## Messaufbau

Der Release-Runner wertet dieselben Eingaben auf zwei Wegen aus. `reparse` verwendet wie der bisherige DecisionService bei jedem Aufruf `DmnDecisionGraph.Parse(xml, key).Evaluate(inputs)`. `cache` ruft den von der Anwendung verwendeten `DmnDecisionGraphCache.GetOrParse(tenant, key, xml)` auf und wertet den zurückgegebenen Graphen aus. Beide prüfen für jeden Messpunkt das fachliche Ergebnis.

Die kleine UNIQUE-Tabelle besitzt eine Eingabe, eine Regel und den Ausdruck `x + 1`. Bei `x = 2` ist das Ergebnis 3. Der zweite Graph enthält 24 voneinander unabhängige Entscheidungen und eine Summenentscheidung. Bei derselben Eingabe ist das Ergebnis 324. XML-Erzeugung, Repository-Zugriff und Schreiben der Entscheidungshistorie liegen außerhalb des gemessenen Abschnitts.

Jeder Aufruf startet einen eigenen .NET-11-Release-Prozess. Die Kaltmessung umfasst die erste Auswertung samt erstmaliger JIT- und FEEL-Initialisierung. Der Prozessstart selbst liegt vor dem Messpunkt. Die Warmmessung führt vor jeder Messreihe zehn Auswertungen durch. Bei den Modellwechseln ändern sich Decision-Key und XML-Inhalt bei jeder Auswertung. Der parallele Lauf arbeitet mit bis zu vier Threads und 16 Aufwärmauswertungen.

Die Laufzeit stammt aus `Stopwatch`, die Allokation aus `GC.GetAllocatedBytesForCurrentThread()` unmittelbar um die synchrone Auswertung. Die Heap-Differenz vergleicht zwei vollständige verwaltete Sammlungen vor und nach der Reihe bei weiterhin erreichbarem Cache. Sie umfasst auch Arbeitsspeicher, den FEEL-Laufzeit und Framework behalten. Negative Differenzen können durch inzwischen freigegebene Objekte entstehen.

```powershell
dotnet build tests/PerformanceRunner/PerformanceRunner.csproj -c Release
./scripts/measure-dmn-evaluation.ps1 > dmn-measurements.jsonl
```

Die Ergebnisdatei enthält je Prozess die PID, das Modell, den Modus, die Laufnummer, die Zahl der Auswertungen, Bytes pro Auswertung, die Heap-Differenz, alle Laufzeitmesspunkte und Laufzeitperzentile in Mikrosekunden. Der Runner verwendet den nächsthöheren Rang. Das Skript wechselt die Reihenfolge der beiden Varianten zwischen Wiederholungen.

## Cache-Vertrag

Die Anwendungsregistrierung teilt höchstens 32 Graphen. Der Cache begrenzt die Summe der UTF-16-Zeichen von XML, Decision-Key und Tenant-ID auf 524.288, entsprechend 1 MiB Zeicheninhalt. XML-Baum, Nachschlagetabellen, Objektköpfe und FEEL-Auswertungszustände beanspruchen zusätzlichen Speicher. Für eingehende größere Modelle verwendet der Dienst die reguläre Einzelauswertung. Ein Cache-Eintrag gehört genau einem Mandanten und einem Decision-Key. Der Vergleich des gespeicherten und aktuellen XML erfolgt ordinal über den gesamten Inhalt.

Eine geänderte Definition ersetzt beim nächsten Zugriff den alten Eintrag. Bei Platzbedarf verdrängt der Cache den am längsten ungenutzten Graphen. Für denselben Eintrag teilen parallele Aufrufer einen Parsevorgang. Unterschiedliche Modelle werden außerhalb der Cache-Sperre geparst. Fehlgeschlagene Einträge geben ihren Platz wieder frei. Laufende Auswertungen können einen inzwischen verdrängten Graphen bis zum Ende ihres Aufrufs halten.

## Ergebnis am 29. November 2026

Auf Windows 11 Enterprise Build 26300, Intel Core i7-11850H, 31,7 GiB RAM und SDK 11.0.100 liefen 56 getrennte Release-Prozesse. Jede Tabellenvariante lieferte 9 kalte und 288 warme Beobachtungen, jede Graphvariante 9 kalte und 48 warme. Die folgenden Perzentile fassen die einzelnen Laufzeiten aller drei Wiederholungen je Warmvariante zusammen. Bei neun Kaltstarts entsprechen p95 und p99 dem größten Einzelwert. Während der Messung liefen weitere Entwicklungsaufgaben auf dem Rechner. Die Werte beschreiben dieses lokale Profil. [Rohmessungen](2026-11-29-dotnet11-dmn-messwerte.jsonl)

| Modell | Zustand | Verfahren | p50 ms | p95 ms | p99 ms | B/Auswertung | Heap-Differenz B¹ |
| --- | --- | --- | ---: | ---: | ---: | ---: | ---: |
| Tabelle | kalt | Parse je Aufruf | 2.356,57 | 8.464,12 | 8.464,12 | 14.660.653 | 11.010.296 |
| Tabelle | kalt | Cache | 2.567,45 | 11.473,37 | 11.473,37 | 14.677.389 | 11.017.280 |
| Tabelle | warm | Parse je Aufruf | 41,42 | 64,63 | 71,27 | 559.441 | 24.984 |
| Tabelle | warm | Cache | 27,64 | 41,91 | 50,03 | 305.297 | 4.608 |
| Graph | kalt | Parse je Aufruf | 5.275,61 | 6.114,10 | 6.114,10 | 94.771.905 | 12.911.464 |
| Graph | kalt | Cache | 6.288,10 | 9.184,97 | 9.184,97 | 94.776.873 | 12.940.776 |
| Graph | warm | Parse je Aufruf | 1.042,74 | 1.455,58 | 1.665,44 | 79.720.897 | 4.272 |
| Graph | warm | Cache | 1.033,35 | 2.262,98 | 2.835,18 | 73.735.562 | 2.800 |

¹ Median der pro Prozess erhobenen Differenzen. Bei warmen Wiederholungen war die gemessene Definition vor der ersten Heap-Abfrage bereits aufgewärmt.

| Wechselnde Definitionen | Parallelität | B/Auswertung ohne / mit Cache | Heap-Differenz B ohne / mit Cache |
| ---: | ---: | ---: | ---: |
| 128 | 1 | 559.439 / 559.663 | 38.760 / 165.688 |
| 256 | 1 | 559.432 / 559.691 | 17.184 / 158.464 |
| 128 | bis 4 | 560.479 / 563.815 | 158.096 / 571.488 |
| 256 | bis 4 | 559.964 / 561.758 | 176.720 / 539.568 |

Die kleine wiederholt verwendete Tabelle rechtfertigt die begrenzte Wiederverwendung. Die Allokation sank um 45,4 %, die gepoolte p50 um 33,3 %. Alle drei warmen Cache-Prozesse lagen mit ihren Medianen zwischen 26,2 und 33,5 ms gegenüber 41,2 bis 41,5 ms beim erneuten Parsen. Beim großen Graphen sank die Allokation um 7,5 %. Seine p95 und p99 stiegen im lokalen Lauf deutlich. Für Kaltstarts oder die Latenz großer Graphen ergibt sich aus dieser Messung kein Beschleunigungsversprechen.

Bei ständig wechselnden Modellen bringt der Cache zusätzliche Verwaltungskosten mit. Der parallele Lauf hielt nach 256 verschiedenen Tabellen rund 527 KiB zusätzlich zum aufgewärmten Ausgangsheap, nach 128 Tabellen rund 558 KiB. Ein separater Vertrag prüft die konfigurierten Eintrags- und Zeichenobergrenzen während konkurrierender Zugriffe sowie die unabhängigen fachlichen Ergebnisse je Aufruf. Die Werte sind keine Heap-Obergrenze für beliebige DMN-Modelle. [Cache-Verträge](../../tests/VertexBPMN.Tests/Integration/Bpmn/DecisionGraphCacheTests.cs)

Der gepinnte DMN-TCK bestand nach der Änderung mit 3.391/3.391 Fällen auf Compliance Level 2 und 3. Der Runner verwendet die Anwendungscache-Implementierung für einzelne Modelle und hält den vorhandenen Importpfad für Modellverbünde bei. Die vier zusätzlichen Cache-Verträge für Mandanten, Redeployment, Verdrängung, Parsefehler und parallele Auswertungen bestanden ebenfalls. [Gepinnte TCK-Revision](../../eng/dmn-tck.version) · [TCK-Runner](../../tests/VertexBPMN.DmnTckRunner/Program.cs)

## Konformität nach der Cache-Änderung

Der Release-Runner führte den gepinnten DMN-TCK an Revision `20274cd2ba9cad805db6114f331c743f4b2603a1` vollständig aus. Alle 3.391 Fälle der Compliance-Levels 2 und 3 bestanden, ohne Fehler. Der Runner prüfte vorab den Fingerabdruck des Korpus und anschließend die Gesamtzahl. Für ein bereitgestelltes Modell verwendet er denselben geparsten Graphen für alle darin adressierten Entscheidungen. Modelle mit expliziten Importen werden mit ihren abhängigen Definitionen geladen. [Abnahmeskript](../../scripts/verify-dmn-tck.ps1)
