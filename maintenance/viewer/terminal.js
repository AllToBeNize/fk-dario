'use strict';
const openLink = (target,labelled=false) => post({open:target,labelled});
const term = new Terminal({fontFamily:'Consolas, "Microsoft YaHei UI", monospace', fontSize:16,
  theme:{background:'#181a19',foreground:'#e4eaf3',cursor:'#99beff'},cursorBlink:true,
  // The program chooses the visible label of these links, so the host shows the real address first.
  linkHandler:{allowNonHttpProtocols:true,activate:(_,target)=>openLink(target,true)},
  scrollback:1500,screenReaderMode:true,allowProposedApi:false});
// Quoted paths may contain spaces. Bare ones stop at whitespace, brackets and Chinese punctuation.
const stop = '\\s"\'`<>|*?，。；：、！？（）【】《》「」“”()\\[\\]{}│';
const absolute = new RegExp('(["\'`])((?:[A-Za-z]:[\\\\/]|file:///)[^"\'`<>|*?]+)\\1|https?://[^'+stop.replace('*?','').replace('()','')+']+|'+
  '(?<![A-Za-z0-9])(?:file:///)?[A-Za-z]:[\\\\/][^'+stop+']*','g');
const relative = new RegExp('(?<![^'+stop+'])(?:\\.{1,2}[\\\\/])?(?:[^'+stop+'\\\\/:]+[\\\\/])+[^'+stop+'\\\\/:]+\\.[A-Za-z][A-Za-z0-9]{0,9}(?::\\d+(?::\\d+)?)?','g');
let inProject = false;
function findLinks(text){
  const found=[];
  const add=(start,target)=>{
    target=target.replace(/[.,;:!?]+$/,'');
    if(target.startsWith('http')&&target.endsWith(')')&&!target.includes('(')) target=target.replace(/\)+[.,;:!?]*$/,'');
    if(target && !found.some(x=>start<x.start+x.target.length && x.start<start+target.length)) found.push({start,target});
  };
  for(const m of text.matchAll(absolute)) add(m.index+(m[2]?1:0),m[2]??m[0]);
  if(inProject) for(const m of text.matchAll(relative)) add(m.index,m[0]);
  return found;
}
// Text of one logical line plus the cell where each UTF-16 unit is drawn. Chinese characters take two cells.
function readLine(y){
  const buffer=term.buffer.active;
  while(y>0 && buffer.getLine(y)?.isWrapped) y--;
  let text='';const cells=[];
  for(let line=buffer.getLine(y);line;line=buffer.getLine(++y)){
    for(let x=0;x<line.length;x++){
      const cell=line.getCell(x);
      if(!cell || cell.getWidth()===0) continue;
      const chars=cell.getChars()||' ';
      for(let i=0;i<chars.length;i++) cells.push({x:x+1,y:y+1,end:x+cell.getWidth()});
      text+=chars;
    }
    if(!buffer.getLine(y+1)?.isWrapped) break;
  }
  return {text,cells};
}
term.registerLinkProvider({provideLinks(y,done){
  const {text,cells}=readLine(y-1);
  const links=findLinks(text).map(({start,target})=>{
    const a=cells[start],b=cells[start+target.length-1];
    return {text:target,range:{start:{x:a.x,y:a.y},end:{x:b.end,y:b.y}},activate:()=>openLink(target)};
  });
  done(links.length?links:undefined);
}});
// The first message is only submitted into an empty Claude prompt, never into a login or confirmation page.
function screenRows(){
  const buffer=term.buffer.active,rows=[];
  for(let y=0;y<term.rows;y++) rows.push(buffer.getLine(buffer.baseY+y)?.translateToString(true)??'');
  return rows;
}
// Official hints inside the input row are dim. The first letter may sit under the drawn cursor.
function isGray(at,end){
  const buffer=term.buffer?.active;
  if(!buffer) return false;
  let gray=0,marker=false;
  for(let y=at;y<end;y++){
    const line=buffer.getLine((buffer.baseY??0)+y);
    for(let x=0;x<(line?.length??0);x++){
      const cell=line.getCell(x),chars=cell?.getChars();
      if(!chars?.trim() || /^[│|]$/.test(chars)) continue;
      if(!marker){marker=true;continue;}
      const color=cell.getFgColor?.(),rgb=cell.isFgRGB?.() && [color>>16&255,color>>8&255,color&255];
      if(cell.isDim?.() || cell.isFgPalette?.() && (color===8 || color>=236 && color<=248) ||
        rgb && Math.max(...rgb)-Math.min(...rgb)<16 && Math.max(...rgb)<180) gray++;
      else if(!(gray===0 && cell.isInverse?.())) return false;
    }
  }
  return gray>0;
}
// The input row between its two rules. Dialogs and pickers replace it, so finding it means the prompt is there.
function promptBox(rows=screenRows()){
  const rule=r=>/^\s*[─━]{6,}/.test(r??'');
  const at=rows.findLastIndex((r,i)=>/^[\s│|]*[❯>](\s|$)/.test(r) && rule(rows[i-1]));
  if(at<1) return null;
  const end=rows.findIndex((r,i)=>i>at && i<=at+14 && rule(r));
  if(end<0) return null;
  const lines=rows.slice(at,end).map((r,i)=>(i?r:r.replace(/^[\s│|]*[❯>]/,'')).replace(/^[\s│|]+|[\s│|]+$/g,''));
  if(lines.some(r=>/^[❯>]?\s*\d+[.)]\s/.test(r)) && /enter to (confirm|continue|select)|esc to (cancel|exit)/i.test(rows.slice(at).join('\n'))) return null;
  const text=lines.filter(Boolean).reduce((a,b)=>a+(a && /[ -~]$/.test(a) && /^[ -~]/.test(b)?' ':'')+b,'');
  const sample=/^Try "/.test(text),gray=!!text && !sample && isGray(at,end);
  return {at,end,text,gray,empty:!text || sample || gray};
}
// The official next-prompt suggestion. Other gray notes in the same place are not something to send.
function readSuggestion(){
  const box=promptBox();
  return box?.gray && !readState()?.working && !/^(press |esc |ctrl|shift)/i.test(box.text)?box.text.slice(0,400):'';
}
// What the official screen currently shows. Unknown screens report nothing instead of a guess.
function readState(){
  const rows=screenRows().filter(r=>r.trim()).slice(-10);
  const working=rows.some(r=>/esc to interrupt/i.test(r) || /…\s*\((?:\d+[hms]\s*)+/.test(r));
  const box=promptBox();
  if(!working && !box && !promptReady()) return null;
  const tail=rows.slice(-6).join('\n');
  const mode=/bypass permissions on/i.test(tail)?'bypass':/plan mode on/i.test(tail)?'plan':
    /accept edits on/i.test(tail)?'accept':/\bauto mode on/i.test(tail)?'auto':box || promptReady()?'default':null;
  return {working,mode};
}
// Extra words of the official working line, such as "↓ 8.9k tokens · thinking".
function readProgress(rows=screenRows()){
  const line=rows.findLast(r=>/…\s*\((?:\d+[hms]\s*)+/.test(r))?.match(/…\s*\((.*)\)?/)?.[1]??'';
  return {tokens:line.match(/([\d.]+k?) tokens/)?.[1]??null,thinking:/\bthinking\b/.test(line)};
}
// Our status line below the official prompt. Null when the server entry does not provide it.
function readUsage(){
  const text=screenRows().filter(r=>r.trim()).slice(-6).filter(r=>r.includes('◈')).join('  ');
  if(!text) return null;
  const part=name=>text.match(new RegExp('(?:^|\\s)'+name+' (\\d{1,4}(?:\\.\\d)?)%(?: ((?:\\d+[dhm]){1,2}|\\d+k/\\d+k))?(?=\\s|$)'));
  const number=name=>{const m=part(name);return m?+m[1]:null;};
  const cost=text.match(/\$(\d+\.\d\d)(?=\s|$)/);
  return {five:number('5h'),fiveLeft:part('5h')?.[2]??null,week:number('7d'),weekLeft:part('7d')?.[2]??null,
    context:number('ctx'),tokens:part('ctx')?.[2]??null,cost:cost?+cost[1]:null,cpu:number('cpu'),memory:number('mem'),disk:number('disk'),
    model:text.match(/ model (\S+(?: \S+)*)/)?.[1]??null,effort:text.match(/ effort (low|medium|high|xhigh|max)(?=\s|$)/)?.[1]??null};
}
// The toolbar shows these numbers, so the two source rows are not drawn. They stay in the buffer for readUsage.
function statusRows(rows){
  const last=rows.map((r,i)=>r.trim()?i:-1).filter(i=>i>=0).slice(-6);
  return last.filter(i=>/^\s*◈ (5h|cpu) (\d|-)/.test(rows[i]));
}
// The composer replaces the official input row. It is hidden only while empty, so anything typed there shows up.
function promptRows(rows){
  const box=promptBox(rows);
  if(!box?.empty) return [];
  const {at,end}=box;
  const footer=rows.map((r,i)=>i>end && /shift\+tab to cycle|^\s*\? for shortcuts/.test(r)?i:-1).filter(i=>i>=0);
  return [...Array.from({length:end-at+2},(_,i)=>at-1+i),...footer];
}
// The last thing Claude said on the official screen, without tool lines.
function lastWords(old=true){
  const buffer=term.buffer.active,rows=[];
  for(let y=Math.max(0,buffer.length-400);y<buffer.length;y++) rows.push(buffer.getLine(y)?.translateToString(true)??'');
  // A running tool has a blinking dot, so its row must be recognised with and without one.
  const mark=/^\s*[●⏺]\s+/,tool=/^\s*(?:[●⏺]\s+)?(?:[\w.:-]+(?: - [\w.:-]+)?\(|.*\(MCP\)|(?:Call|Read|Search|Runn?|Ran|Writ|Wrote|Edit|List|Fetch|Us|Quer|Updat|Creat)\w*\b.*(?:…|\.\.\.|ctrl\+o|\b\d+ (?:times?|files?|patterns?|commands?|director(?:y|ies)|tools?)\b))/;
  const at=rows.findLastIndex(r=>mark.test(r) && !tool.test(r));
  // Anything above the user's latest message belongs to an earlier answer.
  if(at<0 || !old && rows.slice(at+1).some((r,i)=>/^\s*❯\s+\S/.test(r) && !/^\s*[─━]{6,}/.test(rows[at+i]))) return '';
  const out=[rows[at].replace(mark,'')];
  for(const r of rows.slice(at+1)){
    if(/^\s*[●⏺⎿❯>✻✢✳✶✽·*]\s/.test(r) || tool.test(r) || /^\s*[─━]{6,}/.test(r)) break;
    out.push(r.replace(/^ {2}/,''));
  }
  return out.join('\n').trim().slice(0,4000);
}
// A numbered choice the official screen is asking for. Lists inside the conversation have no cursor or keep the input row.
function readDialog(rows=screenRows()){
  if(promptBox(rows)) return null;
  if(rows.some(r=>/^[\s│|]*[❯>](\s+Try ".*)?[\s│|]*$/.test(r))) return null;
  let options=[],selected=-1,first=-1,last=-1;
  rows.forEach((r,i)=>{
    const m=r.match(/^[\s│|]*(❯\s*)?(\d{1,2})[.)]\s+(\S.*?)[\s│|]*$/);
    if(!m) return;
    if(+m[2]===1){options=[];selected=-1;first=i;}
    if(+m[2]!==options.length+1) return;
    if(m[1]) selected=options.length;
    options.push(m[3].slice(0,160));last=i;
  });
  if(options.length<2 || selected<0 || rows.slice(last+1).filter(r=>r.trim()).length>8) return null;
  const question=rows.slice(0,first).map(r=>r.replace(/[│|]/g,' ').trim()).filter(r=>r && !/^[─━╌╭╮╰╯\s]+$/.test(r)).slice(-3).join('\n').slice(0,600);
  return {question,options,selected};
}
// Moves the official cursor one confirmed step at a time and presses Enter only on the chosen row.
function choose(index,labels,before=-1,left=60){
  const d=readDialog();
  if(!d || d.options.join('\n')!==labels || index>=d.options.length || !left){post({chosen:false});return;}
  if(d.selected===index){
    const typing=/^(other|type|no, and tell|tell claude)/i.test(d.options[index]);
    term.input('\r',true);
    post({chosen:true});
    if(typing){if(typeof chat!=='undefined') chat?.terminal();term.focus();}
    return;
  }
  if(d.selected!==before) term.input(d.selected<index?'\x1b[B':'\x1b[A',true);
  setTimeout(()=>choose(index,labels,d.selected,left-1),60);
}
function hideStatusRows(){
  const buffer=term.buffer.active,drawn=host.querySelector('.xterm-rows')?.children;
  if(!drawn) return;
  const hidden=buffer.viewportY===buffer.baseY?[...statusRows(screenRows()),...promptRows(screenRows())]:[];
  for(let i=0;i<drawn.length;i++){
    const display=hidden.includes(i)?'none':'';
    if(drawn[i].style.display!==display) drawn[i].style.display=display;
  }
}
// The CLI asks about the home folder in every session. The user accepted it once and for all for this account,
// so answer exactly that page: same folder, and only while "Yes" is the highlighted choice.
let trustFolder=null;
function trustKey(){
  if(!trustFolder) return null;
  const rows=screenRows().map(r=>r.trim()).filter(Boolean);
  if(!rows.includes('Trust this folder?') || !rows.includes(trustFolder) ||
    !rows.some(r=>r.startsWith('This is your home folder')) || !rows.some(r=>/^enter to confirm\b/i.test(r))) return null;
  const chosen=rows.filter(r=>r.startsWith('❯'));
  if(chosen.length!==1) return null;
  if(/^❯\s*Yes, I trust this folder$/.test(chosen[0])) return 'enter';
  return /^❯\s*No, exit$/.test(chosen[0])?'down':null;
}
let reported='',reporting=0;
// At most four reports a second, also while output keeps streaming.
function reportState(){
  if(reporting) return;
  reporting=setTimeout(()=>{
    reporting=0;
    const key=trustKey();
    if(key){
      if(key==='enter') trustFolder=null;
      post({trust:key});
    }
    const report={state:readState(),usage:readUsage(),dialog:readDialog(),suggestion:readSuggestion()};
    checkLeftover();
    chat?.state(report.state,report.dialog,readProgress());
    chat?.writing(report.state?.working?lastWords(false):'');
    const text=JSON.stringify(report);
    if(text===reported) return;
    reported=text;
    post(report);
  },250);
}
// Stopping early puts the message back into the official input row. It moves to the visible composer; anything else
// found there is left alone and only mentioned.
let lastSent='',leftover=0,mentioned='';
function leftText(){
  const box=promptBox();
  return box && !box.empty && !readState()?.working && chat?.visible()?box.text:'';
}
function checkLeftover(){
  if(!leftText()){
    clearTimeout(leftover);leftover=0;
    if(mentioned){mentioned='';post({leftover:false});}
    return;
  }
  leftover||=setTimeout(()=>{
    leftover=0;
    const text=leftText(),same=x=>x.replace(/\s+/g,'');
    if(!text || text===mentioned) return;
    if(lastSent && same(text)===same(lastSent)){
      const back=lastSent;lastSent='';
      // Documented key: deletes to the start of the line, repeated for more lines.
      for(let i=back.split('\n').length*2;i>0;i--) term.input('\x15',true);
      post({restore:back});
    }
    else{mentioned=text;post({leftover:true});}
  },1500);
}
function submit(text){
  if(!text.startsWith('/')) lastSent=text;
  chat?.sent(text);
  term.paste(text);
  setTimeout(()=>term.input('\r', true), 0);
}
// Shift+Tab also means "allow all" in some approval dialogs, so every press needs a visible empty prompt.
function changeMode(target,left=6){
  const state=promptReady()?readState():null;
  if(!state || !left){post({changed:false});return;}
  if(state.mode===target){post({changed:true});return;}
  term.input('\x1b[Z',true);
  setTimeout(()=>changeMode(target,left-1),400);
}
function promptReady(){
  const rows=screenRows(),box=promptBox(rows);
  if(box) return box.empty;
  if(rows.some(r=>/^[\s│|]*[❯>]?\s*\d+[.)]\s+(yes|no)\b/i.test(r) || /^[\s│|]*[❯>]\s*\d+[.)]/.test(r) ||
    /enter to (confirm|continue)|press enter|esc to (cancel|exit)|login method|paste code/i.test(r))) return false;
  return rows.filter(r=>/^[\s│|]*[❯>](\s+Try ".*)?[\s│|]*$/.test(r)).length===1;
}
let watching;
function watchPrompt(){
  clearInterval(watching);
  let seen=0,left=75;
  watching=setInterval(()=>{
    seen=promptReady()?seen+1:0;
    if(seen<3 && --left>0) return;
    clearInterval(watching);
    post({ready:seen>=3});
  },400);
}
const fit = new FitAddon.FitAddon();
term.loadAddon(fit);
const host = document.getElementById('host');
term.open(host);
const post = data => window.chrome.webview.postMessage(data);
const chat = typeof createChat==='function'?createChat({post,findLinks,openLink,showTerminal:()=>{term.scrollToBottom();term.focus();},
  // Documented key for "send queued messages now". It works in every terminal, unlike Ctrl+Enter.
  sendNow:()=>{if(readState()?.working) term.input('\x18\x13',true);}}):null;
// A conversation joined in the background has no visible area yet and keeps a usual size until it is shown.
function refit(){if(host.clientWidth>80 && host.clientHeight>60) fit.fit();else if(term.cols<40 || term.rows<10) term.resize(120,30);}
function size() { post([term.cols,term.rows]); }
term.onResize(size);
term.onRender?.(hideStatusRows);
term.onTitleChange?.(title=>post({title}));
const jump=document.getElementById('jump');
const showJump=()=>{if(jump?.style && !chat?.visible()) jump.style.display=term.buffer.active.viewportY<term.buffer.active.baseY?'block':'none';};
term.onScroll?.(showJump);
term.onRender?.(showJump);
jump?.addEventListener?.('click',e=>{e.stopPropagation();term.scrollToBottom();});
new ResizeObserver(refit).observe(host);
term.onData(data=>post(data));
term.attachCustomKeyEventHandler(e=>{
  if(e.ctrlKey && e.shiftKey && e.code==='KeyC' && term.hasSelection()){
    if(e.type==='keydown') document.execCommand('copy');
    return false;
  }
  return true;
});
window.chrome.webview.addEventListener('message',({data})=>{
  if(data==='start'){refit();size();term.focus();return;}
  if(typeof data==='object'){
    if(Array.isArray(data.chat)){chat?.receive(data.chat);return;}
    if(typeof data.picture==='string'){chat?.picture(data.picture,data.data);return;}
    if(data.ended){chat?.end();return;}
    if(data.theme && typeof data.theme==='object'){
      for(const [name,color] of Object.entries(data.theme)) if(/^[0-9a-f]{6}$/.test(name) && /^#[0-9a-f]{6}$/.test(color)) document.documentElement.style.setProperty('--c'+name,color);
      // The official interface draws its colors for a dark screen, so the terminal itself stays dark in a light theme.
      term.options.theme=data.light===true?{background:'#181a19',foreground:'#e4eaf3',cursor:'#99beff'}:{background:data.theme['181a19'],foreground:data.theme.e4eaf3,cursor:data.theme['99beff']};
      if(data.light===true) document.documentElement.style.setProperty('--term','#181a19'); else document.documentElement.style.removeProperty('--term');
      const style=document.documentElement.style,font=(name,value)=>value && /^[^"\\;{}<>]{1,80}$/.test(value)?style.setProperty(name,'"'+value+'"'):style.removeProperty(name);
      font('--ui',data.ui);font('--code',data.code);
      const scale=data.scale>=.5 && data.scale<=2?data.scale:1;
      style.setProperty('--zoom',scale);
      term.options.fontFamily=(style.getPropertyValue('--code')?style.getPropertyValue('--code')+', ':'')+'Consolas, "Microsoft YaHei UI", monospace';
      term.options.fontSize=Math.round(16*scale);
      refit();
      return;
    }
    if(typeof data.asking==='boolean'){
      chat?.asking(data.asking);
      if(data.asking) setTimeout(()=>{if(chat && !chat.explained()) chat.asking(true,lastWords());},1200);
      return;
    }
    if(typeof data.loading==='string'){chat?.loading(data.loading);return;}
    if(data.swap){chat?.swap();return;}
    if(data.focus){chat?.terminal();term.focus();return;}
    if(typeof data.project==='boolean'){inProject=data.project;return;}
    if(data.watch){watchPrompt();return;}
    if(typeof data.trust==='string'){trustFolder=data.trust;return;}
    if(typeof data.send==='string'){
      submit(data.send);
      return;
    }
    if(typeof data.command==='string'){
      const ready=promptReady() && !readState()?.working;
      if(ready) submit(data.command);
      if(ready && data.command==='/context') chat?.terminal();
      post({changed:ready});
      return;
    }
    if(typeof data.mode==='string'){changeMode(data.mode);return;}
    if(typeof data.choose==='number'){choose(data.choose,data.labels);return;}
    if(data.stop){if(readState()?.working) term.input('\x1b',true);return;}
    if(data.key==='details'){chat?.terminal();term.input('\x0f',true);return;}
    term.write(data.sample,()=>post({test:term.buffer.active.getLine(0)?.translateToString(true)===data.sample}));
    return;
  }
  term.write(Uint8Array.from(atob(data), c=>c.charCodeAt(0)),reportState);
});
document.addEventListener('click',()=>{if(!chat?.visible()) term.focus();});
window.addEventListener('focus',()=>{if(!chat?.visible()) term.focus();});
refit();
size();
