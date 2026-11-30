// Run against three local Portal publishes, a real API and the isolated Keycloak security realm.
// The browser retains its service worker, site storage and origin across the publish switch.
import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { once } from "node:events";
import { open } from "node:fs/promises";
import { join, resolve } from "node:path";
import { chromium } from "./bin/Release/net11.0/.playwright/package/index.mjs";

const [previous, current, next, scratch] = process.argv.slice(2).map(value => resolve(value));
const portal = "http://localhost:5264";
const api = process.env.Portal__ApiBaseUrl;
const authority = process.env.Oidc__Authority;
for (const url of [api, authority]) assert.ok(["localhost", "127.0.0.1"].includes(new URL(url).hostname));
const manager = "vertexbpmn-user";
const password = process.env.VERTEXBPMN_KEYCLOAK_TEST_USER_PASSWORD;
assert.ok(password);
let host;
let browser;
let hostLog;

async function startPortal(directory, label) {
    hostLog = await open(join(scratch, label + ".log"), "w");
    host = spawn("dotnet", [join(directory, "VertexBPMN.Portal.dll"), "--urls", portal], {
        cwd: directory, windowsHide: true, stdio: ["ignore", hostLog.fd, hostLog.fd],
        env: { ...process.env, ASPNETCORE_ENVIRONMENT: "Production", DOTNET_ENVIRONMENT: "Production" }
    });
    for (let i = 0; i < 120; i++) {
        if (host.exitCode !== null) throw new Error(label + " exited before startup");
        if (await fetch(portal + "/manifest.webmanifest").then(r => r.ok, () => false)) return;
        await new Promise(r => setTimeout(r, 500));
    }
    throw new Error(label + " did not start");
}
async function stopPortal() {
    if (host && host.exitCode === null) {
        const closed = once(host, "close");
        host.kill();
        await closed;
    }
    await hostLog?.close();
    host = hostLog = undefined;
}

