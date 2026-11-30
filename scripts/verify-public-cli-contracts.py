"""Exercise the installed NuGet CLI against fresh SQLite stores and a real local API."""
import argparse
import json
import os
import platform
import re
import secrets
import socket
import sqlite3
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
import xml.etree.ElementTree as ET
from contextlib import closing
from pathlib import Path


def free_port():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


def fixtures(folder):
    bpmn = """<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:cli">
      <process id="cliFlow" isExecutable="true"><startEvent id="start"/><task id="work"/><endEvent id="end"/>
      <sequenceFlow id="one" sourceRef="start" targetRef="work"/><sequenceFlow id="two" sourceRef="work" targetRef="end"/></process></definitions>"""
    (folder / "flow.bpmn").write_text(bpmn, encoding="utf-8")
    (folder / "invalid.bpmn").write_text(bpmn.replace('targetRef="end"', 'targetRef="missing"'), encoding="utf-8")
    (folder / "score.dmn").write_text("""<definitions xmlns="https://www.omg.org/spec/DMN/20191111/MODEL/" id="defs" name="Rules" namespace="urn:cli">
      <decision id="score" name="score"><decisionTable id="table"><input id="in"><inputExpression typeRef="number"><text>x</text></inputExpression></input>
      <output name="value" typeRef="string"/><rule><inputEntry><text>-</text></inputEntry><outputEntry><text>"ok"</text></outputEntry></rule>
      </decisionTable></decision></definitions>""", encoding="utf-8")
    (folder / "case.cmmn").write_text("""<definitions xmlns="http://www.omg.org/spec/CMMN/20151109/MODEL" targetNamespace="urn:cli">
      <case id="case1" name="CLI Case"><casePlanModel id="plan" name="Plan"><planItem id="item" definitionRef="review"/>
      <humanTask id="review" name="Review"/></casePlanModel></case></definitions>""", encoding="utf-8")
    for name, value in {
        "form.json": {"components": [{"key": "note", "type": "textfield"}]},
        "vars.json": {"note": "payload"},
        "workflow.json": {"name": "Workflow", "nodes": [{"name": "Start", "type": "n8n-nodes-base.manualTrigger",
                          "typeVersion": 1, "parameters": {}, "position": [0, 0]}], "connections": {}},
        "openapi.json": {"openapi": "3.0.3", "info": {"title": "CLI contract", "version": "1"},
                        "servers": [{"url": "https://example.invalid"}], "paths": {"/orders": {
                        "get": {"operationId": "listOrders", "responses": {"200": {"description": "ok"}}}}}},
    }.items():
        (folder / name).write_text(json.dumps(value), encoding="utf-8")


