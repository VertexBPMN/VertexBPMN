# N4 – Abdeckung des n8n-Importkorpus

46 synthetische Fixtures und 1 anonymisierter Nutzerexport. Gezählt werden Berichtseinträge. Die Zeilen für Workflow-Einstellungen und Verbindungen sind Zusatzdiagnosen. IF und Switch sind mit synthetischen Exportformaten geprüft. Der reale Export enthält keinen dieser Knoten.

| Knotentyp | Migrated | NeedsReview | Unsupported |
|---|---:|---:|---:|
| community.webhook | 0 | 0 | 1 |
| connection | 0 | 2 | 0 |
| n8n-nodes-base.airtable | 0 | 0 | 1 |
| n8n-nodes-base.code | 0 | 0 | 1 |
| n8n-nodes-base.cron | 0 | 2 | 0 |
| n8n-nodes-base.errorTrigger | 0 | 0 | 1 |
| n8n-nodes-base.executeWorkflow | 0 | 1 | 0 |
| n8n-nodes-base.function | 0 | 0 | 2 |
| n8n-nodes-base.hackerNews | 0 | 0 | 1 |
| n8n-nodes-base.httpRequest | 9 | 5 | 0 |
| n8n-nodes-base.httpRequestTool | 0 | 0 | 1 |
| n8n-nodes-base.if | 14 | 1 | 0 |
| n8n-nodes-base.interval | 0 | 1 | 0 |
| n8n-nodes-base.lingvaNex | 0 | 0 | 1 |
| n8n-nodes-base.manualTrigger | 4 | 0 | 0 |
| n8n-nodes-base.merge | 0 | 2 | 0 |
| n8n-nodes-base.noOp | 38 | 0 | 0 |
| n8n-nodes-base.respondToWebhook | 0 | 1 | 0 |
| n8n-nodes-base.scheduleTrigger | 0 | 1 | 0 |
| n8n-nodes-base.set | 0 | 3 | 0 |
| n8n-nodes-base.splitInBatches | 0 | 0 | 1 |
| n8n-nodes-base.stopAndError | 0 | 0 | 1 |
| n8n-nodes-base.switch | 1 | 1 | 0 |
| n8n-nodes-base.vonage | 0 | 0 | 1 |
| n8n-nodes-base.wait | 2 | 2 | 0 |
| n8n-nodes-base.webhook | 0 | 2 | 0 |
| workflow | 0 | 2 | 0 |
