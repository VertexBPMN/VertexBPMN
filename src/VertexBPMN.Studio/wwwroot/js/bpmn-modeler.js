function getElement(containerId) {
    return document.getElementById(containerId);
}

function getConstructor(names) {
    for (const name of names) {
        const value = name.split('.').reduce((target, part) => target ? target[part] : undefined, window);
        if (typeof value === 'function') {
            return value;
        }
    }

    return null;
}

function renderFallback(containerId, title, payload) {
    const container = getElement(containerId);
    if (!container) {
        return;
    }

    container.innerHTML = '';
    const wrapper = document.createElement('div');
    wrapper.className = 'bpmn-io-fallback';

    const heading = document.createElement('strong');
    heading.textContent = title;
    wrapper.appendChild(heading);

    const note = document.createElement('p');
    note.textContent = 'Toolkit bundle not available in this environment. The Studio shell remains usable and preserves the artifact source.';
    wrapper.appendChild(note);

    const pre = document.createElement('pre');
    pre.textContent = payload || '';
    wrapper.appendChild(pre);

    container.appendChild(wrapper);
}

function fallbackInstance(kind, containerId, payload) {
    renderFallback(containerId, `bpmn.io ${kind} fallback`, payload);
    return {
        __vertexFallback: true,
        kind,
        containerId,
        payload
    };
}

async function importArtifact(instance, payload, fallbackTitle) {
    if (!instance || instance.__vertexFallback) {
        if (instance) {
            instance.payload = payload;
            renderFallback(instance.containerId, fallbackTitle, payload);
        }
        return;
    }

    if (typeof instance.importXML === 'function') {
        await instance.importXML(payload);
    }

    const canvas = typeof instance.get === 'function' ? instance.get('canvas') : null;
    if (canvas && typeof canvas.zoom === 'function') {
        canvas.zoom('fit-viewport');
    }
}

async function exportXml(instance) {
    if (!instance) {
        return '';
    }

    if (instance.__vertexFallback) {
        return instance.payload || '';
    }

    // Finish trimming the active properties-panel field before taking the
    // authoritative snapshot used by validation, export and deployment.
    const activeElement = document.activeElement;
    if (activeElement instanceof HTMLElement && activeElement.closest('.bio-properties-panel')) {
        activeElement.blur();
    }

    if (typeof instance.saveXML === 'function') {
        const result = await instance.saveXML({ format: true });
        return result.xml || '';
    }

    return '';
}

function destroyInstance(instance) {
    instance?.__vertexReconnectObserver?.disconnect();
    instance?.__vertexLocalExport?.remove();
    if (instance && !instance.__vertexFallback && typeof instance.destroy === 'function') {
        instance.destroy();
    }
}

function attachLocalExport(modeler, containerId) {
    const container = getElement(containerId);
    if (!container) return;
    const controls = document.createElement('div');
    controls.className = 'bpmn-local-export';
    const button = document.createElement('button');
    button.type = 'button';
    button.textContent = 'Export local BPMN draft';
    button.title = 'Download the browser draft, even when the server session has expired. Reopen it with Import BPMN after signing in.';
    const status = document.createElement('span');
    status.setAttribute('role', 'status');
    button.addEventListener('click', async () => {
        button.disabled = true;
        let url;
        try {
            modeler.get?.('directEditing')?.complete();
            const xml = await exportXml(modeler);
            if (!xml) throw new Error('No BPMN draft is available.');
            url = URL.createObjectURL(new Blob([xml], { type: 'application/xml;charset=utf-8' }));
            const link = document.createElement('a');
            link.href = url;
            link.download = 'vertexbpmn-local-draft.bpmn';
            document.body.append(link);
            link.click();
            link.remove();
            status.textContent = 'Local draft exported. After signing in, use Import BPMN to reopen this file.';
        } catch {
            status.textContent = 'Local export failed. Keep this tab open and try again.';
        } finally {
            if (url) setTimeout(() => URL.revokeObjectURL(url), 30_000);
            button.disabled = false;
        }
    });
    controls.append(button, status);
    container.before(controls);
    modeler.__vertexLocalExport = controls;
    // Keep the real browser-only handler inside the blocking reconnect dialog.
    // No server event, expired identity or duplicated model snapshot is involved.
    const modal = getElement('components-reconnect-modal');
    const slot = getElement('vertex-reconnect-export');
    if (modal && slot) {
        const relocate = () => {
            const reconnecting = ['components-reconnect-show', 'components-reconnect-failed', 'components-reconnect-rejected']
                .some(name => modal.classList.contains(name));
            if (reconnecting) slot.append(controls);
            else container.before(controls);
        };
        const observer = new MutationObserver(relocate);
        observer.observe(modal, { attributes: true, attributeFilter: ['class'] });
        modeler.__vertexReconnectObserver = observer;
        relocate();
    }
}