async function accessToken() {
    const result = await fetch(authority + "/protocol/openid-connect/token", {
        method: "POST", body: new URLSearchParams({ grant_type: "password", client_id: "vertexbpmn-security-test",
            client_secret: process.env.Oidc__ClientSecret, username: manager, password })
    });
    assert.equal(result.status, 200, "local manager login");
    return (await result.json()).access_token;
}
async function runtime(path, body) {
    const response = await fetch(new URL(path, api), {
        method: body === undefined ? "GET" : "POST", headers: { Authorization: "Bearer " + await accessToken(),
            "Content-Type": "application/json", "Idempotency-Key": crypto.randomUUID() }, body: JSON.stringify(body)
    });
    assert.ok(response.ok, path + " HTTP " + response.status);
    return response.status === 204 ? null : response.json();
}
async function startTask(label) {
    const key = "Offline" + label + crypto.randomUUID().replaceAll("-", "");
    const xml = '<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" xmlns:c="http://camunda.org/schema/1.0/bpmn" targetNamespace="urn:local">' +
        '<process isExecutable="true" id="' + key + '"><startEvent id="start"/><userTask id="' + key +
        'Task" name="' + key + '" c:candidateGroups="ProcessManager"/><endEvent id="end"/>' +
        '<sequenceFlow id="a" sourceRef="start" targetRef="' + key + 'Task"/><sequenceFlow id="b" sourceRef="' +
        key + 'Task" targetRef="end"/></process></definitions>';
    const def = await runtime("/api/repository", { bpmnXml: xml, name: key, tenantId: "tenant-a" });
    const instance = await runtime("/api/runtime/start", { processDefinitionKey: def.key, tenantId: "tenant-a" });
    const inbox = await runtime("/api/task/inbox?offlineGuards=true");
    const task = inbox.items.find(item => item.processInstanceId === instance.id);
    assert.ok(task?.offlineGuard, "persisted task has an offline revision");
    return { task, instance };
}
async function signIn(page, context, user) {
    await page.goto("about:blank");
    await context.clearCookies();
    await page.goto(portal + "/inbox");
    const loginLink = page.getByRole("link", { name: "Sign in to your inbox" });
    try {
        await loginLink.click();
    } catch (error) {
        const status = await page.evaluate(() => ({
            path: location.pathname, heading: document.querySelector("h1")?.textContent,
            inboxError: document.querySelector(".text-danger")?.textContent?.slice(0, 120),
            frameworkError: getComputedStyle(document.querySelector("#blazor-error-ui") || document.body).display,
            offline: !navigator.onLine
        }));
        throw new Error("Portal sign-in entry unavailable for " + user + " " + JSON.stringify(status), { cause: error });
    }
    await page.locator("#username").fill(user);
    await page.locator("#password").fill(password);
    await Promise.all([page.waitForURL(url => url.origin === portal && url.pathname === "/inbox"),
        page.locator("#kc-login").click()]);
    await page.getByRole("heading", { name: "Task Inbox" }).waitFor();
    await page.waitForFunction(() => !document.body.textContent.includes("Loading…"));
}
async function queue(page, context, task) {
    const row = page.getByRole("row").filter({ hasText: task.name });
    await row.waitFor();
    await context.setOffline(true);
    await row.getByRole("button", { name: "Complete" }).click();
    await page.getByText("1 completion(s) queued for reconnect.").waitFor();
}
async function switchWhileOffline(page, context) {
    await page.goto("about:blank");
    await context.clearCookies();
    await context.setOffline(false);
}
async function activateUpgrade(page, oldName) {
    await page.evaluate(async () => (await navigator.serviceWorker.ready).update());
    await page.waitForFunction(async old => {
        const names = await caches.keys();
        return !names.includes(old) && names.some(n => n.startsWith("vertexbpmn-shell-"));
    }, oldName, { timeout: 90000 });
}
try {
    await startPortal(previous, "previous-host");
    browser = await chromium.launch({ executablePath: process.env.VERTEXBPMN_CHROMIUM, headless: true });
    const context = await browser.newContext();
    const page = await context.newPage();
    page.setDefaultTimeout(30000);
    await page.goto(portal);
    await page.waitForFunction(() => navigator.serviceWorker.controller !== null);
    const old = await page.evaluate(async () => (await caches.keys()).find(key => key.startsWith("vertexbpmn-shell-")));
    assert.ok(old);
    await context.setOffline(true);
    const shell = await page.goto(portal + "/?offline-first-install");
    assert.ok(shell.fromServiceWorker());
    await context.setOffline(false);
    await stopPortal();
    await startPortal(current, "current-host");
    await activateUpgrade(page, old);
    console.log("Published shell installed, reloaded offline and upgraded on the same origin.");
    const first = await startTask("Replay");
    const second = await startTask("Conflict");
    await signIn(page, context, manager);
    let replayCount = 0;
    page.on("request", req => { if (req.method() === "POST" && req.url() === portal + "/api/offline/completions/replay") replayCount++; });
    await queue(page, context, first.task);
    const activeCache = await page.evaluate(async () => (await caches.keys()).find(key => key.startsWith("vertexbpmn-shell-")));
    await switchWhileOffline(page, context);
    await stopPortal();
    await startPortal(next, "next-host");
    await page.goto(portal);
    await activateUpgrade(page, activeCache);
    assert.equal(await page.evaluate(() => Object.keys(localStorage).filter(key => key.startsWith("vertexbpmn.offline.completions.v2.")).length), 1);
    for (const other of ["vertexbpmn-role-revocation", "vertexbpmn-manager-b"]) {
        await signIn(page, context, other);
        await page.evaluate(() => window.VertexBpmnOfflineQueue.replay());
        assert.equal(replayCount, 0, "different identity cannot replay the owner's queue");
        assert.equal(await page.getByRole("status").count(), 0);
    }
    await signIn(page, context, manager);
    await page.waitForFunction(() => !Object.keys(localStorage).some(key => key.startsWith("vertexbpmn.offline.completions.v2.")));
    await page.evaluate(() => window.VertexBpmnOfflineQueue.replay());
    assert.equal(replayCount, 1);
    const after = await runtime("/api/runtime/" + first.instance.id);
    assert.ok(after.endedAt && [2, "Completed", "completed"].includes(after.status), "the real process reached its end");
    const history = await runtime("/api/history/by-process-instance/" + first.instance.id + "/page");
    for (const type of ["USER_TASK_COMPLETED", "PROCESS_COMPLETED"]) {
        assert.equal(history.events.filter(event => event.type === type).length, 1, type + " persisted exactly once");
    }
    await queue(page, context, second.task);
    await runtime("/api/task/inbox/" + second.task.id + "/claim", {});
    await context.setOffline(false);
    await page.getByRole("alert").filter({ hasText: "require attention" }).waitFor();
    assert.equal(replayCount, 2);
    await page.reload();
    await page.getByRole("alert").filter({ hasText: "require attention" }).waitFor();
    await page.getByRole("button", { name: "Dismiss conflicts and reload" }).click();
    await page.getByRole("alert").filter({ hasText: "require attention" }).waitFor({ state: "hidden" });
    assert.equal(replayCount, 2);
    console.log("Local Chromium, OIDC and runtime passed owner replay, identity/tenant switch and persistent revision conflict.");
} finally {
    await browser?.close();
    await stopPortal();
}