class Contract:
    def __init__(self, tool, folder, env, result):
        self.tool, self.folder, self.env, self.result = tool, folder, env, result

    def run(self, label, args, marker, code=0, overrides=None, stdin=None):
        invocation = ["dotnet", str(self.tool)] if self.tool.suffix == ".dll" else [str(self.tool)]
        out = subprocess.run([*invocation, *args], input=stdin, cwd=self.folder,
                             env=self.env | (overrides or {}), capture_output=True, text=True,
                             encoding="utf-8", errors="replace", timeout=120)
        text = out.stdout + "\n" + out.stderr
        passed = out.returncode == code and re.search(marker, text, re.IGNORECASE) is not None
        self.result.append({"case": label, "exit": out.returncode, "expected_exit": code, "passed": passed})
        print(f"{label} exit={out.returncode} {'PASS' if passed else 'FAIL'}", flush=True)
        if not passed:
            # Keep process output, one-time trigger secrets and credential arguments out of the report.
            print(f"Expected exit {code} and output matching {marker!r}", flush=True)
        return text

    def stored_models(self):
        registered = {}
        for filename, table, key, column, condition, xml in [
                ("Decision", "DecisionDefinitions", "score", "DmnXml", '"TenantId" IS NULL', "score.dmn"),
                ("Bpmn", "CaseDefinitions", "case1", "CmmnXml", '"TenantId" = \'default\'', "case.cmmn")]:
            with closing(sqlite3.connect(f"file:{(self.folder / (filename + '.db')).as_posix()}?mode=ro", uri=True)) as db:
                row = db.execute(f'SELECT "{column}" FROM "{table}" WHERE "Key"=? AND {condition}', (key,)).fetchone()
                registered[xml] = row is not None and row[0] == (self.folder / xml).read_bytes().decode("utf-8")
        return registered

    def models(self):
        self.run("help", ["--help"], "execute-id")
        self.run("unknown-command", ["unknown-cli-verb"], "Unknown command", 2)
        self.run("interactive-help-exit", [], "VertexBPMN CLI", stdin="help\nexit\n")
        self.clear_terminal()
        self.run("validate", ["validate", "flow.bpmn"], "BPMN is valid")
        self.run("validate-invalid", ["validate", "invalid.bpmn"], "BPMN is invalid")
        self.run("validate-missing-file", ["validate", "missing.bpmn"], "File not found", 2)
        self.run("register-bpmn", ["register-bpmn", "cliFlow", "flow.bpmn"], "BPMN registered: cliFlow")
        self.run("execute-id", ["execute-id", "cliFlow"], "EndEvent: end")
        self.run("execute-id-unknown", ["execute-id", "absent"], "Error:", 1)
        self.run("execute", ["execute", "flow.bpmn"], "EndEvent: end")
        for command in ["execute", "execute-case", "deploy-bpmn", "deploy-dmn", "deploy-form", "test-run",
                        "register-bpmn", "register-dmn", "register-cmmn", "import-n8n"]:
            self.run(command + "-missing-arguments", [command], "Missing arguments", 2)
        self.run("deploy-bpmn", ["deploy-bpmn", "flow.bpmn", "default"], "BPMN deployed: cliFlow")
        self.run("deploy-dmn", ["deploy-dmn", "score.dmn", "default"], "DMN deployed: score")
        self.run("deploy-form", ["deploy-form", "form.json"], "Form deployed: form")
        self.run("deploy-form-duplicate", ["deploy-form", "form.json"], "already exists", 1)
        self.run("test-run", ["test-run", "flow.bpmn", "vars.json", "default"], "Test run started")
        self.run("test-run-replay", ["test-run", "flow.bpmn", "vars.json", "default", "--use-recorded-outputs"], "EndEvent: end")
        self.run("register-dmn", ["register-dmn", "score", "score.dmn"], "DMN registered: score")
        self.run("register-cmmn", ["register-cmmn", "case1", "case.cmmn"], "CMMN registered: case1")
        self.run("execute-case", ["execute-case", "case.cmmn"], "DistributedCaseExecution")
        self.run("import-n8n", ["import-n8n", "workflow.json", "converted.bpmn"], "n8n workflow imported")
        if ET.parse(self.folder / "converted.bpmn").find(".//{*}process") is None:
            raise RuntimeError("n8n import produced no BPMN process")
        self.run("status", ["status"], "Engine: Distributed")
        self.run("pending", ["pending"], "Execution tokens:")
        self.run("workers", ["workers"], "No active workers|[0-9]+/[0-9]+ on")
        for command in ["workers", "pending"]:
            self.run(command + "-simple", [command], "requires ProcessEngine", 2,
                     {"VERTEXBPMN_ProcessEngine__Type": "Simple"})

    def clear_terminal(self):
        # Console.Clear needs an actual terminal output handle, including on headless Windows.
        input_file = self.folder / "repl.txt"
        input_file.write_text("clear\nquit\n", encoding="utf-8")
        options = {"cwd": self.folder, "env": self.env, "timeout": 120}
        if os.name == "nt":
            startup = subprocess.STARTUPINFO()
            startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
            startup.wShowWindow = subprocess.SW_HIDE
            child = "import subprocess,sys; f=open('repl.txt'); sys.exit(subprocess.run([sys.argv[1]], stdin=f).returncode)"
            result = subprocess.run([sys.executable, "-c", child, str(self.tool)],
                                    creationflags=subprocess.CREATE_NEW_CONSOLE, startupinfo=startup, **options)
        else:
            master, slave = os.openpty()
            try:
                with input_file.open() as commands:
                    result = subprocess.run([str(self.tool)], stdin=commands, stdout=slave, stderr=slave, **options)
            finally:
                os.close(slave)
                os.close(master)
        self.result.append({"case": "interactive-clear-quit", "exit": result.returncode,
                            "expected_exit": 0, "passed": result.returncode == 0})

    def settings(self):
        self.run("config-set", ["config", "set", "Q5__Value", "alpha"], "Configuration saved")
        self.run("config-get", ["config", "get", "Q5__Value"], "alpha")
        self.run("config-list", ["config", "list"], "alpha")
        self.run("config-remove", ["config", "remove", "Q5__Value"], "Configuration removed")
        self.run("config-missing", ["config", "get", "Q5__Value"], "not found", 2)
        cred = self.run("credential-create", ["credential", "create", "Q5-key", "apiKey",
                        json.dumps({"key": secrets.token_hex(16)})], "Credential created")
        cid = re.search(r"Credential created:\s*(\S+)", cred).group(1)
        self.run("credential-list", ["credential", "list"], re.escape(cid))
        self.run("credential-rotate", ["credential", "rotate", cid, "key", secrets.token_hex(16)], "rotated")
        self.run("credential-wrong-tenant", ["credential", "rotate", cid, "key", "inert", "other"], "not found", 2)
        conn = self.run("connector-create", ["connector", "create", "Q5-config", "http",
                        "https://example.invalid", cid], "Connector created")
        connector = re.search(r"Connector created:\s*(\S+)", conn).group(1)
        self.run("connector-list", ["connector", "list"], re.escape(connector))
        self.run("connector-test", ["connector", "test", connector], "Connector test: success")
        self.run("connector-wrong-tenant", ["connector", "test", connector, "other"], "not found", 2)
        self.run("connector-import-openapi", ["connector", "import-openapi", "openapi.json"], "Migrated: listOrders")
        self.run("connector-invalid-openapi", ["connector", "import-openapi", "vars.json"], "paths", 1)
        self.run("template-list", ["template", "list"], "listOrders")
        self.run("template-invalid-subcommand", ["template", "invalid"], "Usage:", 2)

    def triggers(self):
        created = self.run("trigger-create", ["trigger", "create", "Q5-hook", "cliFlow", "default"], "Trigger registered")
        tid = re.search(r"Trigger registered:\s*(\S+)", created).group(1)
        secret = re.search(r"shown once\):\s*(\S+)", created).group(1)
        self.run("trigger-list", ["trigger", "list", "default"], re.escape(tid))
        self.run("trigger-invoke-denied", ["trigger", "invoke", tid, "wrong"], "failed", 2)
        self.run("trigger-invoke", ["trigger", "invoke", tid, secret, "{}", "q5-webhook"], "Process started")
        self.run("trigger-disable", ["trigger", "disable", tid, "default"], "disabled")
        self.run("trigger-disabled-invoke", ["trigger", "invoke", tid, secret], "failed", 2)
        self.run("trigger-enable", ["trigger", "enable", tid, "default"], "enabled")
        self.run("trigger-delete", ["trigger", "delete", tid, "default"], "deleted")
        self.run("trigger-deleted", ["trigger", "enable", tid, "default"], "not found", 2)
        poll = self.run("polling-trigger-create", ["polling-trigger", "create", "Q5-poll", "cliFlow", "delay",
                        '{"vertex:connector.delayMs":"1"}', "60"], "Polling trigger created")
        pid = re.search(r"Polling trigger created:\s*(\S+)", poll).group(1)
        self.run("polling-trigger-list", ["polling-trigger", "list"], re.escape(pid))
        self.run("polling-trigger-disable", ["polling-trigger", "disable", pid], "disabled")
        self.run("polling-trigger-enable", ["polling-trigger", "enable", pid], "enabled")
        self.run("polling-trigger-poll-now", ["polling-trigger", "poll-now", pid], "failures=0")
        self.run("polling-trigger-delete", ["polling-trigger", "delete", pid], "deleted")
        self.run("polling-trigger-deleted", ["polling-trigger", "poll-now", pid], "not found", 2)

    def dashboard(self, api, url):
        process = subprocess.Popen(["dotnet", str(api), "--urls", url], cwd=self.folder,
                                   env=self.env, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            deadline = time.monotonic() + 180
            while time.monotonic() < deadline and process.poll() is None:
                try:
                    with urllib.request.urlopen(url + "api/Health", timeout=2) as response:
                        if response.status == 200:
                            break
                except (OSError, urllib.error.URLError):
                    time.sleep(.4)
            else:
                raise RuntimeError("The isolated API failed readiness.")
            for command in ["dashboard", "studio"]:
                self.run(command, [command], "Dashboard:")
        finally:
            if process.poll() is None:
                process.terminate()
                try:
                    process.wait(timeout=15)
                except subprocess.TimeoutExpired:
                    process.kill()
                    process.wait(timeout=30)
        self.run("dashboard-api-offline", ["dashboard"], "did not become ready", 1)


def main(args):
    tool = args.tool.resolve(strict=True)
    api = args.api.resolve(strict=True)
    version = subprocess.check_output(["dotnet", "tool", "list", "--tool-path", str(tool.parent)], text=True)
    if not re.search(r"vertexbpmn\.cli\s+2\.0\.0\s", version, re.I):
        raise RuntimeError("The tool path must contain NuGet package VertexBPMN.Cli 2.0.0.")
    report = {"package": "VertexBPMN.Cli", "version": "2.0.0", "platform": platform.system(), "cases": []}
    try:
        with tempfile.TemporaryDirectory(prefix="vertex-cli-contract-", dir=args.temp_parent) as tmp:
            folder = Path(tmp).resolve()
            env = {k: v for k, v in os.environ.items() if not k.lower().startswith(("vertexbpmn_", "connectionstrings__",
                   "processengine__", "databases__", "dependencyregistry__", "dashboard__", "jwt__"))}
            env.update(ASPNETCORE_ENVIRONMENT="Testing", DOTNET_ENVIRONMENT="Testing", Jwt__SecretKey=secrets.token_hex(32))
            url = f"http://127.0.0.1:{free_port()}/"
            config = {"OperationalMode": "Test", "ProcessEngine": {"Type": "Distributed"},
                      "ConnectionStrings": {name: f"Data Source={folder / (name + '.db')};Pooling=False" for name in
                        ["Bpmn", "DependencyRegistry", "Tenants", "Simulation", "ProcessMiningEvents", "Decision"]},
                      "Logging": {"LogLevel": {"Default": "Warning"}},
                      "Dashboard": {"ApiUrl": url, "StudioUrl": url, "AutoStartApi": False, "AutoStartStudio": False,
                                    "OpenBrowser": False, "WaitTimeoutSeconds": 2}}
            (folder / "appsettings.json").write_text(json.dumps(config), encoding="utf-8")
            fixtures(folder)
            subprocess.run(["dotnet", str(api), "--migrate-only"], cwd=folder, env=env, check=True,
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=120)
            contract = Contract(tool, folder, env, report["cases"])
            for section, execute in [("models", contract.models), ("settings", contract.settings),
                                     ("triggers", contract.triggers), ("dashboard", lambda: contract.dashboard(api, url))]:
                try:
                    execute()
                except (RuntimeError, AttributeError, subprocess.TimeoutExpired, ET.ParseError) as error:
                    report["cases"].append({"case": section, "passed": False, "error_type": type(error).__name__})
                    print(f"{section}: {type(error).__name__}", flush=True)
            report["package_registration_persisted"] = contract.stored_models()
            with closing(sqlite3.connect(folder / "Bpmn.db")) as db:
                count = db.execute("SELECT COUNT(*) FROM ProcessInstances WHERE State='Completed'").fetchone()[0]
                if count < 2:
                    raise RuntimeError("Missing persisted completed process instances")
                report["completed_instances"] = count
            if args.branch_cli:
                branch = Contract(args.branch_cli.resolve(strict=True), folder, env, report.setdefault("branch_cases", []))
                branch.run("validate-valid", ["validate", "flow.bpmn"], "BPMN is valid")
                branch.run("validate-invalid", ["validate", "invalid.bpmn"], "BPMN is invalid", 1)
                for command, key, xml in [("register-dmn", "score", "score.dmn"), ("register-cmmn", "case1", "case.cmmn")]:
                    branch.run(command + "-invalid-xml", [command, "broken", "form.json"], "Error:", 1)
                    branch.run(command + "-fresh-process", [command, key, xml], "registered:")
                report["branch_registration_persisted"] = branch.stored_models()
                if not all(report["branch_registration_persisted"].values()):
                    raise RuntimeError("A registered DMN/CMMN document did not survive process exit")
            if not all(case["passed"] for case in report["cases"] + report.get("branch_cases", [])):
                raise RuntimeError("One or more CLI contracts failed. See the JSON report.")
    finally:
        args.report.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--tool", type=Path, required=True)
    parser.add_argument("--api", type=Path, required=True)
    parser.add_argument("--branch-cli", type=Path, help="Built CLI assembly for the model persistence regression")
    parser.add_argument("--report", type=Path, required=True)
    parser.add_argument("--temp-parent", type=Path)
    main(parser.parse_args())
