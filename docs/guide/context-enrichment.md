# Kontextdaten im BPMN-Service-Task

Die Implementierungen `contextEnrichment`, `dataEnrichment` und `externalDataFetch` schreiben Daten in Prozessvariablen. Dieses Beispiel liest den Namen und die Version der zuletzt bereitgestellten Prozessdefinition `order` im Mandanten der laufenden Instanz. Es speichert das Ergebnis in `orderInfo`.

```xml
<serviceTask id="readOrder" xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL"
             xmlns:z="http://zeebe.io/schema/zeebe/1.0">
  <extensionElements>
    <z:taskDefinition type="contextEnrichment"/>
    <z:taskHeaders>
      <z:header key="context:sourceType" value="database"/>
      <z:header key="context:query" value="definition:order"/>
      <z:header key="context:transform" value="{name: data.name, version: data.version}"/>
      <z:header key="context:resultVariable" value="orderInfo"/>
    </z:taskHeaders>
  </extensionElements>
</serviceTask>
```

| `context:sourceType` | Eingabe und Ergebnis |
| --- | --- |
| `database`, `db` | `context:query` akzeptiert `definition:<key>` oder `instance:<guid>`. Eine Definition liefert `id`, `key`, `name`, `version`. Eine Instanz liefert `id`, `definitionId`, `processId`, `state`, `revision`. `{variable}` kann den Schlüssel aus Prozessvariablen übernehmen. |
| `cache`, `memory` | `context:cacheKey` liest einen zuvor gespeicherten Datensatz. Zum Befüllen an der Datenbankabfrage denselben Schlüssel und eine positive `context:cacheTtl` in Sekunden setzen. Jede Datenbankabfrage liest den aktuellen Datensatz. Der Cache hält je API-Prozess bis zu 8 MiB. Nach Ablauf, Verdrängung, Neustart oder Wechsel der Replik kann der Eintrag fehlen. |
| `composite` | `context:query`, `context:cacheKey` und `context:sourceUrl` wählen unabhängig die Datenquellen `database`, `cache`, `api`. Das Ergebnis enthält für jede konfigurierte Quelle ein eigenes Feld. Datenbank und Cache verwenden denselben Laufzeitmandanten. |
| `api`, `rest`, `file`, `filesystem` | `context:sourceUrl` bezeichnet die externe URL bzw. die lokale Datei. Antwort und Datei sind auf jeweils 1 MiB begrenzt. |
| `mock` | Erzeugt explizit gekennzeichnete Beispieldaten mit `enrichmentSource = mock`. Im Standardmodus `replace` erhält die Ergebnisvariable den JSON-Text. |

`context:filter` wählt ein Feld über einen Punktpfad wie `$.database`. `context:transform` wertet anschließend einen FEEL-Ausdruck mit dem ausgewählten Wert in `data` aus. `replace` ersetzt die Ergebnisvariable, `merge` übernimmt die Felder eines Objekts und behält vorhandene andere Felder, `flatten` legt jedes Feld unter `context_<feld>` ab.

Fehlende Datensätze, Cache-Misses und ungültige Ausdrücke lassen die Service-Task standardmäßig fehlschlagen. Mit `context:failOnError=false` enthält die Ergebnisvariable ein Fehlerfeld. Zusammengesetzte Quellen führen einzelne Quellenfehler unter `errors` auf. Persistente BPMN- und CMMN-Instanzen und gespeicherte Jobs geben den Mandanten an den Handler weiter. Ein direkter Aufruf ohne Mandanten kann die Quellen `database`, `cache` und `composite` nicht lesen.
