// Stores completion intents only. The queue NEVER caches authenticated responses, credentials or form data.
(() => {
    "use strict";
    const prefix = "vertexbpmn.offline.completions.v2.";
    const limit = 50;
    let observer;
    let observedOwner;
    let inFlight;

    function entries(owner) {
        if (!owner) return [];
        const scope = prefix + owner + ".";
        const result = [];
        for (let i = 0; i < localStorage.length; i++) {
            const key = localStorage.key(i);
            if (key && key.startsWith(scope)) {
                try {
                    const draft = JSON.parse(localStorage.getItem(key));
                    if (draft && draft.taskId && draft.idempotencyKey) result.push({ key, draft });
                } catch { /* Other drafts can still be recovered. */ }
            }
        }
        return result;
    }

    function changed(owner, replayed = false) {
        if (observer && owner === observedOwner) {
            const drafts = entries(owner);
            const conflicts = drafts.filter(row => row.draft.conflict).length;
            return observer.invokeMethodAsync("QueueChanged", owner, drafts.length - conflicts, conflicts, replayed);
        }
        return Promise.resolve();
    }

    async function queueIfOffline(owner, taskId, revision, hash) {
        if (navigator.onLine) return "online";
        if (!owner || !Number.isSafeInteger(revision)) return "unavailable";
        const key = prefix + owner + "." + taskId + "." + revision;
        try {
            if (!localStorage.getItem(key)) {
                if (entries(owner).length >= limit) return "full";
                localStorage.setItem(key, JSON.stringify({ taskId, expectedRevision: revision,
                    formSchemaHash: hash, idempotencyKey: crypto.randomUUID() }));
            }
        } catch { return "unavailable"; }
        await changed(owner);
        return "queued";
    }

    async function sendPending() {
        if (!navigator.onLine) return;
        const tokenReply = await fetch("/api/bff/antiforgery/token", { credentials: "same-origin", cache: "no-store" });
        if (!tokenReply.ok) return;
        const { offlineOwner: owner, requestToken } = await tokenReply.json();
        if (!owner || !requestToken) return;
        const batch = entries(owner).filter(row => !row.draft.conflict).slice(0, limit);
        if (!batch.length) return;
        const result = await fetch("/api/offline/completions/replay", {
            method: "POST", credentials: "same-origin", cache: "no-store",
            headers: { "Content-Type": "application/json", "X-CSRF-TOKEN": requestToken, "X-Vertex-Draft-Owner": owner },
            body: JSON.stringify({ items: batch.map(row => row.draft) })
        });
        if (!result.ok) return;
        const { results } = await result.json();
        if (!Array.isArray(results)) return;
        for (let i = 0; i < results.length && i < batch.length; i++) {
            const { key, draft } = batch[i];
            const answer = results[i];
            if (answer.taskId !== draft.taskId || !localStorage.getItem(key)) continue;
            const status = typeof answer.status === "number" ? ["Completed", "Conflict", "NotFound", "Forbidden"][answer.status] : answer.status;
            if (status === "Completed") {
                localStorage.removeItem(key);
            } else if (["Conflict", "NotFound", "Forbidden"].includes(status)) {
                localStorage.setItem(key, JSON.stringify({ ...draft, conflict: true }));
                window.dispatchEvent(new CustomEvent("vertexbpmn:offline-conflict"));
            }
        }
        await changed(owner, true);
    }

    function replay() {
        if (!inFlight) {
            // Network failures and session changes leave every unsettled intent available.
            inFlight = sendPending().catch(() => {}).finally(() => { inFlight = null; });
        }
        return inFlight;
    }

    window.addEventListener("online", replay);
    window.addEventListener("storage", event => {
        if (observedOwner && event.key?.startsWith(prefix + observedOwner + ".")) changed(observedOwner);
    });
    window.VertexBpmnOfflineQueue = {
        queueIfOffline, replay,
        async watch(owner, component) {
            observedOwner = owner;
            observer = component;
            await changed(owner);
            await replay();
        },
        unwatch() { observer = null; observedOwner = null; },
        async dismiss(owner) {
            if (!owner || owner !== observedOwner) return;
            for (const { key, draft } of entries(owner)) {
                if (draft.conflict) localStorage.removeItem(key);
            }
            await changed(owner);
        }
    };
})();
