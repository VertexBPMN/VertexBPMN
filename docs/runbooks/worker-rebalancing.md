# Worker registrieren und Arbeit zuweisen

Die Load-Balancer-API verwendet den Workerbestand der Runtime-Datenbank. Alle API-Replikate benötigen dieselbe Runtime-Datenbank und für Änderungen an der Lastverteilung eine gemeinsame Dependency Registry.

1. Ein Administrator registriert den Worker mit `POST /api/load-balancer/workers`. Der Body enthält `workerId`, `hostName`, `port`, `supportedNodeTypes` und die positive `maxCapacity`.
2. `POST /api/load-balancer/workers/{workerId}/heartbeat` aktualisiert die Erreichbarkeit und die vom Worker gemeldete laufende Arbeit (`currentLoad`). Der Server setzt den Zeitstempel. Standardmäßig gilt ein Worker zwei Minuten lang als erreichbar.
3. `POST /api/load-balancer/rebalance` weist ausstehende verteilte Tokens an erreichbare Worker mit passendem Knotentyp zu. Bereits zugewiesene wartende Arbeit belegt bis zur Ausführung zusätzliche Kapazität. Die Antwort enthält in `rebalancedTokens` die Anzahl der dauerhaft geänderten Zuweisungen.
4. `GET /api/load-balancer/workers/{workerId}/health` liefert Heartbeat, gemeldete Auslastung und Kapazität. `GET /api/load-balancer/config` und `PUT /api/load-balancer/config` lesen und speichern unter anderem Strategie und Worker-Timeout.

Eine bestehende Zuweisung bleibt erhalten, solange der Besitzer erreichbar oder die Zuweisung jünger als das konfigurierte Timeout ist. Externe Aufträge bleiben unter der Kontrolle ihres eigenen Lease-Protokolls. Ein Durchlauf liest den Rückstand seitenweise mit bis zu 64 Token-IDs und Revisionsständen. Jeder Zuweisungsversuch prüft Besitzer, Zustand, Workerrevision und freie Kapazität in der Datenbank. Ein weiterer Aufruf kann bei Auflösung einer konkurrierenden Registrierung oder nach einem Verbindungsabbruch fortfahren.

Die persistente verteilte Engine prüft die gelieferte Tokenrevision vor der Verarbeitung. Nachfolgetoken und Einträge der Runtime-Outbox verwenden dieselbe Datenbanktransaktion. Externe Verbraucher verwenden für eigene Geschäftseffekte weiterhin ihre vertraglichen Idempotenzschlüssel.
