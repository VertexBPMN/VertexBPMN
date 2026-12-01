function getElement(containerId) {
    return document.getElementById(containerId);
}

function parseSchema(formJson) {
    const schema = JSON.parse(formJson);
    if (schema?.type !== 'default' || (schema.components !== undefined && !Array.isArray(schema.components))) {
        throw new Error('Expected a form with type "default" and an array of components.');
    }
    return schema;
}

function renderFormFallback(containerId, title, schema) {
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
    note.textContent = 'form-js bundle not available in this environment. The schema is still loaded and preserved.';
    wrapper.appendChild(note);

    const pre = document.createElement('pre');
    pre.textContent = JSON.stringify(schema, null, 2);
    wrapper.appendChild(pre);

    container.appendChild(wrapper);
}

function enablePaletteClicks(container, form) {
    const listeners = new AbortController();
    const options = { signal: listeners.signal };
    const paletteButton = target => target.closest('button.fjs-palette-field[data-field-type]');

    container.addEventListener('keydown', event => {
        // form-js inserts on Enter itself. Suppress the button's subsequent click.
        if (event.code === 'Enter' && paletteButton(event.target)) {
            event.preventDefault();
        }
    }, options);

    container.addEventListener('click', event => {
        const button = paletteButton(event.target);
        if (button) {
            const root = form.get('formFieldRegistry').getForm();
            form.get('modeling').addFormField({ type: button.dataset.fieldType }, root, root.components.length);
        }
    }, options);
    form.on('form.destroy', () => listeners.abort());
}

async function replaceEditor(form, schema) {
    // Import off-canvas so a rejected document leaves the open draft and its undo history intact.
    const next = new window.FormEditor.FormEditor();
    try {
        await next.importSchema(schema);
        next.attachTo(form.container);
    } catch (error) {
        next.destroy();
        throw error;
    }
    form.editor?.destroy();
    form.editor = next;
    enablePaletteClicks(form.container, next);
    form.container.setAttribute('data-modeler-ready', 'true');
}

export const FormBuilderInterop = {
    createForm: async function (containerId, formJson) {
        const schema = parseSchema(formJson);
        const ctor = window.FormEditor && window.FormEditor.FormEditor;
        if (typeof ctor !== 'function') {
            renderFormFallback(containerId, 'bpmn.io form-js Builder fallback', schema);
            return { __vertexFallback: true, containerId, schema };
        }

        const form = { container: getElement(containerId), editor: null };
        await replaceEditor(form, schema);
        return form;
    },
    getJson: async function (form) {
        if (!form) {
            return '{}';
        }

        if (form.__vertexFallback) {
            return JSON.stringify(form.schema || {}, null, 2);
        }

        return JSON.stringify(form.editor.getSchema(), null, 2);
    },
    loadJson: async function (form, formJson) {
        const schema = parseSchema(formJson);
        if (!form) {
            return;
        }

        if (form.__vertexFallback) {
            form.schema = schema;
            renderFormFallback(form.containerId, 'bpmn.io form-js Builder fallback', schema);
            return;
        }

        await replaceEditor(form, schema);
    },
    addTextField: async function (form, key, label) {
        const schema = parseSchema(await FormBuilderInterop.getJson(form));
        schema.components = Array.isArray(schema.components) ? schema.components : [];
        if (schema.components.some(component => component.key === key)) {
            throw new Error(`A form field with key '${key}' already exists.`);
        }
        schema.components.push({
            type: 'textfield',
            key,
            label,
            id: `Field_${crypto.randomUUID().replaceAll('-', '')}`
        });
        await FormBuilderInterop.loadJson(form, JSON.stringify(schema));
    },
    destroy: function (form) {
        form?.editor?.destroy();
    }
};

window.FormBuilderInterop = FormBuilderInterop;