function templateElementType(template) {
    const appliesTo = template.appliesTo || [];
    const supported = ["bpmn:StartEvent", "bpmn:ServiceTask", "bpmn:BusinessRuleTask", "bpmn:UserTask", "bpmn:CallActivity"];
    const explicit = appliesTo.find(type => supported.includes(type));
    if (explicit) return explicit;
    const category = (template.category || "").toLowerCase();
    if (category.includes("trigger")) return "bpmn:StartEvent";
    if (category.includes("decision")) return "bpmn:BusinessRuleTask";
    if (category.includes("form")) return "bpmn:UserTask";
    if (category.includes("case")) return "bpmn:CallActivity";
    return "bpmn:ServiceTask";
}

function createTemplateShape(modeler, template, values, position, parent) {
    const elementFactory = modeler.get("elementFactory");
    const modeling = modeler.get("modeling");
    const bpmnFactory = modeler.get("bpmnFactory");
    const type = templateElementType(template);
    const fields = Object.fromEntries((template.properties || []).map(property => [property.key, values && values[property.key] !== undefined ? values[property.key] : property.defaultValue || ""]));
    const inputs = Object.entries(fields)
        .filter(([key, value]) => value && !["credentialRef", "timeoutMs", "decisionRef", "binding", "version", "formRef", "formVersion", "caseRef", "path", "method", "secretRef"].includes(key))
        .map(([name, expression]) => bpmnFactory.create("vertex:Input", { name, expression }));
    const extensions = [];
    if (type === "bpmn:ServiceTask") {
        extensions.push(bpmnFactory.create("vertex:Connector", { type: template.runtime, operationId: template.id, credentialRef: fields.credentialRef || undefined, timeoutMs: fields.timeoutMs ? Number(fields.timeoutMs) : undefined }));
    }
    if (type === "bpmn:StartEvent") {
        extensions.push(bpmnFactory.create("vertex:Trigger", { type: template.runtime, name: template.name, processDefinitionKey: fields.processDefinitionKey || undefined }));
        if (fields.path || fields.method || fields.secretRef) extensions.push(bpmnFactory.create("vertex:Webhook", { path: fields.path || undefined, method: fields.method || undefined, secretRef: fields.secretRef || undefined }));
    }
    if (type === "bpmn:BusinessRuleTask") extensions.push(bpmnFactory.create("vertex:Decision", { decisionRef: fields.decisionRef || template.id, binding: fields.binding || undefined, version: fields.version || undefined }));
    if (type === "bpmn:UserTask") extensions.push(bpmnFactory.create("vertex:Form", { formRef: fields.formRef || template.id, formVersion: fields.formVersion || undefined }));
    if (type === "bpmn:CallActivity") extensions.push(bpmnFactory.create("vertex:Case", { caseRef: fields.caseRef || template.id }));
    if (inputs.length) extensions.push(bpmnFactory.create("vertex:IoMapping", { inputs, outputs: [] }));
    const businessObject = bpmnFactory.create(type, { name: template.name, calledElement: type === "bpmn:CallActivity" ? (fields.caseRef || template.id) : undefined });
    const shape = elementFactory.createShape({ type, businessObject });
    const created = modeling.createShape(shape, position, parent);
    if (extensions.length) modeling.updateProperties(created, { name: template.name, extensionElements: bpmnFactory.create("bpmn:ExtensionElements", { values: extensions }) });
    return created;
}

