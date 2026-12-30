// Offline keyboard/host contract. No browser, system clipboard, SSH or external modules.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { runInNewContext } from "node:vm";

const script = readFileSync(new URL("../maintenance/viewer/viewer.js", import.meta.url), "utf8")
    .replace('import RFB from "./core/rfb.js";', "");
const keys = [], events = [], pasted = [], handlers = {};
let focus = true, incoming, view, requests = 0, provides = 0, now = 100;
const bridge = {
    postMessage(value) { events.push(value); },
    addEventListener(name, fn) { if (name === "message") incoming = data => fn({data}); }
};
class RFB {
    static messages = {
        extendedClipboardRequest() { requests++; },
        extendedClipboardProvide() { provides++; }
    };
    constructor(node, transport) {
        view = this;
        this._clipboardServerCapabilitiesFormats = {1:true};
        this._clipboardServerCapabilitiesActions = { [1<<27]:true, [1<<28]:true };
        transport.onmessage = () => {};
    }
    addEventListener(type, fn) { handlers[type] = fn; }
    sendKey(key, code, down) { keys.push([code, down]); }
    clipboardPasteFrom(value) { this._clipboardText = value; pasted.push(value); }
}
const window = {chrome:{webview:bridge}, addEventListener(type, fn){handlers[type]=fn;}};
const document = {getElementById:()=>({}), hasFocus:()=>focus};
runInNewContext(script, {window, document, RFB, performance:{now:()=>now}, atob, btoa, setTimeout, clearTimeout});
const notify = () => RFB.messages.extendedClipboardRequest(null, [1]);
const ask = () => RFB.messages.extendedClipboardProvide(null, [1], ["fixture"]);
function press(code, extra={}) {
    let stopped = false;
    handlers.keydown({isTrusted:true, ctrlKey:true, code, preventDefault(){},
        stopImmediatePropagation() {stopped=true;}, ...extra});
    return stopped;
}
incoming("AA==");
assert.ok(events.includes("clip:unicode"));
for (const mode of [0,1,2]) {
    incoming({mode});
    notify();
    ask();
}
assert.equal(requests,0);
assert.equal(provides,0);
incoming({mode:0});
assert.equal(press("KeyV"), false);
incoming({mode:2});
assert.equal(press("KeyV", {isTrusted:false}), false);
assert.equal(press("KeyV", {altKey:true}), false);
focus=false;
assert.equal(press("KeyV"), false);
focus=true;
assert.equal(press("KeyV"), true);
assert.equal(events.at(-1), "clip:paste");
handlers.keyup({isTrusted:true, ctrlKey:false, shiftKey:false});
const sample="中文\n한글\nhttps://example.test/";
incoming({paste:true,text:sample});
assert.deepEqual(pasted,[sample]);
ask(); ask();
assert.equal(provides,1);
assert.equal(view._clipboardText,null);
assert.deepEqual(keys,[["ControlLeft",true],["KeyV",undefined],["ControlLeft",false]]);
press("KeyC");
assert.equal(events.at(-1), "clip:copy");
notify();
assert.equal(requests,0);
incoming({armCopy:true});
notify(); notify();
assert.equal(requests,1);
handlers.clipboard({detail:{text:sample}});
assert.equal(events.at(-1), "clip:data:"+sample);
handlers.clipboard({detail:{text:"stale"}});
assert.ok(!events.includes("clip:data:stale"));
notify();
for (const revoke of [()=>handlers.blur(),()=>incoming({cancel:true}),
    ()=>{incoming({mode:0});incoming({mode:2});},()=>{now+=4001;}]) {
    incoming({armCopy:true});
    revoke();
    notify();
    assert.equal(requests,1);
}
press("KeyV");
incoming({mode:1});
incoming({armCopy:true});
notify();
assert.equal(requests,1);
assert.equal(view._clipboardText, null);
incoming({paste:true,text:"stale"});
assert.equal(pasted.length,1);
handlers.clipboard({detail:{text:"blocked"}});
assert.ok(!events.includes("clip:data:blocked"));
press("KeyV",{shiftKey:true});
handlers.keyup({isTrusted:true, ctrlKey:false, shiftKey:false});
incoming({paste:true,text:sample});
assert.deepEqual(keys.slice(-5).map(k=>k[0]),["ControlLeft","ShiftLeft","KeyV","ShiftLeft","ControlLeft"]);
press("KeyV");
handlers.blur();
ask();
assert.equal(provides,1);
incoming({paste:true,text:"inactive"});
assert.equal(pasted.length,2);
incoming({mode:0});
assert.equal(press("KeyV"),false);
console.log("Keyboard shortcuts, Unicode, one-shot requests, direction, timeout, revocation and focus passed.");
