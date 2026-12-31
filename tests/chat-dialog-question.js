'use strict';
// The official question dialog: options with descriptions, and the free-text row.
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const source=fs.readFileSync(path.join(__dirname,'../maintenance/viewer/terminal.js'),'utf8');
const take=name=>source.match(new RegExp('function '+name+'\\([^\\n]*\\{[\\s\\S]*?\\n\\}'))[0];
const {readDialog,readProgress}=new Function('screenRows','term',take('isGray')+take('promptBox')+take('readDialog')+take('readProgress')+';return {readDialog,readProgress};')(()=>[],{});
const rule='────────────────';
const found=readDialog(['● 我先确认一下',rule,' ☐ 布局','','用哪种布局？','','❯ 1. 居中','     内容居中显示','  2. 靠左','     占满宽度','  3. Type something.',rule,'  4. Chat about this','','Enter to select · ↑/↓ to navigate · Esc to cancel']);
assert.deepEqual(found.options,['居中','靠左','Type something.','Chat about this']);
assert.equal(found.selected,0);assert.ok(found.question.includes('用哪种布局？'));
assert.deepEqual(readProgress(['* Sublimating… (3m 18s · ↓ 8.9k tokens · thinking)']),{tokens:'8.9k',thinking:true});
assert.deepEqual(readProgress(['普通文字 (3m)']),{tokens:null,thinking:false});
console.log('question dialog passed');
