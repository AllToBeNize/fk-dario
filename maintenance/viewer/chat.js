'use strict';
// Conversation view in front of the official terminal. Everything is built as DOM nodes; no text is ever parsed as HTML.
function inlineTokens(text){
  const out=[];
  const plain=v=>{const last=out[out.length-1];if(!v) return;if(last?.t==='text') last.v+=v;else out.push({t:'text',v});};
  const rule=/(`+)([\s\S]*?[^`])\1(?!`)|\\([!-\/:-@\[-`{-~])|!?\[((?:[^\[\]\\]|\\.)*)\]\(\s*<?([^\s()<>]*(?:\([^\s()]*\)[^\s()<>]*)*)>?(?:\s+"[^"]*")?\s*\)|\*\*(?=\S)([\s\S]*?\S)\*\*|~~(?=\S)([\s\S]*?\S)~~|(?<![\w*])\*(?=[^\s*])([^*]*?[^\s*]|)\*(?![\w*])|(?<![\w_])_(?=[^\s_])([^_]*?[^\s_]|)_(?![\w_])/g;
  let at=0;
  for(const m of text.matchAll(rule)){
    plain(text.slice(at,m.index));at=m.index+m[0].length;
    if(m[1]) out.push({t:'code',v:m[2].replace(/^ (.*\S.*) $/s,'$1')});
    else if(m[3]) plain(m[3]);
    else if(m[5]!==undefined) out.push({t:'link',href:m[5],c:inlineTokens(m[4]||m[5])});
    else if(m[6]) out.push({t:'strong',c:inlineTokens(m[6])});
    else if(m[7]) out.push({t:'del',c:inlineTokens(m[7])});
    else if(m[8]||m[9]) out.push({t:'em',c:inlineTokens(m[8]||m[9])});
    else plain(m[0]);
  }
  plain(text.slice(at));
  return out;
}
const LIST=/^(\s*)([-*+]|\d{1,9}[.)])(?:\s+(.*)|)$/;
const FENCE=/^ {0,3}(`{3,}|~{3,})\s*([^`]*)$/;
const HEAD=/^ {0,3}(#{1,6})\s+(.*?)(?:\s+#+)?\s*$/;
const RULE=/^ {0,3}([-*_])(?:\s*\1){2,}\s*$/;
const TABLE=/^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$/;
const startsBlock=l=>FENCE.test(l)||HEAD.test(l)||RULE.test(l)||/^ {0,3}>/.test(l)||/^\s*([-*+]|1[.)])\s+\S/.test(l);
const cells=l=>l.trim().replace(/^\||\|$/g,'').split(/(?<!\\)\|/).map(x=>x.trim().replace(/\\\|/g,'|'));
function blockTokens(source){
  const lines=Array.isArray(source)?source:source.replace(/\r\n?/g,'\n').replace(/\t/g,'    ').split('\n'),out=[];
  const indent=l=>l.match(/^ */)[0].length;
  for(let i=0;i<lines.length;){
    const l=lines[i];let m;
    if(!l.trim()){i++;continue;}
    if(m=l.match(FENCE)){
      const mark=m[1],pad=indent(l),body=[];i++;
      while(i<lines.length && !(lines[i].trim().startsWith(mark) && /^[`~]+$/.test(lines[i].trim()))) {body.push(lines[i].slice(Math.min(pad,indent(lines[i]))));i++;}
      i++;out.push({b:'code',lang:m[2].trim().split(/\s/)[0],v:body.join('\n')});continue;
    }
    if(m=l.match(HEAD)){out.push({b:'head',level:m[1].length,v:m[2]});i++;continue;}
    if(RULE.test(l)){out.push({b:'rule'});i++;continue;}
    if(/^ {0,3}>/.test(l)){
      const body=[];
      while(i<lines.length && /^ {0,3}>/.test(lines[i])) body.push(lines[i++].replace(/^ {0,3}> ?/,''));
      out.push({b:'quote',c:blockTokens(body)});continue;
    }
    if(l.includes('|') && lines[i+1]?.includes('-') && TABLE.test(lines[i+1]) && cells(l).length===cells(lines[i+1]).length){
      const head=cells(l),rows=[];i+=2;
      while(i<lines.length && lines[i].includes('|') && lines[i].trim()) rows.push(cells(lines[i++]));
      out.push({b:'table',head,rows});continue;
    }
    if(m=l.match(LIST)){
      const base=m[1].length,ordered=/\d/.test(m[2]),items=[];let width=0;
      while(i<lines.length){
        const row=lines[i],n=row.match(LIST);
        if(n && n[1].length<base+2 && !RULE.test(row)){
          if(/\d/.test(n[2])!==ordered) break;
          width=n[1].length+n[2].length+1;items.push([n[3]??'']);i++;continue;
        }
        if(!row.trim()){
          const next=lines.slice(i).find(x=>x.trim());
          if(next===undefined) {i=lines.length;break;}
          const same=next.match(LIST);
          if(indent(next)>=base+2 || same && same[1].length>=base && /\d/.test(same[2])===ordered) {items.at(-1).push('');i++;continue;}
          break;
        }
        if(indent(row)>=base+2){items.at(-1).push(row.slice(Math.min(width,indent(row))));i++;continue;}
        if(!lines[i-1].trim() || startsBlock(row)) break;
        items.at(-1).push(row.trim());i++;
      }
      out.push({b:'list',ordered,start:parseInt(m[2])||1,items:items.map(blockTokens)});continue;
    }
    const body=[l];i++;
    while(i<lines.length && lines[i].trim() && !startsBlock(lines[i])) body.push(lines[i++]);
    out.push({b:'text',v:body.map(x=>x.trim()).join('\n')});
  }
  return out;
}
// Changed middle of one replacement, without unchanged first and last lines.
function changedLines(before,after){
  const a=before?before.split('\n'):[],b=after?after.split('\n'):[];
  let start=0,end=0;
  while(start<a.length && start<b.length && a[start]===b[start]) start++;
  while(end<a.length-start && end<b.length-start && a[a.length-1-end]===b[b.length-1-end]) end++;
  return {removed:a.slice(start,a.length-end),added:b.slice(start,b.length-end)};
}
const TOOLS={read_text:'读取',Read:'读取',glob:'查找文件',Glob:'查找文件',grep:'搜索',Grep:'搜索',edit_text:'编辑',Edit:'编辑',create_text:'新建',Write:'新建',
  run_command:'运行',Bash:'运行',view_image:'查看图片',read_rule:'查看 rule',edit_rule:'修改 rule',request_text:'请求选择文件',WebSearch:'搜索网页',WebFetch:'打开网页',Task:'子任务',Agent:'子任务',ToolSearch:'加载工具',AskUserQuestion:'提问'};
function toolInfo(item){
  const name=item.name.replace(/^mcp__.+?__/,''),input=item.input&&typeof item.input==='object'?item.input:{};
  const path=input.path??input.file_path,value=input.command??input.pattern??path??input.query??input.url??input.description??input.new_text??input.project??
    (Array.isArray(input.questions)?input.questions.map(q=>q?.question).join(' / '):'');
  const change=typeof path!=='string'?null:name==='edit_text'||name==='Edit'?changedLines(input.old_text??input.old_string,input.new_text??input.new_string):
    name==='create_text'||name==='Write'?changedLines('',input.text??input.content):null;
  return {label:TOOLS[name]??name,detail:String(value).trim().split('\n')[0].slice(0,300),path:typeof path==='string'?path:null,command:input.command,change};
}
function duration(ms){
  const s=Math.max(0,Math.round(ms/1000));
  return s<60?s+' 秒':s<3600?Math.floor(s/60)+' 分 '+s%60+' 秒':Math.floor(s/3600)+' 小时 '+Math.floor(s%3600/60)+' 分';
}
// Text the user typed, without the lines JustCode adds for the project folder and attached images.
function userText(text){
  const images=text.match(/\s*\[附加图片 ([^，\]]+)，请用 justcode 的 view_image 工具逐张查看\]\s*$/);
  return {text:(images?text.slice(0,images.index):text).replace(/^项目目录：[^\n]*\n\n/,'').trim(),images:images?images[1].split('、').filter(x=>/^img-[0-9a-f]{16}$/.test(x)):[]};
}
// One short line for neighbouring actions, such as "搜索了 1 次，运行了 2 条命令".
const DONE={'运行':n=>`运行了 ${n} 条命令`,'读取':n=>`读取了 ${n} 个文件`,'编辑':n=>`编辑了 ${n} 个文件`,'新建':n=>`新建了 ${n} 个文件`,
  '搜索':n=>`搜索了 ${n} 次`,'查找文件':n=>`查找了 ${n} 次文件`,'查看图片':n=>`查看了 ${n} 张图片`,'搜索网页':n=>`搜索了 ${n} 次网页`,'打开网页':n=>`打开了 ${n} 个网页`};
function describeActions(items){
  const groups=new Map();
  for(const x of items){
    const info=toolInfo(x),seen=groups.get(info.label)??new Set();
    seen.add(info.path && info.label!=='搜索' && info.label!=='查找文件'?info.path.replaceAll('\\','/').toLowerCase():x.tool);
    groups.set(info.label,seen);
  }
  return [...groups].map(([label,seen])=>DONE[label]?.(seen.size)??`${label} ${seen.size} 次`).join('，');
}
// The chosen answer inside the official result text: "question"="answer", "question"="answer".
function readAnswer(text,question){
  const key='"'+question+'"="',at=text.indexOf(key);
  if(at<0) return '';
  const rest=text.slice(at+key.length),end=rest.search(/"(?:, "|\. You can|\.?\s*$| user notes:| selected )/);
  return (end<0?rest:rest.slice(0,end)).trim();
}
// Quoted "> " lines of a sent message, apart from the user's own words.
function quoteParts(text){
  const out=[];
  for(const line of text.split('\n')){
    const quote=/^>( |$)/.test(line),last=out.at(-1);
    if(last?.quote===quote) last.text+='\n'+(quote?line.slice(2):line);
    else out.push({quote,text:quote?line.slice(2):line});
  }
  return out.map(x=>({...x,text:x.text.trim()})).filter(x=>x.text);
}
// Finished work folds under one line; the answer after the last tool stays visible.
function splitTurn(items,done){
  const last=items.findLastIndex(x=>x.k==='tool');
  const answer=done && last>=0 && items.slice(last+1).some(x=>x.k==='text')?last+1:0;
  return {folded:items.slice(0,answer),shown:items.slice(answer)};
}
function createChat({post,findLinks,openLink,showTerminal,sendNow}){
  const root=document.getElementById('chat'),column=document.getElementById('column'),jump=document.getElementById('jump');
  if(!root?.appendChild || !column?.appendChild) return null;
  let told='',borrowed=false,asking=false,said='',writing='',asked=false,opening='',started=false,progress={},closed=new Set(),turns=[],results=new Map(),owner=new Map(),open=new Set(),pictures=new Map(),pending=[];
  let live=false,mode='auto',unknown=0,isUnknown=false,working=false,since=0,ended=false,scheduled=0,idle=0,stick=true;
  const el=(tag,cls,...kids)=>{const e=document.createElement(tag);if(cls) e.className=cls;e.append(...kids.filter(x=>x!=null));return e;};
  const button=(cls,label,run,...kids)=>{const e=el('button',cls,...kids);e.type='button';if(label) e.title=label;e.setAttribute('aria-label',label||e.textContent);e.onclick=x=>{x.stopPropagation();run(e);};return e;};
  const copy=(text,e)=>{
    const box=el('textarea');box.value=text;box.style.position='fixed';box.style.opacity='0';document.body.append(box);box.select();
    const ok=document.execCommand('copy');box.remove();
    const old=e.textContent;e.textContent=ok?'已复制':'复制失败';setTimeout(()=>e.textContent=old,1200);
  };
  const link=(target,labelled,...kids)=>{const e=el('a','',...kids);e.href='#';e.title=target;e.onclick=x=>{x.preventDefault();openLink(target,labelled);};return e;};
  const linkify=text=>{
    const out=[];let at=0;
    for(const x of findLinks(text).sort((a,b)=>a.start-b.start)){out.push(text.slice(at,x.start),link(x.target,false,x.target));at=x.start+x.target.length;}
    return [...out,text.slice(at)].filter(Boolean);
  };
  const inline=text=>inlineTokens(text).flatMap(function build(x){
    if(x.t==='text') return linkify(x.v);
    if(x.t==='code') return [el('code','',...linkify(x.v))];
    const kids=x.t==='link'?x.c.flatMap(y=>y.t==='text'||y.t==='code'?[y.t==='code'?el('code','',y.v):y.v]:build(y)):x.c.flatMap(build);
    return [x.t==='link'?link(x.href,true,...kids):el(x.t,'',...kids)];
  });
  const block=x=>{
    if(x.b==='code'){
      const e=button('copy','复制代码',b=>copy(x.v,b),'复制');
      return el('div','code',el('div','lang',el('span','',x.lang||'文本'),e),el('pre','',el('code','',x.v)));
    }
    if(x.b==='head') return el('h'+Math.min(6,x.level+1),'',...inline(x.v));
    if(x.b==='rule') return el('hr');
    if(x.b==='quote') return el('blockquote','',...x.c.map(block));
    if(x.b==='table') return el('div','table',el('table','',el('thead','',el('tr','',...x.head.map(c=>el('th','',...inline(c))))),
      el('tbody','',...x.rows.map(r=>el('tr','',...x.head.map((_,i)=>el('td','',...inline(r[i]??''))))))));
    if(x.b==='list'){
      const e=el(x.ordered?'ol':'ul','',...x.items.map(c=>{
        const task=c[0]?.b==='text'&&c[0].v.match(/^\[([ xX])\]\s+/);
        if(task) c=[{...c[0],v:(task[1]===' '?'☐ ':'☑ ')+c[0].v.slice(task[0].length)},...c.slice(1)];
        return el('li','',...c.map(block));
      }));
      if(x.ordered) e.start=x.start;
      return e;
    }
    return el('p','',...inline(x.v));
  };
  const fold=(key,cls,head,body,shownFirst=false)=>{
    const isOpen=()=>shownFirst?!closed.has(key):open.has(key);
    const box=el('div',cls),top=button('fold','',()=>{const set=shownFirst?closed:open;set.has(key)?set.delete(key):set.add(key);show();},...head,el('span','arrow','›'));
    let inner=null;
    const show=()=>{
      const on=isOpen();top.setAttribute('aria-expanded',on);
      if(on && !inner){inner=body();box.append(inner);}
      else if(!on && inner){inner.remove();inner=null;}
    };
    box.append(top);show();
    return box;
  };
  const diff=change=>el('pre','diff',...change.removed.slice(0,400).map(x=>el('div','minus','- '+x)),...change.added.slice(0,400).map(x=>el('div','plus','+ '+x)));
  const failed=item=>{const r=results.get(item.tool);return !!r && (r.error || /^(Declined|Unavailable)\b/.test(r.t));};
  const step=item=>{
    const info=toolInfo(item),result=results.get(item.tool);
    const head=[el('span','verb',info.label),el('span','what',info.detail)];
    if(info.change && result && !failed(item)) head.push(el('span','plus','+'+info.change.added.length),el('span','minus','-'+info.change.removed.length));
    const took=result?Date.parse(result.at)-Date.parse(item.at):NaN;
    if(took>=1000) head.push(el('span','took',duration(took)));
    if(failed(item)) head.push(el('span','bad','失败'));else if(!result && working) head.push(el('span','busy','进行中'));
    return fold(item.tool,'step',head,()=>stepBody(item));
  };
  const stepBody=item=>{
    const info=toolInfo(item),result=results.get(item.tool);
    return el('div','inside',info.path?el('div','',link(info.path,false,info.path)):null,
      info.change?diff(info.change):el('pre','',info.command??JSON.stringify(item.input,null,2)),result?.t && !info.change?el('pre','result',result.t):null);
  };
  const questions=item=>{
    const reply=results.get(item.tool);
    return el('div','questions',...item.input.questions.map(q=>{
      const answer=reply && readAnswer(reply.t,String(q?.question??''));
      return el('div','question',el('div','',String(q?.question??'')),reply?el('div',answer?'reply':'reply none',answer||'没有回答'):null);
    }));
  };
  const steps=(items,said='say')=>{
    const out=[];
    for(let i=0;i<items.length;i++){
      const x=items[i];
      if(x.k==='tool' && x.name==='AskUserQuestion' && Array.isArray(x.input?.questions)) out.push(questions(x));
      else if(x.k==='text') out.push(el('div','answer '+(x.error?'bad':said),...blockTokens(x.t).map(block)));
      else if(x.k==='note') out.push(el('div','note',x.t==='compact'?'较早的上下文已压缩':'已停止'));
      else{
        const group=[x];
        while(items[i+1]?.k==='tool' && items[i+1].name!=='AskUserQuestion') group.push(items[++i]);
        const bad=group.filter(failed).length,changes=group.filter(y=>results.has(y.tool) && !failed(y)).map(y=>toolInfo(y).change).filter(Boolean);
        const count=k=>changes.reduce((n,y)=>n+y[k].length,0);
        out.push(fold('g'+x.tool,'group',[el('span','verb',describeActions(group)),
          changes.length?el('span','plus','+'+count('added')):null,changes.length?el('span','minus','-'+count('removed')):null,
          bad?el('span','bad',bad+' 个失败'):null,working && group.some(y=>!results.has(y.tool))?el('span','busy','进行中'):null],
          ()=>group.length===1?stepBody(x):el('div','inside',...group.map(step))));
      }
    }
    return out;
  };
  const files=turn=>{
    const map=new Map();
    for(const x of turn.items) if(x.k==='tool' && results.has(x.tool) && !failed(x)){
      const info=toolInfo(x);
      if(!info.change) continue;
      const key=info.path.replaceAll('\\','/').toLowerCase(),f=map.get(key)??{path:info.path,removed:[],added:[]};
      f.removed.push(...info.change.removed);f.added.push(...info.change.added);map.set(key,f);
    }
    if(!map.size) return null;
    const all=[...map.values()],key=turn.key+':files',limit=open.has(key)||all.length<=4?all.length:3;
    const box=el('div','files',el('div','title',`已编辑 ${all.length} 个文件`));
    for(const f of all.slice(0,limit)){
      const parts=f.path.replaceAll('\\','/').split('/'),name=parts.pop();
      box.append(fold(turn.key+f.path,'file',[el('span','what',parts.slice(-2).join('/')+(parts.length?'/':''),el('b','',name)),el('span','plus','+'+f.added.length),el('span','minus','-'+f.removed.length)],
        ()=>el('div','inside',el('div','',link(f.path,false,'打开文件')),diff(f))));
    }
    if(limit<all.length) box.append(button('more','',()=>{open.add(key);draw(turn);},`再显示 ${all.length-limit} 个文件 ›`));
    return box;
  };
  const picture=id=>{
    const box=button('picture','点击查看大图',()=>post({enlarge:id,all:turns.flatMap(t=>t.user?userText(t.user.t).images:[])}),pictures.get(id)?'':'图片');
    if(pictures.get(id)){const img=el('img');img.src=pictures.get(id);img.alt='附加的图片';box.append(img);}
    else if(!pictures.has(id)){pictures.set(id,null);post({picture:id});}
    return box;
  };
  const bubble=(raw,cls)=>{
    const {text,images}=userText(raw);
    return el('div','user '+cls,images.length?el('div','pictures',...images.map(picture)):null,text?el('div','bubble',...quoteParts(text).map(x=>x.quote?el('div','quoted',...linkify(x.text)):el('div','',...linkify(x.text)))):null);
  };
  const summary=items=>{
    const count=new Map();
    for(const x of items) if(x.k==='tool'){const l=toolInfo(x).label;count.set(l,(count.get(l)??0)+1);}
    return [...count].slice(0,4).map(([l,n])=>`${l} ${n} 次`).join('，');
  };
  function draw(turn){
    const last=turn===turns.at(-1),done=!last||!working,{folded,shown}=splitTurn(turn.items,done);
    const kids=[turn.user?bubble(turn.user.t,''):null];
    if(folded.length){
      const from=Date.parse((turn.user??turn.items[0]).at),to=Date.parse(turn.items.at(-1).at);
      kids.push(fold(turn.key+':work','work',[el('span','',to>=from?'用时 '+duration(to-from):folded.length+' 个步骤'),el('span','',summary(folded))],()=>el('div','history',...steps(folded))));
    }
    // The conclusion after the work stands out; a plain reply without any work does not need it.
    if(folded.length) kids.push(el('div','final',...steps(shown,'')));
    else kids.push(...steps(shown,turn.items.some(x=>x.k==='tool')?'say':''));
    if(done){
      kids.push(files(turn));
      const answer=shown.filter(x=>x.k==='text').map(x=>x.t).join('\n\n'),at=new Date(turn.items.at(-1)?.at);
      if(answer) kids.push(el('div','foot',button('copy','复制回答',b=>copy(answer,b),'复制'),isNaN(at)?null:el('span','',at.toLocaleTimeString('zh-CN',{hour:'2-digit',minute:'2-digit'}))));
    }
    turn.el.replaceChildren(...kids.filter(Boolean));
    turn.dirty=false;
  }
  const words=el('span',''),status=el('div','status',el('span','spin'),words),waiting=el('div','waiting'),slot=el('div','slot');let slotted=false;
  function drawStatus(){
    const tool=working&&turns.at(-1)?.items.findLast(x=>x.k==='tool');
    const info=tool&&!results.has(tool.tool)?toolInfo(tool):null;
    words.textContent=opening?opening:asking?'等待你的回答':working?`${info?'正在'+info.label+' '+info.detail:progress.thinking?'正在思考':'正在处理'} · ${duration(Date.now()-since)}${progress.tokens?' · '+progress.tokens+' tokens':''}`:'';
    status.style.display=opening||asking||working?'':'none';
  }
  function render(){
    scheduled=0;
    for(const turn of turns) if(turn.dirty) draw(turn);
    waiting.replaceChildren(...pending.map(x=>bubble(x,'queued')));
    if(pending.length && working) waiting.append(el('div','now',el('span','','排队中'),button('','中断当前步骤，马上处理排队的消息',b=>{b.disabled=true;b.textContent='正在发出…';sendNow();},'立即发出')));
    // The transcript can be a moment behind the question; the official screen already shows the words before it.
    if(asking && said && !explained()) waiting.append(el('div','answer',...blockTokens(said).map(block)));
    // Words still being written appear before the transcript has them.
    // They stay in place while the rest is redrawn, so neither the words nor their pulsing dot start over.
    const show=!!(working && !asking && writing && !known(writing));
    if(show) written();
    if(show!==slotted){slotted=show;slot.replaceChildren(...(show?[draft]:[]));}
    drawStatus();
    if(stick) root.scrollTop=root.scrollHeight;
    place();
  }
  // The screen shows text without its markup, so only letters and digits are compared.
  const bare=x=>x.replace(/[^\p{L}\p{N}]/gu,'');
  const known=text=>{const start=bare(text).slice(0,60);return !start || turns.slice(-3).some(t=>t.items.some(x=>x.k==='text' && bare(x.t).includes(start)));};
  // One element for the words being written. It is only touched when they change.
  const draft=el('div','answer say writing');let drafted='';
  const written=()=>{if(drafted!==writing){drafted=writing;draft.replaceChildren(...blockTokens(writing).map(block));}return draft;};
  const explained=()=>!!turns.at(-1)?.items.some(x=>x.k==='text');
  const later=()=>{if(!scheduled) scheduled=setTimeout(render,40);};
  const visible=()=>(live||!!opening) && (mode==='chat' || mode==='auto' && (!isUnknown || asking));
  function place(){
    const on=visible();
    root.style.display=on?'':'none';
    const view=live?on?'chat':'terminal':'';
    if(view!==told){told=view;post({view});}
    if(on) jump.style.display=stick?'none':'block';
  }
  const touch=turn=>{if(turn) turn.dirty=true;};
  function turnFor(item){
    if(item.k!=='user' && turns.length) return turns.at(-1);
    touch(turns.at(-1));
    const turn={key:item.id??'t'+turns.length,user:null,items:[],n:item.n,el:el('section','turn'),dirty:true};
    turns.push(turn);column.insertBefore(turn.el,slot);
    return turn;
  }
  function take(item){
    if(item.k==='reset'){
      turns=[];results.clear();owner.clear();column.replaceChildren(slot,waiting,status);return;}
    if(item.k==='live'){
      // Pictures that could not be fetched before the connection was up get another try.
      for(const [id,data] of pictures) if(!data){pictures.delete(id);turns.forEach(t=>{if(t.user?.t.includes(id)) touch(t);});}
      live=true;if(started) opening='';return;}
    if(item.k==='cut'){
      turns=turns.filter(t=>{
        if(t.user && t.user.n>item.n){t.el.remove();return false;}
        t.items=t.items.filter(x=>x.n<=item.n);t.dirty=true;
        return true;
      });
      return;
    }
    if(item.k==='result'){results.set(item.tool,item);touch(owner.get(item.tool));return;}
    if(!['user','text','tool','note'].includes(item.k)) return;
    const turn=turnFor(item);
    if(item.k==='user'){
      turn.user=item;writing='';
      const same=x=>x.replace(/\s+/g,''),at=pending.findIndex(x=>same(x)===same(item.t));
      if(at>=0) pending.splice(at,1);
    }
    else turn.items.push(item);
    if(item.k==='tool') owner.set(item.tool,turn);
    touch(turn);
  }
  column.append(slot,waiting,status);
  root.addEventListener('scroll',()=>{stick=root.scrollHeight-root.scrollTop-root.clientHeight<60;place();});
  new ResizeObserver(()=>{if(stick) root.scrollTop=root.scrollHeight;}).observe(root);
  jump.addEventListener('click',e=>{if(!visible()) return;e.stopImmediatePropagation();stick=true;root.scrollTop=root.scrollHeight;place();});
  setInterval(()=>{if(working && visible()) drawStatus();},1000);
  let pick=null;
  const closePick=()=>{pick?.remove();pick=null;};
  const quote=(text,action)=>{getSelection().removeAllRanges();closePick();post({quote:text.slice(0,20000),action});};
  // A small bar next to the selected words. Pressing it must not drop the selection.
  function showPick(){
    closePick();
    const chosen=getSelection(),text=String(chosen).trim();
    if(!text || !chosen.rangeCount || !column.contains(chosen.getRangeAt(0).commonAncestorContainer)) return;
    const area=chosen.getRangeAt(0).getBoundingClientRect();
    const item=(name,run)=>button('',name,run,name);
    pick=el('div','menu pick',item('引用',()=>quote(text,'quote')),item('复制',e=>{copy(text,e);setTimeout(closePick,700);}),item('解释一下',()=>quote(text,'explain')),
      item('改一下这里',()=>quote(text,'change')),item('在新对话里问',()=>quote(text,'new')));
    pick.addEventListener('mousedown',e=>e.preventDefault());
    root.append(pick);
    const top=area.top-pick.offsetHeight-8;
    pick.style.left=Math.max(8,Math.min(area.left,root.clientWidth-pick.offsetWidth-8))+'px';
    pick.style.top=(top>=8?top:Math.min(area.bottom+8,innerHeight-pick.offsetHeight-8))+'px';
  }
  root.addEventListener('mouseup',e=>{if(e.button===0 && !pick?.contains(e.target)) setTimeout(showPick,0);});
  root.addEventListener('mousedown',e=>{if(!pick?.contains(e.target)) closePick();});
  root.addEventListener('scroll',closePick);
  window.addEventListener('keydown',e=>{if(e.key==='Escape') closePick();});
  let menu=null;
  const closeMenu=()=>{menu?.remove();menu=null;};
  root.addEventListener('contextmenu',e=>{
    e.preventDefault();closeMenu();closePick();
    const items=[],add=(name,run)=>items.push(button('',name,()=>{closeMenu();run();},name));
    const selected=String(getSelection()),a=e.target.closest?.('a'),code=e.target.closest?.('.code'),turn=turns.find(t=>t.el.contains(e.target));
    const quiet={textContent:''};
    if(selected.trim()) add('引用',()=>quote(selected.trim(),'quote'));
    if(selected) add('复制',()=>copy(selected,quiet));
    if(a){add('打开链接',()=>a.click());add('复制链接',()=>copy(a.title,quiet));}
    if(code) add('复制代码',()=>copy(code.querySelector('pre').textContent,quiet));
    const answer=turn?.items.filter(x=>x.k==='text').map(x=>x.t).at(-1);
    if(turn?.user && e.target.closest('.user')) add('复制这条消息',()=>copy(userText(turn.user.t).text,quiet));
    else if(answer) add('复制回答',()=>copy(answer,quiet));
    if(turn) add('选中这一轮',()=>getSelection().selectAllChildren(turn.el));
    add('回到底部',()=>{stick=true;root.scrollTop=root.scrollHeight;place();});
    menu=el('div','menu',...items);root.append(menu);
    menu.style.left=Math.min(e.clientX,innerWidth-menu.offsetWidth-8)+'px';menu.style.top=Math.min(e.clientY,innerHeight-menu.offsetHeight-8)+'px';
  });
  for(const name of ['click','blur','keydown']) window.addEventListener(name,closeMenu);
  root.addEventListener('scroll',closeMenu);
  place();
  return {
    visible,
    receive(items){
      const again=items.some(x=>x.k==='reset'),below=again && !stick?root.scrollHeight-root.scrollTop:0;
      for(const x of items) take(x);
      if(!again){later();return;}
      // Replaced within one frame, so the page is never seen empty.
      clearTimeout(scheduled);render();
      if(!stick) root.scrollTop=root.scrollHeight-below;
    },
    // The terminal was only opened for one official page; the next message returns to the conversation.
    sent(text){if(borrowed && mode==='terminal'){mode='auto';place();}borrowed=false;if(!text.startsWith('/')){pending.push(text);stick=true;later();}},
    picture(id,data){pictures.set(id,data);if(data){turns.forEach(t=>{if(t.user?.t.includes(id)) touch(t);});later();}},
    swap(){borrowed=false;mode=visible()?'terminal':'chat';place();if(!visible()) showTerminal();},
    terminal(){if(mode!=='terminal') borrowed=true;mode='terminal';place();},
    // Login, pickers and anything else this page does not know stay in the official terminal.
    state(state,dialog,extra={}){
      if(ended) return;
      progress=extra;
      const known=!!(state||dialog),next=!!state?.working || !!dialog && working;
      if(known){started=true;if(opening && live){opening='';later();}clearTimeout(unknown);unknown=0;isUnknown=false;if(mode==='chat') mode='auto';}
      else if(!unknown) unknown=setTimeout(()=>{isUnknown=true;opening='';later();},started?4000:15000);
      // After an answer in the terminal, the conversation comes back by itself.
      if(!dialog && asked && mode==='terminal') mode='auto';
      asked=!!dialog;
      if(known && next!==working){working=next;if(next) since=Date.now();touch(turns.at(-1));later();}
      clearTimeout(idle);
      if(known && !working && pending.length) idle=setTimeout(()=>{pending=[];later();},8000);
      place();
    },
    asking(on,words=''){
      if(on && mode==='terminal' && borrowed) mode='auto';
      asking=on;said=words||(on?said:'');stick||=on;later();
    },
    explained,
    // The screen loses the words for a moment while it repaints; they stay until something replaces them.
    writing(text){if(!text || text===writing) return;writing=text;later();},
    // Shown until the official prompt is ready. Empty means this view is not available.
    loading(text){opening=text;if(!text) live=false;later();},
    end(){ended=true;opening='';clearTimeout(unknown);isUnknown=false;working=false;pending=[];touch(turns.at(-1));later();}
  };
}
