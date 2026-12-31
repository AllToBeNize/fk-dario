'use strict';
// Runs the real terminal page script against a fake terminal. Synthetic text only.
const {readFileSync}=require('node:fs');
const path=require('node:path');
const vm=require('node:vm');
const assert=require('node:assert/strict');

const posted=[];
let provider,rows=[],onMessage,options,timer;
const wide=c=>/[\u2e80-\uffef]/.test(c);
const cellsOf=text=>[...text].flatMap(c=>wide(c)
  ?[{getWidth:()=>2,getChars:()=>c},{getWidth:()=>0,getChars:()=>''}]:[{getWidth:()=>1,getChars:()=>c}]);
const line=row=>{const text=row.text??row,cells=cellsOf(text);
  return {isWrapped:!!row.wrapped,length:cells.length,getCell:x=>cells[x],translateToString:()=>text.trimEnd()};};
class Terminal{
  constructor(o){options=o;this.cols=80;this.rows=24;
    this.buffer={active:{baseY:0,getLine:y=>rows[y]===undefined?undefined:line(rows[y])}};}
  loadAddon(){} open(){} onResize(){} onData(){} attachCustomKeyEventHandler(){} focus(){} write(){} paste(){} input(){}
  registerLinkProvider(p){provider=p;}
}
const context=vm.createContext({Terminal,FitAddon:{FitAddon:class{fit(){}}},ResizeObserver:class{observe(){}},
  document:{getElementById:()=>({}),addEventListener(){}},
  window:{addEventListener(){},chrome:{webview:{postMessage:d=>posted.push(d),addEventListener:(_,f)=>{onMessage=f;}}}},
  setInterval:f=>{timer=f;return 1;},clearInterval:()=>{timer=null;},setTimeout,atob,Uint8Array});
vm.runInContext(readFileSync(path.join(__dirname,'../maintenance/viewer/terminal.js'),'utf8'),context);
const plain=value=>JSON.parse(JSON.stringify(value));
const links=(...text)=>{rows=text;let out;provider.provideLinks(1,x=>{out=x??[];});return out;};
const targets=(...text)=>Array.from(links(...text),x=>x.text);

assert.deepEqual(targets('见 D:\\demo\\a.cs:12，以及 `C:/Program Files/x y.txt`。'),['D:\\demo\\a.cs:12','C:/Program Files/x y.txt']);
assert.deepEqual(targets('打开 http://localhost:5173/a?b=1 看看。'),['http://localhost:5173/a?b=1']);
assert.deepEqual(targets('(https://example.test/x).'),['https://example.test/x']);
assert.deepEqual(targets('file:///D:/demo/a.html'),['file:///D:/demo/a.html']);
assert.deepEqual(targets('/etc/passwd 和 \\\\server\\share\\a.txt'),[]);
assert.deepEqual(targets('src/app/main.cs:7'),[]);
onMessage({data:{project:true}});
assert.deepEqual(targets('改了 src/app/main.cs:7 和 1/2'),['src/app/main.cs:7']);
assert.deepEqual(targets('D:/demo/src/a.cs'),['D:/demo/src/a.cs']);
const [cn]=links('中文 D:/演示/a.cs');
assert.deepEqual(plain(cn.range),{start:{x:6,y:1},end:{x:17,y:1}});
const [wrapped]=links('D:/demo/lo',{text:'ng.cs',wrapped:true});
assert.deepEqual(plain([wrapped.text,wrapped.range]),['D:/demo/long.cs',{start:{x:1,y:1},end:{x:5,y:2}}]);
wrapped.activate();
assert.deepEqual(plain(posted.at(-1)),{open:'D:/demo/long.cs',labelled:false});
options.linkHandler.activate(null,'https://example.test/');
assert.equal(posted.at(-1).labelled,true);

const rule='─'.repeat(40);
const ready=(...text)=>{rows=text;posted.length=0;onMessage({data:{watch:true}});
  for(let i=0;i<100&&timer;i++)timer();return posted.at(-1).ready;};
