// Both DMN and CMMN may leave the previous definitions in the toolkit after an import error.
const imports = new WeakMap();

export function trackDiagram(instance, containerId, notation, editable = false) {
    imports.set(instance, {
        container: document.getElementById(containerId),
        notation,
        editable,
        pending: Promise.resolve(),
        rejected: null
    });
}

export function loadDiagram(instance, xml, importXml) {
    const state = imports.get(instance);
    state.pending = state.pending.then(async () => {
        const { container, notation } = state;
        delete container.dataset.modelerReady;
        if (state.rejected) {
            state.rejected.message.remove();
            state.rejected = null;
            instance.attachTo(container);
        }
        try {
            await importXml(instance, xml);
            if (state.editable) container.dataset.modelerReady = 'true';
            return true;
        } catch {
            // Detach the canvas so an earlier diagram cannot be edited or mistaken for this source.
            instance.detach();
            const message = document.createElement('p');
            message.setAttribute('role', 'alert');
            message.textContent = `Cannot display this ${notation} source. Check the XML and import a valid diagram.`;
            container.append(message);
            state.rejected = { xml, message };
            return false;
        }
    });
    return state.pending;
}

export async function rejectedSource(instance) {
    const state = imports.get(instance);
    await state?.pending;
    return state?.rejected?.xml;
}

export async function requireEditableDiagram(instance) {
    if (await rejectedSource(instance) !== undefined) {
        throw new Error('Import a valid diagram before adding an element.');
    }
}
