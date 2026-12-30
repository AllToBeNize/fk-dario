'use strict';
const term = new Terminal({fontFamily:'Consolas, "Microsoft YaHei UI", monospace', fontSize:16,
  theme:{background:'#101318',foreground:'#e4eaf3',cursor:'#99beff'},cursorBlink:true,
  scrollback:1500,screenReaderMode:true,allowProposedApi:false});
const fit = new FitAddon.FitAddon();
term.loadAddon(fit);
const host = document.getElementById('host');
term.open(host);
const post = data => window.chrome.webview.postMessage(data);
function size() { post([term.cols,term.rows]); }
term.onResize(size);
new ResizeObserver(()=>fit.fit()).observe(host);
term.onData(data=>post(data));
term.attachCustomKeyEventHandler(e=>{
  if(e.ctrlKey && e.shiftKey && e.code==='KeyC' && term.hasSelection()){
    if(e.type==='keydown') document.execCommand('copy');
    return false;
  }
  return true;
});
window.chrome.webview.addEventListener('message',({data})=>{
  if(data==='start'){fit.fit();size();term.focus();return;}
  if(typeof data==='object'){
    if(data.focus){term.focus();return;}
    if(typeof data.send==='string'){
      term.paste(data.send);
      setTimeout(()=>term.input('\r', true), 0);
      return;
    }
    term.write(data.sample,()=>post({test:term.buffer.active.getLine(0)?.translateToString(true)===data.sample}));
    return;
  }
  term.write(Uint8Array.from(atob(data), c=>c.charCodeAt(0)));
});
document.addEventListener('click',()=>term.focus());
window.addEventListener('focus',()=>term.focus());
fit.fit();
size();
