'use strict';
// Clickable choices and the hidden input row, checked on synthetic screens.
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const source=fs.readFileSync(path.join(__dirname,'../maintenance/viewer/terminal.js'),'utf8');
const take=name=>source.match(new RegExp('function '+name+'\\([^\\n]*\\{[\\s\\S]*?\\n\\}'))[0];
let screen=[],sent=[],posted=[],timers=[];
const term={input:x=>{sent.push(x);term.react?.(x);},focus(){sent.push('focus');}};
const api=new Function('screenRows','term','post','setTimeout',take('isGray')+take('promptBox')+take('promptRows')+take('readDialog')+take('choose')+';return {promptRows,promptBox,readDialog,choose};')
  (()=>screen,term,x=>posted.push(x),f=>timers.push(f));
const rule='────────────────';
const menu=at=>[rule,' Bash command','','   npm test','',' Do you want to proceed?',...['Yes','Yes, and don\'t ask again','No, and tell Claude what to do'].map((x,i)=>(i===at?' ❯ ':'   ')+(i+1)+'. '+x),'',' Esc to cancel'];
screen=menu(0);
const found=api.readDialog();
assert.deepEqual(found.options,['Yes','Yes, and don\'t ask again','No, and tell Claude what to do']);
assert.equal(found.selected,0);
assert.ok(found.question.endsWith('Do you want to proceed?') && found.question.includes('npm test'));
const run=()=>{for(let i=0;i<200&&timers.length;i++) timers.shift()();timers=[];};
const labels=found.options.join('\n');
// Slow screens: the cursor moves only on every third check, and no key may be sent twice for one step.
let at=0,pending=[];
term.react=x=>{if(x==='\x1b[B') pending.push(3);};
const slow=()=>{for(let i=0;i<200&&timers.length;i++){if(pending.length&&--pending[0]===0){pending.shift();screen=menu(++at);}timers.shift()();}};
api.choose(2,labels);slow();
assert.deepEqual(sent,['\x1b[B','\x1b[B','\r','focus']);
assert.deepEqual(posted,[{chosen:true}]);
// A changed screen is never confirmed.
term.react=null;sent=[];posted=[];screen=menu(0).map(r=>r.replace('Yes, and','Always, and'));
api.choose(1,labels);run();
assert.deepEqual(sent,[]);assert.deepEqual(posted,[{chosen:false}]);
// A cursor that does not move gives up without pressing Enter.
sent=[];posted=[];screen=menu(0);api.choose(1,labels);run();
assert.deepEqual(sent,['\x1b[B']);assert.deepEqual(posted,[{chosen:false}]);
// Lists in the conversation are not choices.
screen=['1. 第一','2. 第二',rule,'❯ ',rule];assert.equal(api.readDialog(),null);
screen=['❯ 1. 我的消息','  2. 第二点','● 回答',rule,'❯ ',rule];assert.equal(api.readDialog(),null);
screen=['1. 第一','2. 第二'];assert.equal(api.readDialog(),null);
assert.deepEqual(api.promptRows(['answer','✢ Working… (3s)',rule,'❯ ',rule,'  ◈ cpu 3%','  ⏵⏵ bypass permissions on (shift+tab to cycle)','']),[2,3,4,6]);
assert.deepEqual(api.promptRows(['answer',rule,'❯ typed',rule]),[]);
assert.deepEqual(api.promptRows(['answer','❯ ','text']),[]);
// The input box is recognised next to conversation text that looks like a dialog.
screen=['请按 Enter to confirm','❯ 1. 我的消息',rule,'❯ ',rule,'  ? for shortcuts'];
assert.equal(api.promptBox().empty,true);assert.equal(api.readDialog(),null);
assert.equal(api.promptBox(menu(0)),null);
assert.equal(api.promptBox([rule,'❯ 1. Yes','  2. No',rule,'Enter to confirm · Esc to cancel']),null);
// Gray text is a suggestion; the same words in the normal color were typed.
const colored=(text,dim)=>{
  screen=[rule,'❯ '+text,rule];
  term.buffer={active:{baseY:0,getLine:y=>({length:screen[y].length,getCell:x=>({getChars:()=>screen[y][x],isDim:()=>dim&&x>2,isInverse:()=>x===2})})}};
  return api.promptBox();
};
assert.deepEqual([colored('run the tests',true).gray,colored('run the tests',true).empty],[true,true]);
assert.deepEqual([colored('run the tests',false).gray,colored('run the tests',false).empty],[false,false]);
assert.deepEqual(api.promptRows([rule,'❯ typed',rule]),[]);
console.log('dialog and input row passed');
