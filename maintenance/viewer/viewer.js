import RFB from "./core/rfb.js";

// Only the local WebView2 host can supply the already-authenticated SSH byte stream.
const bridge = window.chrome.webview;
const channel = {
    readyState: "open", binaryType: "arraybuffer", protocol: "",
    onerror: null, onmessage: null, onopen: null, onclose: null,
    send(bytes) {
        const data = bytes instanceof Uint8Array ? bytes : new Uint8Array(bytes);
        const text = data.toBase64 ? data.toBase64() : btoa(String.fromCharCode(...data));
        bridge.postMessage("in:" + text);
    },
    close() {
        if (this.readyState === "closed") return;
        this.readyState = "closed";
        bridge.postMessage("closed");
    }
};

bridge.addEventListener("message", event => {
    try {
        if (typeof event.data === "object") {
            if (typeof event.data?.shortcut === "string") {
                insertShortcut(event.data.shortcut);
                return;
            }
            handleClipboard(event.data);
            return;
        }
        const data = Uint8Array.fromBase64 ? Uint8Array.fromBase64(event.data)
            : Uint8Array.from(atob(event.data), ch => ch.charCodeAt(0));
        channel.onmessage({data: data.buffer});
        if (!unicodeReady && client._clipboardServerCapabilitiesFormats[1] &&
            client._clipboardServerCapabilitiesActions[1 << 27] &&
            client._clipboardServerCapabilitiesActions[1 << 28]) {
            unicodeReady = true;
            bridge.postMessage("clip:unicode");
        }
        bridge.postMessage("ack");
    } catch {
        bridge.postMessage("error");
    }
});

const client = new RFB(document.getElementById("desktop"), channel, {shared: false});
// Local buttons can only type fixed CLI selectors or a validated launch line.
// Never synthesize Return, send user labels, or access the system clipboard here.
function insertShortcut(value) {
    const launch = /^(?:~\u002f\.local\/bin\/)?claude --(?:resume|session-id) [a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}(?: --model (?:sonnet|opus|haiku))?(?: --effort (?:low|medium|high|xhigh|max))? --permission-mode (?:default|plan|bypassPermissions) --tools "" --strict-mcp-config$/;
    const bound = /^JUSTCODE_SESSION=[0-9a-f]{20} (.+) --mcp-config \/etc\/justcode\/jct_[0-9a-f]{24}\.json$/.exec(value);
    if (!document.hasFocus() || /[\r\n]/.test(value) ||
        (!["/resume", "/model", "/effort"].includes(value) && !launch.test(bound ? bound[1] : value))) return;
    cancelTransfers();
    client.focus();
    for (const ch of value) client.sendKey(ch.charCodeAt(0), null);
}
client.scaleViewport = true;
client.resizeSession = false;
client.qualityLevel = 7;
client.compressionLevel = 3;
client.focusOnClick = true;

// Clipboard access stays in the WPF host. Only a real keyboard gesture in the
// active, bundled viewer can ask it to read Windows text.
let sharing = 0, pending = null, ctrlHeld = false, shiftHeld = false, unicodeReady = false;
let copyUntil = 0, awaitingText = false, offerUntil = 0, expiry;

function revokeOffer() {
    clearTimeout(expiry);
    offerUntil = 0;
    client._clipboardText = null;
}

function cancelTransfers() {
    pending = null;
    copyUntil = 0;
    awaitingText = false;
    revokeOffer();
}

// noVNC 1.7 advertises zero unsolicited bytes, but normally requests the data
// on every Notify. Gate its two outbound messages, not just the clipboard event
// (by then the payload would already have crossed SSH). One viewer per page.
const {extendedClipboardRequest, extendedClipboardProvide} = RFB.messages;
if (typeof extendedClipboardRequest !== "function" || typeof extendedClipboardProvide !== "function")
    throw new Error("Unsupported clipboard transport");
