import BpmnModeler from 'bpmn-js/lib/Modeler';
import { CreateAppendAnythingModule } from 'bpmn-js-create-append-anything';
import TokenSimulationModule from 'bpmn-js-token-simulation';

window.BpmnJS = BpmnModeler;
window.BpmnModeler = BpmnModeler;
window.BpmnCreateAppendAnythingModule = CreateAppendAnythingModule;
window.BpmnTokenSimulationModule = TokenSimulationModule;
