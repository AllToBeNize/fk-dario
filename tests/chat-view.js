'use strict';
// Markdown, changed lines and turn folding of the conversation view, on synthetic text.
const assert=require('node:assert/strict');
const fs=require('node:fs');
const path=require('node:path');
const source=fs.readFileSync(path.join(__dirname,'../maintenance/viewer/chat.js'),'utf8');
const {inlineTokens,blockTokens,changedLines,toolInfo,userText,splitTurn,duration}=new Function(source+';return {inlineTokens,blockTokens,changedLines,toolInfo,userText,splitTurn,duration};')();
assert.deepEqual(inlineTokens('当前**没有冲突，**见 `a*b*` 和 [说明](D:/x/a(1).md) snake_case_name 2*3*4'),[
  {t:'text',v:'当前'},{t:'strong',c:[{t:'text',v:'没有冲突，'}]},{t:'text',v:'见 '},{t:'code',v:'a*b*'},{t:'text',v:' 和 '},
  {t:'link',href:'D:/x/a(1).md',c:[{t:'text',v:'说明'}]},{t:'text',v:' snake_case_name 2*3*4'}]);
assert.deepEqual(inlineTokens('<img src=x onerror=1> ** ``'),[{t:'text',v:'<img src=x onerror=1> ** ``'}]);
const blocks=blockTokens('# 标题\n正文\n第二行\n\n- 一\n  - 内层\n- 二\n\n  续段\n\n1. 甲\n2. 乙\n\n```js\n- 不是列表\n\nx\n```\n| a | b |\n|---|---|\n| 1 | `x\\|y` |\n\n> 引用\n> - 点\n\n---\n尾');
assert.deepEqual(blocks.map(x=>x.b),['head','text','list','list','code','table','quote','rule','text']);
assert.equal(blocks[1].v,'正文\n第二行');
assert.deepEqual(blocks[2].items.map(x=>x.map(y=>y.b)),[['text','list'],['text','text']]);
assert.equal(blocks[3].items.length,2);assert.equal(blocks[4].v,'- 不是列表\n\nx');
assert.deepEqual(blocks[5].rows,[['1','`x|y`']]);
assert.equal(blockTokens('```\n未结束')[0].v,'未结束');
for(const odd of ['-','1.','|','>','```','- \n\n','* * *','  - a\n- b','\n\n']) blockTokens(odd);
assert.deepEqual(changedLines('a\nb\nc','a\nx\ny\nc'),{removed:['b'],added:['x','y']});
assert.deepEqual(changedLines('','a\nb'),{removed:[],added:['a','b']});
assert.deepEqual(changedLines('a\na','a'),{removed:['a'],added:[]});
const edit=toolInfo({name:'mcp__justcode__edit_text',input:{path:'D:/a.cs',old_text:'1',new_text:'2'}});
assert.equal(edit.label,'编辑');assert.equal(edit.change.added.length,1);
assert.equal(toolInfo({name:'mcp__justcode__edit_text',input:{old_text:'1'}}).change,null);
assert.equal(toolInfo({name:'Other',input:null}).label,'Other');
assert.equal(userText('项目目录：D:\\demo（未指定目录的命令默认在此运行；开始前先用 read_text 读取项目自带的 D:\\demo\\CLAUDE.md 并遵守）\n\n你好').text,'你好');
assert.deepEqual(userText('项目目录：D:\\demo\n\n看图\n\n[附加图片 img-0123456789abcdef，请用 justcode 的 view_image 工具逐张查看]'),{text:'看图',images:['img-0123456789abcdef']});
const items=[{k:'text'},{k:'tool'},{k:'text'}];
assert.equal(splitTurn(items,true).folded.length,2);assert.equal(splitTurn(items,false).folded.length,0);assert.equal(splitTurn(items.slice(0,2),true).folded.length,0);
assert.equal(duration(684000),'11 分 24 秒');
console.log('conversation view passed');
