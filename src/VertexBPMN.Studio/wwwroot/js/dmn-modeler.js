import { loadDiagram, rejectedSource, requireEditableDiagram, trackDiagram } from './diagram-import.js';

function getElement(containerId) {
    return document.getElementById(containerId);
}

async function addDecisionRule(modeler) {
    await requireEditableDiagram(modeler);
    if (!modeler.__vertexFallback) {
        const activeView = modeler.getActiveView();
        const selected = activeView?.type === 'drd'
            ? modeler.getActiveViewer().get('selection').get()[0]?.businessObject
            : activeView?.element;
        const tables = modeler.getViews().filter(view => view.type === 'decisionTable');
        const table = tables.find(view => view.element === selected) || tables[0];
        if (!table) {
            throw new Error('The DMN artifact does not contain a decision table.');
        }

        if (table !== activeView) {
            await modeler.open(table);
        }
        const editor = modeler.getActiveViewer();
        const row = editor.get('editorActions').trigger('addRule');
        const modeling = editor.get('modeling');
        // Keep the Studio shortcut's existing starter values; the native row supplies every clause.
        const firstInput = row.businessObject.inputEntry[0];
        const firstOutput = row.businessObject.outputEntry[0];
        if (firstInput) modeling.editCell(firstInput, '< -1000000');
        if (firstOutput) modeling.editCell(firstOutput, '"never"');
        return;
    }

    const xml = await exportXml(modeler);
    const document = new DOMParser().parseFromString(xml, 'application/xml');
    const table = document.getElementsByTagNameNS('*', 'decisionTable')[0];
    if (!table) {
        throw new Error('The DMN artifact does not contain a decision table.');
    }

    const namespace = table.namespaceURI;
    const rule = document.createElementNS(namespace, 'rule');
    rule.setAttribute('id', `Rule_${crypto.randomUUID().replaceAll('-', '')}`);
    const inputEntry = document.createElementNS(namespace, 'inputEntry');
    const inputText = document.createElementNS(namespace, 'text');
    inputText.textContent = '< -1000000';
    inputEntry.appendChild(inputText);
    const outputEntry = document.createElementNS(namespace, 'outputEntry');
    const outputText = document.createElementNS(namespace, 'text');
    outputText.textContent = '"never"';
    outputEntry.appendChild(outputText);
    rule.append(inputEntry, outputEntry);
    table.appendChild(rule);
    await importArtifact(modeler, new XMLSerializer().serializeToString(document), 'bpmn.io DMN Modeler fallback');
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
        return true;
    }

    return loadDiagram(instance, payload, openDiagram);
}

async function openDiagram(instance, payload) {
    await instance.importXML(payload);
    const diagram = instance.getViews().find(view => view.type === 'drd');
    if (diagram) {
        if (instance.getActiveView() !== diagram) {
            await instance.open(diagram);
        }
        instance.getActiveViewer().get('canvas').zoom('fit-viewport');
    }
}

async function exportXml(instance) {
    if (!instance) {
        return '';
    }

    if (instance.__vertexFallback) {
        return instance.payload || '';
    }

    const source = await rejectedSource(instance);
    if (source !== undefined) return source;

    if (typeof instance.saveXML === 'function') {
        const result = await instance.saveXML({ format: true });
        return result.xml || '';
    }

    return '';
}

function destroyInstance(instance) {
    if (instance && !instance.__vertexFallback && typeof instance.destroy === 'function') {
        instance.destroy();
    }
}

export const DmnModelerInterop = {
    createModeler: async function (containerId, dmnXml) {
        const ctor = getConstructor(['DmnModeler']);
        if (!ctor) {
            return fallbackInstance('DMN Modeler', containerId, dmnXml);
        }

        const modeler = new ctor({ container: `#${containerId}` });
        trackDiagram(modeler, containerId, 'DMN', true);
        await importArtifact(modeler, dmnXml, 'bpmn.io DMN Modeler fallback');
        return modeler;
    },
    getXml: async function (modeler) {
        return await exportXml(modeler);
    },
    loadXml: async function (modeler, dmnXml) {
        return await importArtifact(modeler, dmnXml, 'bpmn.io DMN Modeler fallback');
    },
    addDecisionRule: async function (modeler) {
        await addDecisionRule(modeler);
    },
    destroy: function (modeler) {
        destroyInstance(modeler);
    }
};

window.DmnModelerInterop = DmnModelerInterop;