function insertQuickTemplate(modeler, template, target) {
    target = insertionFlow(modeler, target);
    if (!modeler.__vertexCompoundActive) return compoundInsertion(modeler, () => insertQuickTemplate(modeler, template, target));
    const canvas = modeler.get("canvas");
    const position = target.type === "bpmn:SequenceFlow"
        ? { x: (target.waypoints[0].x + target.waypoints[target.waypoints.length - 1].x) / 2, y: (target.waypoints[0].y + target.waypoints[target.waypoints.length - 1].y) / 2 }
        : { x: target.x + target.width + 110, y: target.y + target.height / 2 };
    const created = createTemplateShape(modeler, template, null, position, target.parent || canvas.getRootElement());
    connectQuickInsert(modeler, target, created);
    modeler.get("selection").select(created);
    canvas.scrollToElement(created);
}

function connectQuickInsert(modeler, target, created) {
    if (!target || target.type !== "bpmn:SequenceFlow" || !target.source || !target.target) return;

    const modeling = modeler.get("modeling");
    const source = target.source;
    const destination = target.target;
    const properties = target.businessObject;
    const wasDefault = source.businessObject.default === properties;
    modeling.removeConnection(target);
    const incoming = modeling.connect(source, created, { type: "bpmn:SequenceFlow" });
    modeling.updateProperties(incoming, {
        name: properties.name,
        conditionExpression: properties.conditionExpression,
        extensionElements: properties.extensionElements,
        documentation: properties.documentation
    });
    if (wasDefault) modeling.updateProperties(source, { default: incoming.businessObject });
    modeling.connect(created, destination, { type: "bpmn:SequenceFlow" });
}

function insertionFlow(modeler, target) {
    const selected = target || modeler.get("selection").get()[0];
    if (!selected || selected.type !== "bpmn:SequenceFlow" || !selected.source || !selected.target) {
        throw new Error("Select a sequence flow before inserting a node.");
    }
    if (selected.source.type === "bpmn:EventBasedGateway") {
        throw new Error("Use the BPMN palette to configure the event targets of an event-based gateway.");
    }
    return selected;
}

function compoundInsertion(modeler, action) {
    const stack = modeler.get("commandStack");
    if (!modeler.__vertexCompoundRegistered) {
        stack.registerHandler("vertex.insert", class {
            preExecute(context) {
                modeler.__vertexCompoundActive = true;
                try { context.result = context.action(); }
                finally { modeler.__vertexCompoundActive = false; }
            }
            execute() {}
            revert() {}
        });
        modeler.__vertexCompoundRegistered = true;
    }
    const context = { action };
    stack.execute("vertex.insert", context);
    return context.result;
}

function rootProcessKey(modeler) {
    const root = modeler.get("canvas").getRootElement();
    return root && root.businessObject && root.businessObject.id ? root.businessObject.id : "Process_1";
}

function extensionElements(bpmnFactory, values) {
    return bpmnFactory.create("bpmn:ExtensionElements", { values });
}

function agentProfile(profileRef) {
    const profiles = window.VertexBpmnAgentProfiles || [];
    return profileRef ? profiles.find(profile => profile.profileRef === profileRef) : profiles[0];
}

function agentIoMapping(bpmnFactory, profile) {
    return bpmnFactory.create("vertex:IoMapping", {
        inputs: (profile.inputs || []).map(field => bpmnFactory.create("vertex:Input", {
            name: field.name, expression: field.name
        })),
        // External-task completion validates the complete agent response against
        // the profile schema and then stores it atomically as one result object.
        outputs: [bpmnFactory.create("vertex:Output", {
            name: "result", target: "contractReview"
        })]
    });
}

