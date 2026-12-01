# bpmn.io Studio Shell

The Studio uses a thin, stable shell around the bpmn.io family of toolkits. Razor pages own workflow actions such as load, save, export and deploy. Reusable surface components own the browser canvas and call JavaScript interop modules.

## Surfaces

| Artifact | Editor component | Viewer component | Toolkit target |
| --- | --- | --- | --- |
| BPMN | `BpmnModelerSurface` | `BpmnViewerSurface` | `bpmn-js` Modeler / NavigatedViewer |
| DMN | `DmnModelerSurface` | `DmnViewerSurface` | `dmn-js` Modeler / Viewer |
| Forms | `FormBuilderSurface` | `FormViewerSurface` | `form-js` Editor / Viewer |
| CMMN | `CmmnModelerSurface` | `CmmnViewerSurface` | `cmmn-js` Modeler / Viewer |

In the BPMN modeler, select a shape in the left palette and click its destination on the canvas. The **…** entry opens the searchable **Create element** library. Boundary events attach to an activity, and event-subprocess start events belong inside an event subprocess.

The DMN palette is available in the decision requirements diagram. From a decision table, choose **View DRD** to return to the diagram. In CMMN, place plan items inside a case plan or expanded stage and attach criteria to a valid border. In the Form Builder, click a component to append it or drag it to the desired position. The Viewer tab previews the current draft.

## Asset pipeline

Runtime assets stay local under `src/VertexBPMN.Studio/wwwroot/lib/<toolkit>/` and are loaded by `Components/App.razor`. The Studio-specific wrapper modules live under `src/VertexBPMN.Studio/wwwroot/js/`.

The local browser bundles are generated from pinned npm packages in `src/VertexBPMN.Studio/package.json` and `package-lock.json`:

| Package | Version |
| --- | --- |
| `bpmn-js` | `18.33.1` |
| `bpmn-js-create-append-anything` | `2.2.0` |
| `bpmn-js-token-simulation` | `1.1.0` |
| `bpmn-js-properties-panel` | `5.65.4` |
| `@bpmn-io/properties-panel` | `3.60.2` |
| `dmn-js` | `18.1.0` |
| `@bpmn-io/form-js` | `2.2.0` |
| `cmmn-js` | `0.20.0` |
| `esbuild` | `0.28.2` |

Build manually from `src/VertexBPMN.Studio`:

```bash
npm ci
npm run build:bpmnio
```

The Studio project also runs the asset build through the `BuildBpmnIoAssets` MSBuild target when inputs are newer than the generated files. The fast CI build uses the checked-in assets. Regenerate and commit the bundles, stylesheets and fonts when changing toolkit dependencies.

The wrapper modules intentionally check for toolkit constructors at runtime:

- BPMN modeler: `window.BpmnJS` or `window.BpmnModeler`
- BPMN viewer: `window.BpmnNavigatedViewer` or `window.BpmnViewer`
- DMN: `window.DmnModeler`, `window.DmnViewer`
- Forms: `window.FormEditor.FormEditor`, `window.FormViewer.Form`
- CMMN: `window.CmmnModeler`, `window.CmmnViewer`

If a bundle is missing or still a placeholder, the wrapper renders a non-editing fallback and preserves the XML/JSON artifact. This keeps Playwright and the Studio shell stable while real toolkit bundles are updated.

## User flows covered

- BPMN: load template, edit, preview, export XML, deploy to repository API.
- DMN: edit decision table XML, preview, export, deploy, evaluate, list definitions/instances.
- Forms: edit schema, save a Studio draft, preview runtime rendering, export JSON.
- CMMN: load template, edit, preview, export, register model and execute existing case actions.

## Test coverage

`tests/VertexBPMN.Studio.UiTests/StudioUiContractTests.cs` contains Playwright smoke coverage for all four shells. The test verifies headings, primary save/deploy buttons, export buttons, editor surfaces and viewer surfaces.

Phase 2 Vertex extensions: `vertex.json` is bundled into the properties-panel asset and copied to `wwwroot/lib/vertex-bpmn-moddle/vertex.json`. See [vertex-bpmn-moddle.md](vertex-bpmn-moddle.md).

`ElementLibraryTests` and `BpmnCreateMenuTests` exercise the native libraries, placement, export and preview through the Studio pages in Chromium.
