"""Summarize the bounded PostgreSQL/RabbitMQ/Chromium capacity profile."""
import csv
import json
import math
import statistics
import sys
from datetime import datetime
from pathlib import Path


def rows(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        return list(csv.DictReader(stream))


def instant(text):
    return datetime.fromisoformat(text.replace("Z", "+00:00"))


def percentile(values, p):
    ordered = sorted(values)
    return ordered[math.ceil(p * len(ordered)) - 1]


def main(root):
    phases = {r["phase"]: instant(r["utc"]) for r in rows(root / "phases.csv")}
    errors = []
    report = {"replicas": {"Studio": 1, "Api": 1}, "browser_identities": 3,
              "processes": {}, "latency_ms": {}, "errors": errors}
    for name, private_limit, managed_limit in (("Api", 256, 96), ("Studio", 384, 192)):
        paths = list(root.glob(f"VertexBPMN.{name}-*.csv"))
        if len(paths) != 1:
            errors.append(f"{name}: expected one process, observed {len(paths)}")
            continue
        records = rows(paths[0])
        before = [r for r in records if phases["warmup"] <= instant(r["utc"]) < phases["open"]]
        after = [r for r in records if phases["cooldown"] < instant(r["utc"]) <= phases["complete"]][-5:]
        load = [r for r in records if phases["open"] <= instant(r["utc"]) < phases["closing"]]
        if not (before and after and load):
            errors.append(f"{name}: missing samples for one or more phases")
            continue
        metrics = {"file": paths[0].name, "sample_count": len(records)}
        report["processes"][name] = metrics
        for field in ("working_bytes", "private_bytes", "managed_bytes", "gc_heap_bytes"):
            key = field.replace("_bytes", "_mib")
            baseline = statistics.median(int(r[field]) for r in before) / 2**20
            cooled = statistics.median(int(r[field]) for r in after) / 2**20
            metrics[key] = {"warm": round(baseline, 2), "load_peak": round(max(int(r[field]) for r in load) / 2**20, 2),
                            "cooled": round(cooled, 2), "delta": round(cooled - baseline, 2)}
        seconds = (instant(load[-1]["utc"]) - instant(load[0]["utc"])).total_seconds()
        metrics["load_allocation_mib_s"] = round((int(load[-1]["allocated_total_bytes"]) - int(load[0]["allocated_total_bytes"])) / 2**20 / seconds, 3)
        metrics["collections"] = [int(after[-1][f"gen{i}"]) - int(before[0][f"gen{i}"]) for i in range(3)]
        for field in ("circuits_active", "circuits_connected", "debug_locks"):
            metrics[field] = {"load_peak": max(int(r[field]) for r in load), "cooled": int(after[-1][field])}
        if metrics["private_mib"]["delta"] > private_limit or metrics["managed_mib"]["delta"] > managed_limit:
            errors.append(f"{name}: short-run retained-memory budget exceeded")
        if name == "Studio" and (metrics["circuits_active"]["load_peak"] < 3 or metrics["circuits_active"]["cooled"] or metrics["circuits_connected"]["cooled"]):
            errors.append("Studio: expected three concurrent circuits and release after retention")
        if name == "Api" and (metrics["debug_locks"]["cooled"] or int(after[-1]["debug_meter_seen"]) != 1):
            errors.append("Api: debugger locks retained or meter missing")
    latencies = rows(root / "latency.csv")
    for key in ("login", "editor", "debug_step", "process_start"):
        values = [float(r["milliseconds"]) for r in latencies if r["operation"] == key]
        if len(values) < (45 if key == "process_start" else 3):
            errors.append(f"{key}: incomplete operation count")
            continue
        report["latency_ms"][key] = {"count": len(values), "p50": percentile(values, .5),
                                     "p95": percentile(values, .95), "p99": percentile(values, .99)}
    starts = report["latency_ms"].get("process_start", {})
    if starts and (starts["p95"] >= 1000 or starts["p99"] >= 3000):
        errors.append("API process-start latency budget exceeded")
    database = rows(root / "database.csv")
    report["database"] = {}
    for key in ("active_subscriptions", "outbox_pending", "outbox_failed"):
        values = [int(r[key]) for r in database]
        report["database"][key] = {"peak": max(values), "final": values[-1]}
        if values[-1]:
            errors.append(f"Database: {key} remains nonzero after cooldown")
    report["cooldown_seconds"] = round((phases["complete"] - phases["cooldown"]).total_seconds(), 1)
    if report["cooldown_seconds"] <= 180:
        errors.append("Cooldown shorter than disconnected-circuit retention")
    (root / "summary.json").write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")
    return int(bool(errors))


if __name__ == "__main__":
    sys.exit(main(Path(sys.argv[1])))