function lowCodeDefinition(modeler, kind) {
    const bpmnFactory = modeler.get("bpmnFactory");
    const processKey = rootProcessKey(modeler);
    switch (kind) {
        case "webhook":
            return {
                type: "bpmn:StartEvent", name: "Webhook received",
                extensions: [
                    bpmnFactory.create("vertex:Trigger", { type: "webhook", name: "Webhook received", processDefinitionKey: processKey }),
                    bpmnFactory.create("vertex:Webhook", { path: "/webhooks/new", method: "POST", authMode: "trigger-secret" })
                ]
            };
        case "timer":
            return {
                type: "bpmn:StartEvent", name: "Scheduled start",
                eventDefinitions: [bpmnFactory.create("bpmn:TimerEventDefinition", { timeDuration: bpmnFactory.create("bpmn:FormalExpression", { body: "PT5M" }) })],
                extensions: [bpmnFactory.create("vertex:Trigger", { type: "timer", name: "Scheduled start", processDefinitionKey: processKey })]
            };
        case "http":
            return { type: "bpmn:ServiceTask", name: "HTTP request", extensions: [bpmnFactory.create("vertex:Connector", { type: "http", operationId: "http-request" })] };
        case "agent-contract-review": {
            const profile = agentProfile("contract-reviewer.v1") || agentProfile();
            if (!profile) throw new Error("No tenant agent profile is configured. Configure ExternalTasks:Contracts before using this preset.");
            return {
                type: "bpmn:ServiceTask", name: "Review contract with agent",
                extensions: [
                    bpmnFactory.create("vertex:ExternalTask", {
                        topic: profile.topic,
                        agentProfileRef: profile.profileRef,
                        maxRetries: Math.max(0, Math.min(9, profile.maxAttempts - 1)),
                        deadlineSeconds: Math.min(86400, profile.maxDeadlineSeconds)
                    }),
                    agentIoMapping(bpmnFactory, profile)
                ]
            };
        }
        case "human-agent-review":
            return {
                type: "bpmn:UserTask", name: "Human contract review",
                extensions: [bpmnFactory.create("vertex:Assignment", { candidateGroups: "contract-reviewers" })]
            };
        case "database":
            return { type: "bpmn:ServiceTask", name: "Database write", extensions: [bpmnFactory.create("vertex:Connector", { type: "database", operationId: "db-upsert" })] };
        case "start":
            return { type: "bpmn:StartEvent", name: "Start" };
        case "end":
            return { type: "bpmn:EndEvent", name: "Done" };
        case "if":
            return { type: "bpmn:ExclusiveGateway", name: "Condition" };
        case "wait":
            return { type: "bpmn:IntermediateCatchEvent", name: "Wait", eventDefinitions: [bpmnFactory.create("bpmn:TimerEventDefinition", { timeDuration: bpmnFactory.create("bpmn:FormalExpression", { body: "PT5M" }) })] };
        case "form":
            return { type: "bpmn:UserTask", name: "User approval", extensions: [bpmnFactory.create("vertex:Form", { formRef: "approval-form" })] };
        case "decision":
            return { type: "bpmn:BusinessRuleTask", name: "Decision", extensions: [bpmnFactory.create("vertex:Decision", { decisionRef: "decision-table" })] };
        case "subworkflow":
            return { type: "bpmn:CallActivity", name: "Call workflow", calledElement: "subworkflow" };
        case "case":
            return { type: "bpmn:CallActivity", name: "Start case", calledElement: "case-model", extensions: [bpmnFactory.create("vertex:Case", { caseRef: "case-model" })] };
        case "batch":
            return { type: "bpmn:ServiceTask", name: "Batch task", loopCharacteristics: bpmnFactory.create("bpmn:MultiInstanceLoopCharacteristics", { isSequential: false }) };
        case "error":
            return { type: "bpmn:SubProcess", name: "Error handler", triggeredByEvent: true };
        default:
            throw new Error(`Unsupported low-code node '${kind}'.`);
    }
}

