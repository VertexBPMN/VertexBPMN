// cmmn-js 0.20 uses callbacks and draws only elements with Diagram Interchange data.
// Older Studio exports and runtime definitions can contain just the semantic case.
export function enableCasePlanLayout(toolkit) {
    toolkit.on('import.parse.complete', 1250, ({ definitions, error, context }) => {
        if (error || definitions.CMMNDI?.diagrams?.length) {
            return;
        }

        const moddle = toolkit.get('moddle');
        const di = definitions.CMMNDI || moddle.create('cmmndi:CMMNDI');
        definitions.set('CMMNDI', di);
        di.$parent = definitions;
        let nextId = 0;
        function identify(element) {
            if (!element.id) {
                let id;
                do {
                    id = 'StudioLayout_' + ++nextId;
                } while (Object.hasOwn(context.elementsById, id));
                element.id = id;
                context.elementsById[id] = element;
            }
        }

        const diagram = moddle.create('cmmndi:CMMNDiagram');
        identify(diagram);
        di.get('diagrams').push(diagram);
        diagram.$parent = di;

        function addShape(element, x, y, width, height) {
            identify(element);
            const bounds = moddle.create('dc:Bounds', { x, y, width, height });
            const shape = moddle.create('cmmndi:CMMNShape', { cmmnElementRef: element, bounds });
            identify(shape);
            bounds.$parent = shape;
            shape.$parent = diagram;
            diagram.get('diagramElements').push(shape);
        }

        const drawn = new Set();
        function placeItem(item, x, y, extraItems = []) {
            const definition = item.definitionRef || item;
            let width = 100;
            let height = 80;
            if (definition.$instanceOf('cmmn:PlanFragment')) {
                const contents = [...definition.get('planItems'), ...planningItems(definition.planningTable), ...extraItems];
                let nextX = x + 45;
                let nextY = y + 60;
                let rowHeight = 0;
                let column = 0;
                for (const child of contents) {
                    // A shared stage definition can refer to the same semantic plan item more than once.
                    if (drawn.has(child)) continue;
                    drawn.add(child);
                    if (column === 3) {
                        nextX = x + 45;
                        nextY += rowHeight + 45;
                        rowHeight = 0;
                        column = 0;
                    }
                    const size = placeItem(child, nextX, nextY);
                    nextX += size.width + 45;
                    rowHeight = Math.max(rowHeight, size.height);
                    width = Math.max(width, nextX - x);
                    column++;
                }
                width = Math.max(480, width);
                height = Math.max(280, nextY + rowHeight + 60 - y);
            } else if (definition.$instanceOf('cmmn:EventListener') || item.$instanceOf('cmmn:CaseFileItem')) {
                width = 40;
                height = 45;
            } else if (definition.$instanceOf('cmmn:Milestone')) {
                height = 45;
            }

            addShape(item, x, y, width, height);
            for (const [criteria, side] of [[item.entryCriteria, x], [item.exitCriteria, x + width]]) {
                criteria?.forEach((criterion, index) => {
                    const center = y + height * (index + 1) / (criteria.length + 1);
                    addShape(criterion, side - 10, center - 14, 20, 28);
                });
            }
            return { width, height };
        }

        let top = 60;
        for (const caseModel of definitions.get('cases')) {
            const plan = caseModel.casePlanModel;
            if (!plan) {
                continue;
            }

            const fileItems = caseModel.caseFileModel?.get('caseFileItems') || [];
            const { height } = placeItem(plan, 100, top, fileItems);
            top += height + 80;
        }
    });
}

function planningItems(table) {
    return (table?.get('tableItems') || []).flatMap(item =>
        item.$instanceOf('cmmn:DiscretionaryItem') ? [item] : planningItems(item));
}

export async function importCmmnDiagram(toolkit, xml) {
    await new Promise((resolve, reject) => {
        toolkit.importXML(xml, error => error ? reject(error) : resolve());
    });
    toolkit.get('canvas').zoom('fit-viewport');
}
