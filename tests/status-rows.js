'use strict';
// Which terminal rows are hidden because the toolbar already shows them. Pure text check without a browser.
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const source=fs.readFileSync(path.join(__dirname,'../maintenance/viewer/terminal.js'),'utf8');
const body=source.match(/function statusRows\(rows\)\{[\s\S]*?\n\}/)[0];
const statusRows=new Function(body+';return statusRows;')();
const prompt=['answer','────','❯ ','────'];
assert.deepEqual(statusRows([...prompt,'  ◈ 5h 14% 3h47m  7d 3% 1d14h  ctx 28% 112k/1000k  $10.08','  ◈ cpu 3%  mem 26%  disk 17%','  ⏵⏵ bypass permissions on','','']),[4,5]);
assert.deepEqual(statusRows([...prompt,'  ◈ 5h -  7d -  ctx -  $-','  ◈ cpu -  mem 1%  disk 1%']),[4,5]);
assert.deepEqual(statusRows([...prompt,'  ? for shortcuts']),[]);
// The same text inside a conversation, or quoted in a sentence, stays visible.
assert.deepEqual(statusRows(['◈ 5h 14% 3h47m','a','b',...prompt,'  mode']),[]);
assert.deepEqual(statusRows([...prompt.slice(0,1),'the row "◈ 5h 14%" is ours',...prompt.slice(1)]),[]);
console.log('status rows passed');