function insertLowCodeNode(modeler, kind, target, positionOverride) {
    if (!modeler || modeler.__vertexFallback) {
        throw new Error("Low-code nodes require the bpmn.io modeler bundle.");
    }

    const elementFactory = modeler.get("elementFactory");
    const modeling = modeler.get("modeling");
    const canvas = modeler.get("canvas");
    const bpmnFactory = modeler.get("bpmnFactory");
    const definition = lowCodeDefinition(modeler, kind);
    // Patterns create their complete graph explicitly; individual catalog actions need an insertion context.
    if (!positionOverride) {
        if (["webhook", "timer", "start", "end", "error"].includes(kind)) {
            throw new Error("Use a complete pattern or the BPMN palette to configure start, end and event-subprocess nodes.");
        }
        target = insertionFlow(modeler, target);
    }
    if (!positionOverride && !modeler.__vertexCompoundActive) {
        return compoundInsertion(modeler, () => insertLowCodeNode(modeler, kind, target));
    }
    const businessObject = bpmnFactory.create(definition.type, {
        name: definition.name,
        calledElement: definition.calledElement,
        eventDefinitions: definition.eventDefinitions || [],
        loopCharacteristics: definition.loopCharacteristics,
        triggeredByEvent: definition.triggeredByEvent || false
    });
    if (definition.extensions && definition.extensions.length) {
        businessObject.extensionElements = extensionElements(bpmnFactory, definition.extensions);
    }

    const viewbox = canvas.viewbox();
    const position = positionOverride || (target && target.type === "bpmn:SequenceFlow"
        ? { x: (target.waypoints[0].x + target.waypoints[target.waypoints.length - 1].x) / 2, y: (target.waypoints[0].y + target.waypoints[target.waypoints.length - 1].y) / 2 }
        : { x: viewbox.x + viewbox.width / 2, y: viewbox.y + viewbox.height / 2 });
    const shape = elementFactory.createShape({ type: definition.type, businessObject });
    const created = modeling.createShape(shape, position, target && target.parent ? target.parent : canvas.getRootElement());
    connectQuickInsert(modeler, target, created);
    if (kind === "if" && !positionOverride) {
        const outgoing = created.outgoing.find(flow => flow.type === "bpmn:SequenceFlow");
        const destination = outgoing.target;
        if (destination.x > position.x && destination.x < position.x + 430) {
            const following = created.parent.children.filter(element => !element.waypoints && !element.labelTarget && element.x >= destination.x);
            modeling.moveElements(following, { x: position.x + 430 - destination.x, y: 0 });
        }
        modeling.removeConnection(outgoing);
        const merge = modeling.createShape(elementFactory.createShape({ type: "bpmn:ExclusiveGateway" }),
            { x: position.x + 300, y: position.y }, created.parent);
        const thenTask = modeling.createShape(elementFactory.createShape({ type: "bpmn:Task" }),
            { x: position.x + 150, y: position.y + 160 }, created.parent);
        modeling.updateProperties(thenTask, { name: "Then" });
        const otherwise = modeling.connect(created, merge, { type: "bpmn:SequenceFlow" });
        modeling.updateProperties(otherwise, { name: "Otherwise" });
        modeling.updateProperties(created, { default: otherwise.businessObject });
        const conditional = modeling.connect(created, thenTask, { type: "bpmn:SequenceFlow" });
        modeling.updateProperties(conditional, {
            name: "If",
            conditionExpression: bpmnFactory.create("bpmn:FormalExpression", { body: "" })
        });
        modeling.connect(thenTask, merge, { type: "bpmn:SequenceFlow" });
        modeling.connect(merge, destination, { type: "bpmn:SequenceFlow" });
        modeler.get("selection").select(conditional);
    } else if (!positionOverride) {
        modeler.get("selection").select(created);
    }
    canvas.scrollToElement(created);

    if (kind === "error") {
        const errorStart = elementFactory.createShape({
            type: "bpmn:StartEvent",
            businessObject: bpmnFactory.create("bpmn:StartEvent", { name: "Error", eventDefinitions: [bpmnFactory.create("bpmn:ErrorEventDefinition")] })
        });
        const handled = elementFactory.createShape({ type: "bpmn:EndEvent", businessObject: bpmnFactory.create("bpmn:EndEvent", { name: "Handled" }) });
        const start = modeling.createShape(errorStart, { x: 40, y: 60 }, created);
        const end = modeling.createShape(handled, { x: 170, y: 60 }, created);
        modeling.connect(start, end, { type: "bpmn:SequenceFlow" });
    }

    return created;
}