assert.equal(ready('Claude Code',rule,'❯ ',rule,'  bypass permissions on (shift+tab to cycle)'),true);
assert.equal(ready('❯ 旧消息','● 回答',rule,'❯\u00a0',rule),true);
assert.equal(ready('Do you trust this folder?','❯ 1. Yes, proceed','  2. No, exit','Enter to confirm · Esc to cancel'),false);
assert.equal(ready('WARNING: Bypass Permissions mode','❯ 1. No, exit','  2. Yes, I accept'),false);
assert.equal(ready('Select login method:','❯ ','Paste code here if prompted >'),false);
assert.equal(ready('Loading…'),false);
assert.equal(ready(rule,'❯ 已经有草稿',rule),false);
const state=(...text)=>{rows=text;return plain(vm.runInContext('readState()',context));};
const footer='  ⏵⏵ bypass permissions on (shift+tab to cycle)';
assert.deepEqual(state('● 完成',rule,'❯ ',rule,footer),{working:false,mode:'bypass'});
assert.deepEqual(state('● 完成',rule,'❯ ',rule,footer+' · esc to interrupt'),{working:true,mode:'bypass'});
assert.equal(state('✻ Brewing… (1m 38s · ↓ 9.4k tokens)',rule,'❯ ',rule).working,true);
assert.deepEqual(state(rule,'❯ ',rule,'  ⏸ plan mode on (shift+tab to cycle)'),{working:false,mode:'plan'});
assert.deepEqual(state(rule,'❯ ',rule,'  ? for shortcuts'),{working:false,mode:'default'});
assert.equal(state('Do you want to proceed?','❯ 1. Yes','  2. Yes, allow all (shift+tab)'),null);

const command=(...text)=>{rows=text;posted.length=0;onMessage({data:{command:'/model opus'}});return posted.at(-1).changed;};
assert.equal(command(rule,'❯ ',rule),true);
assert.equal(command(rule,'❯ ',rule,'  esc to interrupt'),false);
assert.equal(command('❯ 1. Yes','  2. No'),false);
rows=['❯ 1. Yes','  2. Yes, allow all (shift+tab)'];posted.length=0;
onMessage({data:{mode:'plan'}});
assert.deepEqual(plain(posted),[{changed:false}]);

rows=[rule,'❯ ',rule,'  ◈ 5h 23.4% 2h13m  7d 41% 3d4h  ctx 35% 71k/200k  $1.20','  ◈ cpu 7%  mem 40%  disk -',footer];
assert.deepEqual(plain(vm.runInContext('readUsage()',context)),{five:23.4,fiveLeft:'2h13m',week:41,weekLeft:'3d4h',
  context:35,tokens:'71k/200k',cost:1.2,cpu:7,memory:40,disk:null,model:null,effort:null});
rows[4]='  ◈ cpu 7%  mem 40%  disk 9%  effort high  model Opus 5.6 (1M context)';
{const now=plain(vm.runInContext('readUsage()',context));assert.deepEqual([now.disk,now.effort,now.model],[9,'high','Opus 5.6 (1M context)']);}
assert.deepEqual(state(...rows),{working:false,mode:'bypass'});
const trust=(...text)=>{rows=text;return vm.runInContext('trustKey()',context);};
const page=(folder,no,yes)=>['Trust this folder?',folder,'This is your home folder, so Yes lasts for this session only.',
  'Files here can run code without asking.',no+' No, exit',yes+' Yes, I trust this folder','enter to confirm · esc to cancel'];
assert.equal(trust(...page('/home/me',' ','❯')),null);
onMessage({data:{trust:'/home/me'}});
assert.equal(trust(...page('/home/me',' ','❯')),'enter');
assert.equal(trust(...page('/home/me','❯',' ')),'down');
assert.equal(trust(...page('/home/me/project',' ','❯')),null);
assert.equal(trust(...page('/home/me',' ','❯').filter(r=>!r.startsWith('This is'))),null);
assert.equal(trust('WARNING: Bypass Permissions mode','❯ Yes, I accept','enter to confirm'),null);
assert.equal(trust(rule,'❯ ',rule),null);
rows=['文字里提到 5h 99%',rule,'❯ ',rule,footer];
assert.equal(vm.runInContext('readUsage()',context),null);
console.log('terminal links and prompt checks passed');