RFB.messages.extendedClipboardRequest = (socket, formats) => {
    if (sharing !== 2 || awaitingText || performance.now() >= copyUntil) return;
    awaitingText = true;
    extendedClipboardRequest(socket, formats);
};
RFB.messages.extendedClipboardProvide = (socket, formats, values) => {
    if (!sharing || performance.now() >= offerUntil) return;
    revokeOffer();
    extendedClipboardProvide(socket, formats, values);
};

function handleClipboard(message) {
    if (Number.isInteger(message.mode)) {
        sharing = message.mode;
        cancelTransfers();
        return;
    }
    if (message.cancel) {
        cancelTransfers();
        return;
    }
    if (typeof message.armCopy === "boolean") {
        cancelTransfers();
        if (sharing === 2 && message.armCopy) copyUntil = performance.now() + 4000;
        return;
    }
    const request = pending;
    pending = null;
    if (!sharing) return;
    if (message.paste && (!request || !document.hasFocus() || performance.now() > request.until)) return;
    if (typeof message.text === "string") {
        // Do not fall back to unsolicited legacy RFB clipboard transfers.
        if (!unicodeReady) {
            bridge.postMessage("clip:unsupported");
            return;
        }
        revokeOffer();
        offerUntil = performance.now() + 4000;
        expiry = setTimeout(revokeOffer, 4000);
        client.clipboardPasteFrom(message.text);
    }
    if (!message.paste) return;
    // WPF replies asynchronously. Preserve the original shortcut even when the
    // user released its modifiers while the native clipboard was being read.
    client.sendKey(0xffe3, "ControlLeft", true);
    if (request.shift && !shiftHeld) client.sendKey(0xffe1, "ShiftLeft", true);
    client.sendKey(0x76, "KeyV");
    if (request.shift && !shiftHeld) client.sendKey(0xffe1, "ShiftLeft", false);
    if (!ctrlHeld || request.right) client.sendKey(0xffe3, "ControlLeft", false);
}

let rightControl = false;
window.addEventListener("keydown", e => {
    if (!e.isTrusted || !sharing || !document.hasFocus()) return;
    ctrlHeld = e.ctrlKey;
    shiftHeld = e.shiftKey;
    if (e.code === "ControlRight") rightControl = true;
    if (!e.ctrlKey || e.metaKey || e.altKey || e.isComposing) return;
    if (e.code === "KeyC" || e.code === "KeyX" || e.code === "Insert") {
        if (!e.repeat) {
            cancelTransfers();
            bridge.postMessage("clip:copy");
        }
    } else if (e.code === "KeyV") {
        e.preventDefault();
        e.stopImmediatePropagation();
        if (e.repeat || (pending && performance.now() <= pending.until)) return;
        cancelTransfers();
        pending = { shift: e.shiftKey, right: rightControl, until: performance.now() + 1800 };
        bridge.postMessage("clip:paste");
    }
}, true);
window.addEventListener("keyup", e => {
    if (!e.isTrusted) return;
    ctrlHeld = e.ctrlKey;
    shiftHeld = e.shiftKey;
    if (e.code === "ControlRight") rightControl = false;
}, true);
window.addEventListener("blur", () => {
    ctrlHeld = shiftHeld = rightControl = false;
    cancelTransfers();
});
client.addEventListener("clipboard", e => {
    if (sharing !== 2 || !awaitingText || performance.now() >= copyUntil) return;
    copyUntil = 0;
    awaitingText = false;
    const text = e.detail.text;
    if (typeof text !== "string" || !text) return;
    bridge.postMessage(text.length > 131072 ? "clip:large" : "clip:data:" + text);
});
client.addEventListener("connect", () => {
    client.focus();
    bridge.postMessage("connected");
});
client.addEventListener("disconnect", () => bridge.postMessage("closed"));
client.addEventListener("credentialsrequired", () => bridge.postMessage("error"));
client.addEventListener("securityfailure", () => bridge.postMessage("error"));
bridge.postMessage("ready");