function addRetryPolicy(modeler, element) {
    const bpmnFactory = modeler.get("bpmnFactory");
    const modeling = modeler.get("modeling");
    const commandStack = modeler.get("commandStack");
    const businessObject = element.businessObject;
    const extension = businessObject.extensionElements || extensionElements(bpmnFactory, []);
    const values = (extension.values || []).concat([
        bpmnFactory.create("vertex:RetryPolicy", { maxAttempts: 3, strategy: "exponential", baseDelayMs: 1000, retryOn: "5xx,timeout" })
    ]);
    modeling.updateProperties(element, { extensionElements: extension });
    commandStack.execute("element.updateModdleProperties", { element, moddleElement: extension, properties: { values } });
}

function insertLowCodePattern(modeler, patternId) {
    const patterns = {
        "http-retry": ["start", "http", "end"],
        "webhook-if-http": ["webhook", "if", "http", "end"],
        "cron-batch-db": ["timer", "batch", "database", "end"],
        "user-approval": ["start", "form", "end"],
        "decision-routing": ["start", "decision", "if", "form", "end"],
        "case-start": ["start", "case", "end"],
        "agent-contract-review": ["start", "agent-contract-review", "human-agent-review", "end"]
    };
    const kinds = patterns[patternId];
    if (!kinds) throw new Error(`Unsupported low-code pattern '${patternId}'.`);
    if (!modeler || modeler.__vertexFallback) throw new Error("Patterns require the bpmn.io modeler bundle.");
    if (!modeler.__vertexCompoundActive) return compoundInsertion(modeler, () => insertLowCodePattern(modeler, patternId));

    const canvas = modeler.get("canvas");
    const modeling = modeler.get("modeling");
    const viewbox = canvas.viewbox();
    const y = viewbox.y + viewbox.height * 0.72;
    let previous = null;
    let retryTarget = null;
    let branchGateway = null;
    kinds.forEach((kind, index) => {
        const created = insertLowCodeNode(modeler, kind, null, { x: viewbox.x + 90 + index * 180, y });
        if (previous) modeling.connect(previous, created, { type: "bpmn:SequenceFlow" });
        previous = created;
        if (kind === "http" && patternId === "http-retry") retryTarget = created;
        if (kind === "if") branchGateway = created;
    });
    if (branchGateway) {
        const conditional = branchGateway.outgoing.find(flow => flow.type === "bpmn:SequenceFlow");
        modeling.updateProperties(conditional, {
            name: "If",
            conditionExpression: modeler.get("bpmnFactory").create("bpmn:FormalExpression", { body: "" })
        });
        const otherwise = modeling.connect(branchGateway, previous, { type: "bpmn:SequenceFlow" });
        const branchX = branchGateway.x + branchGateway.width / 2;
        const endX = previous.x + previous.width / 2;
        modeling.updateWaypoints(otherwise, [
            { x: branchX, y: branchGateway.y + branchGateway.height },
            { x: branchX, y: y + 140 },
            { x: endX, y: y + 140 },
            { x: endX, y: previous.y + previous.height }
        ]);
        modeling.updateLabel(otherwise, "Otherwise", { x: (branchX + endX) / 2 - 40, y: y + 145, width: 80, height: 20 });
        modeling.updateProperties(branchGateway, { default: otherwise.businessObject });
        modeler.get("selection").select(conditional);
    }
    if (retryTarget) addRetryPolicy(modeler, retryTarget);
    if (previous) canvas.scrollToElement(previous);
}

function configureQuickInsert(modeler, templates) {
    if (!modeler || modeler.__vertexFallback) {
        return;
    }

    const state = modeler.__vertexQuickInsert || { templates: [], bound: false };
    state.templates = templates || [];
    modeler.__vertexQuickInsert = state;
    const overlays = modeler.get("overlays");

    const render = element => {
        overlays.remove({ type: "vertex-quick-insert" });
        if (!element || element.type !== "bpmn:SequenceFlow" || element.source?.type === "bpmn:EventBasedGateway") {
            return;
        }

        const container = document.createElement("div");
        container.className = "vertex-quick-insert";
        const label = document.createElement("span");
        label.textContent = element.type === "bpmn:SequenceFlow" ? "+ Insert" : "+ Connector";
        container.appendChild(label);
        state.templates.filter(template => element.type !== "bpmn:SequenceFlow" || templateElementType(template) !== "bpmn:StartEvent").forEach(template => {
            const button = document.createElement("button");
            button.type = "button";
            button.textContent = template.name;
            button.title = "Insert " + template.name;
            button.onclick = event => {
                event.preventDefault();
                event.stopPropagation();
                insertQuickTemplate(modeler, template, element);
                render(null);
            };
            container.appendChild(button);
        });
        [["http", "HTTP"], ["if", "IF"], ["wait", "Wait"], ["form", "Form"], ["decision", "Decision"], ["subworkflow", "Subworkflow"], ["case", "Case"], ["batch", "Batch"]].forEach(([kind, name]) => {
            const button = document.createElement("button");
            button.type = "button";
            button.textContent = name;
            button.title = "Insert " + name;
            button.onclick = event => {
                event.preventDefault();
                event.stopPropagation();
                insertLowCodeNode(modeler, kind, element);
                render(null);
            };
            container.appendChild(button);
        });
        overlays.add(element, "vertex-quick-insert", { position: { bottom: -18, right: -18 }, html: container });
    };

    if (!state.bound) {
        modeler.get("eventBus").on("selection.changed", 250, event => render(event.newSelection && event.newSelection[0]));
        state.bound = true;
    }
}

export const BpmnModelerInterop = {
    createModeler: async function (containerId, bpmnXml, propertiesPanelId) {
        const ctor = getConstructor(['BpmnJS', 'BpmnModeler']);
        if (!ctor) {
            return fallbackInstance('BPMN Modeler', containerId, bpmnXml);
        }

        const options = { container: `#${containerId}` };
        if (window.VertexBpmnModdle) {
            options.moddleExtensions = { vertex: window.VertexBpmnModdle };
        }
        const additionalModules = [];
        if (window.BpmnCreateAppendAnythingModule) {
            additionalModules.push(window.BpmnCreateAppendAnythingModule);
        }
        if (propertiesPanelId && window.BpmnJSPropertiesPanelModule && window.BpmnJSPropertiesProviderModule) {
            options.propertiesPanel = { parent: `#${propertiesPanelId}` };
            additionalModules.push(window.BpmnJSPropertiesPanelModule, window.BpmnJSPropertiesProviderModule);
        }
        if (window.VertexPropertiesProviderModule) {
            additionalModules.push(window.VertexPropertiesProviderModule);
        }
        if (window.VertexValidationModule) {
            additionalModules.push(window.VertexValidationModule);
        }
        if (window.BpmnTokenSimulationModule) {
            additionalModules.push(window.BpmnTokenSimulationModule);
        }
        if (additionalModules.length) {
            options.additionalModules = additionalModules;
        }

        const modeler = new ctor(options);
        if (window.BpmnCreateAppendAnythingModule) {
            // The upstream menu hides negative-ranked entries until the user types a search.
            modeler.get('popupMenu').registerProvider('bpmn-create', 500, {
                getPopupMenuEntries: () => entries => {
                    for (const entry of Object.values(entries)) {
                        if (entry.rank < 0) entry.rank = 0;
                    }
                    return entries;
                }
            });
            modeler.on('popupMenu.opened', () => {
                // diagram-js positions its fixed popup against the entire document on long Studio pages.
                const menu = modeler.get('canvas').getContainer().querySelector('.djs-popup');
                if (!menu) return;
                const bounds = menu.getBoundingClientRect();
                const viewport = document.documentElement;
                const top = Math.max(0, Math.min(bounds.top, viewport.clientHeight - bounds.height));
                const left = Math.max(0, Math.min(bounds.left, viewport.clientWidth - bounds.width));
                // The toolkit reapplies top/left on render. Translate the native position into view.
                menu.style.translate = `${left - bounds.left}px ${top - bounds.top}px`;
            });
        }
        await importArtifact(modeler, bpmnXml, 'bpmn.io BPMN Modeler fallback');
        attachLocalExport(modeler, containerId);
        getElement(containerId)?.setAttribute("data-modeler-ready", "true");
        return modeler;
    },
    getXml: async function (modeler) {
        return await exportXml(modeler);
    },
    getValidationIssues: function (modeler) {
        if (!modeler || modeler.__vertexFallback || typeof window.VertexValidateBpmn !== "function") {
            return [{ code: "DEP-VALIDATOR-UNAVAILABLE", severity: "error", elementId: null, message: "The BPMN editor and validator must finish loading before deployment." }];
        }
        return window.VertexValidateBpmn(modeler) || [];
    },
    focusElement: function (modeler, elementId) {
        if (!modeler || modeler.__vertexFallback || !elementId) return;
        let element = modeler.get("elementRegistry").get(elementId);
        if (!element) return;
        // Collapsed subprocess contents cannot be selected until the containing scope is shown.
        while (element.parent && element.parent.collapsed) element = element.parent;
        modeler.get("selection").select(element);
        modeler.get("canvas").scrollToElement(element);
    },
    loadXml: async function (modeler, bpmnXml) {
        await importArtifact(modeler, bpmnXml, 'bpmn.io BPMN Modeler fallback');
    },
    insertConnectorTemplate: function (modeler, template, values) {
        if (!modeler || modeler.__vertexFallback) {
            throw new Error("Connector templates require the bpmn.io modeler bundle.");
        }
        if (templateElementType(template) === "bpmn:StartEvent") {
            throw new Error("Use a complete trigger pattern to configure a start event.");
        }
        const target = insertionFlow(modeler);
        if (!modeler.__vertexCompoundActive) return compoundInsertion(modeler, () => BpmnModelerInterop.insertConnectorTemplate(modeler, template, values));
        const canvas = modeler.get("canvas");
        const created = createTemplateShape(modeler, template, values,
            { x: (target.waypoints[0].x + target.waypoints.at(-1).x) / 2, y: (target.waypoints[0].y + target.waypoints.at(-1).y) / 2 }, target.parent);
        connectQuickInsert(modeler, target, created);
        modeler.get("selection").select(created);
        canvas.scrollToElement(created);
    },
    insertLowCodeNode: function (modeler, nodeKind) {
        insertLowCodeNode(modeler, nodeKind);
    },
    insertLowCodePattern: function (modeler, patternId) {
        insertLowCodePattern(modeler, patternId);
    },
    configureQuickInsert: function (modeler, templates) {
        configureQuickInsert(modeler, templates);
    },
    configureDecisionPicker: function (decisions) {
        window.VertexBpmnDecisionOptions = (decisions || [])
            .filter(decision => decision && decision.key)
            .map(decision => ({ key: decision.key, name: decision.name || decision.key }));
    },
    configureAgentProfiles: function (profiles) {
        window.VertexBpmnAgentProfiles = (profiles || [])
            .filter(profile => profile && profile.profileRef && profile.topic)
            .map(profile => ({
                profileRef: profile.profileRef,
                profileVersion: profile.profileVersion || profile.profileRef,
                topic: profile.topic,
                maxAttempts: profile.maxAttempts,
                maxDeadlineSeconds: profile.maxDeadlineSeconds,
                inputs: profile.inputs || [],
                outputs: profile.outputs || []
            }));
    },
    startSimulation: function (modeler) {
        if (!modeler || modeler.__vertexFallback) {
            throw new Error("Local simulation requires the bpmn.io modeler bundle.");
        }
        modeler.get("editorActions").trigger("toggleTokenSimulation");
    },
    pauseSimulation: function (modeler) {
        if (modeler && !modeler.__vertexFallback) {
            modeler.get("editorActions").trigger("togglePauseTokenSimulation");
        }
    },
    resetSimulation: function (modeler) {
        if (modeler && !modeler.__vertexFallback) {
            modeler.get("editorActions").trigger("resetTokenSimulation");
        }
    },
    resize: function (modeler) {
        if (!modeler || modeler.__vertexFallback || typeof modeler.get !== 'function') {
            return;
        }
        const canvas = modeler.get('canvas');
        if (canvas && typeof canvas.resized === 'function') {
            canvas.resized();
        }
    },
    destroy: function (modeler) {
        destroyInstance(modeler);
    }
};

window.BpmnModelerInterop = BpmnModelerInterop;
