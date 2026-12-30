'use strict';
const $=s=>document.querySelector(s), all=s=>Array.from(document.querySelectorAll(s));
all('#hero .upgrade').forEach(link=>link.addEventListener('click',()=>{
 const how=$('#how');
 if(!how)return;
 const more=document.createElement('a');more.href='#install';more.textContent='查看步骤 ↓';
 how.replaceChildren('下载后退出旧版，运行安装包并保留原目录。 ',more);
}));
const reduce=matchMedia('(prefers-reduced-motion: reduce)');
let paused=reduce.matches,active=true,raf=0,last=0,time=0,x=0,y=0,tx=0,ty=0,W,H;
const hero=$('#hero'),canvas=$('#current'),ctx=canvas.getContext('2d');
function resize(){
 const d=Math.min(1.6,devicePixelRatio);
 W=hero.clientWidth;H=hero.clientHeight;
 canvas.width=W*d;canvas.height=H*d;ctx.setTransform(d,0,0,d,0,0);draw()
}
// Two crossing curtains of light. The pointer pulls the wave crest, not the page.
function draw(){
 ctx.clearRect(0,0,W,H);
 const base=H*(W<540?.635:.659),amp=Math.min(H*.125,W*.164),step=Math.max(W/158,6);
 const bands=[
  ['#0737e4','#459bff','#083f96','#6389ff','#113bab'],
  ['#196ca9','#57fffb','#a5efff','#3182ff','#a1dcff']
 ];
 ctx.globalCompositeOperation='lighter';
 for(let b=0;b<2;b++){
  const grad=ctx.createLinearGradient(0,0,W,0);
  bands[b].forEach((c,i)=>grad.addColorStop(i/4,c));
  ctx.strokeStyle=grad;
  const lines=W<650?38:68;
  for(let k=0;k<lines;k++){
   const f=k/(lines-1),phase=time*.68+.84*f;
   ctx.beginPath();
   for(let i=-step;i<W+step;i+=step){
    const u=i/W,r=u-.5;
    const sway=Math.cos(phase+r*4.5+b)*.27;
    const bend=Math.sin(6.4*r+f*1.45+time*.35+3.4*b)+.38*Math.sin(11*r+time*.45-f*1.7+b);
    const pull=Math.exp(-17*(r-x)*(r-x))*y;
    const z=base+amp*(bend*(.17+Math.abs(r)*1.85)+sway+f*.88-.29+pull*.78+.16*b);
    ctx.lineTo(i,z)
   }
   ctx.lineWidth=k===0?1.5:.84;
   ctx.globalAlpha=(b?.48:.68)*(1-f)**1.6+.035;ctx.stroke()
  }
 }
 ctx.globalCompositeOperation='source-over';ctx.globalAlpha=1
}
function tick(t){
 raf=0;if(paused||!active||document.hidden)return;
 if(t-last>=31){time+=Math.min(65,t-last)*.001;last=t;x+=(tx-x)*.1;y+=(ty-y)*.1;draw()}
 raf=requestAnimationFrame(tick)
}
function play(){
 cancelAnimationFrame(raf);document.body.classList.toggle('paused',paused);
 $('#motion').textContent=paused?'▶':'Ⅱ';
 $('#motion').title=paused?'播放页面动效':'暂停页面动效';
 $('#motion').setAttribute('aria-label',$('#motion').title);
 if(!paused&&active&&!document.hidden)raf=requestAnimationFrame(tick)
}
$('#motion').onclick=()=>{paused=!paused;play()};
new ResizeObserver(resize).observe(hero);
new IntersectionObserver(([e])=>{active=e.isIntersecting;play()}).observe(hero);
document.addEventListener('visibilitychange',play);
hero.onpointermove=e=>{tx=e.clientX/W-.5;ty=(e.clientY-hero.getBoundingClientRect().top)/H-.5};
hero.onpointerleave=()=>{tx=ty=0};
const animate=e=>{if(!paused)e.animate([{opacity:.24,transform:'translateY(10px) scale(.98)'},{opacity:1,transform:'none'}],{duration:370,easing:'cubic-bezier(.2,.8,.2,1)'})};
const dock=all('#dock button'),bal=$('#balloon'),tips=[
 '停留 250 毫秒展开，搜索应用或查看常用项目。',
 '最多七个目录标签。按住 Shift 单击，转到资源管理器。',
 '同一应用的多个窗口，悬停预览，滚轮切换。',
 '拖动窗口预览，把工作区移到另一块屏幕。',
 '翻月查看日期，Win + N 打开系统通知。',
 '顶边黑胶控制播放，拖动银链歌词卡可以回摆。',
 '调节亮度、音量和无线开关，滚轮可翻页。'
];
let selected=-1,delay;
function show(i,detail){
 clearTimeout(delay);bal.hidden=i<0;
 dock.forEach((b,j)=>{b.style.setProperty('--n',i<0?0:Math.exp(-1.02*(j-i)**2));b.setAttribute('aria-pressed',String(j===selected))});
 if(i<0)return;
 bal.replaceChildren();const title=document.createElement('b');title.textContent=dock[i].dataset.title;bal.append(title);
 if(detail){const p=document.createElement('p');p.textContent=tips[i];bal.append(p);animate(bal)}
}
function hide(){selected=-1;show(-1)}
dock.forEach((el,i)=>{
 el.onpointerenter=e=>{if(e.pointerType==='mouse')show(i,selected===i)};
 el.onfocus=()=>show(i,selected===i);
 el.onclick=()=>{selected=selected===i?-1:i;show(i,selected===i)}
});
$('#dock').onpointerleave=e=>{if(e.pointerType==='mouse')delay=setTimeout(hide,330)};
$('#dock').onfocusout=e=>{if(!$('#dock').contains(e.relatedTarget))hide()};
document.addEventListener('keydown',e=>{if(e.key==='Escape')hide()});
document.addEventListener('pointerdown',e=>{if(!e.target.closest('#dock'))hide()});
function toggle(group,change){
 const buttons=all(group+' button');
 buttons.forEach((b,i)=>b.onclick=()=>{buttons.forEach(el=>el.setAttribute('aria-pressed',String(el===b)));change(i)})
}
toggle('.picker',i=>all('.stage section').forEach((el,j)=>{el.hidden=j!==i}));
for(let i=0;i<40;i++){let l=document.createElement('i');l.style.height=14+36*Math.abs(Math.cos(i*.19)*Math.sin(i*2.31))+'px';l.style.animationDelay=(-i*.12)+'s';$('.bars').append(l)}
// Simulated values only. The site never talks to local agents or reads user sessions.
const agents=all('#agents button'),lab=$('#island-lab');
let mode=1;
function previewAgent(i){
 const done=mode===2;
 agents.forEach((el,j)=>{
  el.hidden=mode!==1&&j!==0;
  el.setAttribute('aria-pressed',String(i===j));
 });
 const title=$('#readout strong');
 title.replaceChildren();
 if(done){
  title.textContent='Codex 已完成';
  $('#readout p').textContent='安装包已生成，校验通过。';
 }else{
  const units=document.createElement('small');units.textContent='tok/s';
  title.append(String([32,25,18][i])+' ',units);
  $('#readout p').textContent=mode===0?'Codex · 1 个任务':['Codex · 2 个任务','WorkBuddy · 1 个任务','Claude Code · 1 个任务'][i]
 }
 animate($('#readout'))
}
function scenario(n,i=0){
 mode=n;
 lab.classList.toggle('done',n===2);
 all('.states button').forEach((el,j)=>el.setAttribute('aria-pressed',String(j===n)));
 agents[0].firstChild.nodeValue=n===2?'✓  查看结果':'Codex ';
 $('#agents em').hidden=n!==1;
 previewAgent(i);
 if(!paused)agents.forEach((el,j)=>{
  if(!el.hidden)el.animate([{opacity:.18,transform:'translateX('+((1-j)*72*(n===1))+'px) scale(.82)'},{opacity:1,transform:'none'}],{duration:475,delay:35*j,fill:'backwards',easing:'cubic-bezier(.2,.83,.26,1.14)'})
 })
}
all('.states button').forEach((el,n)=>el.onclick=()=>scenario(n));
agents.forEach((el,i)=>el.onclick=()=>{
 if(mode===2){
  $('#readout strong').textContent='已回到 Codex';
  $('#readout p').textContent='实际使用时，点完成胶囊即可回到任务。';
  agents[0].firstChild.nodeValue='重播示意';
  mode=3;animate($('#readout'))
 }else if(mode===3)scenario(2);
 else previewAgent(i)
});
all('.island-sample a').forEach(link=>link.addEventListener('click',e=>{
 if(e.ctrlKey||e.metaKey||e.shiftKey||e.altKey)return;
 $('.picker button').click();
 scenario(link.classList.contains('core')?2:1,Number(link.dataset.agent||0));
}));
const mini=$('#mini'),count=$('#count');
function fit(){
 const n=+count.value;
 $('output').value=n;
 while(mini.childElementCount>n)mini.lastChild.remove();
 while(mini.childElementCount<n){const l=document.createElement('i');l.style.background='linear-gradient(145deg,#f9ffffa0,transparent),hsl('+(193+mini.childElementCount*64)+' 86% 56%)';mini.append(l)}
 mini.style.width=(n*40+18)+'px'
}
count.oninput=fit;fit();
toggle('#panes',i=>{
 $('#pane b').textContent=['搜索应用','项目 / 文档 / 下载','通知与日历','潮汐快速设置'][i];
 $('#pane p').textContent=[tips[0],tips[1],tips[4],tips[6]][i];animate($('#pane'))
});
const shot=$('#shot'),dialog=$('dialog');
toggle('#tabs',i=>{
 shot.href=$('#shot img').src=i?'island.png':'glass.png';
 $('#shot img').alt=i?'顶部岛设置实机截图':'玻璃与兼容设置实机截图';animate($('#shot img'))
});
shot.onclick=e=>{if(e.ctrlKey||e.metaKey||!dialog.showModal)return;e.preventDefault();$('dialog img').src=shot.href;dialog.showModal();animate(dialog)};
dialog.onclick=()=>dialog.close();
shot.onpointermove=e=>{if(paused||e.pointerType!=='mouse')return;let r=shot.getBoundingClientRect();shot.style.setProperty('--rx',(0.5-(e.clientY-r.y)/r.height)*7+'deg');shot.style.setProperty('--ry',((e.clientX-r.x)/r.width-.5)*9+'deg')};
shot.onpointerleave=()=>shot.removeAttribute('style');
$('#copy').onclick=async e=>{
 const el=e.currentTarget;
 try{await navigator.clipboard.writeText($('#hash').textContent);el.textContent='已复制'}catch{let s=getSelection();s.selectAllChildren($('#hash'));el.textContent='已选中，请手动复制'}
};
const seen=new IntersectionObserver(es=>es.forEach(e=>{if(e.isIntersecting){animate(e.target);seen.unobserve(e.target)}}),{threshold:.08});
all('.block h2,article,.picker,.stage,#shot,details').forEach(el=>seen.observe(el));
addEventListener('scroll',()=>{$('#progress').style.transform='scaleX('+scrollY/Math.max(1,document.documentElement.scrollHeight-innerHeight)+')'},{passive:true});
resize();play()

const studio=$('.studio'),vinyl=$('#record'),chain=$('.linkage'),lyric=$('#pendant'),spin=$('#toggle-disc');
let lineIndex=0,activeDrag=null,startX=0,swingAngle=0,pendulum=null;
function playDemo(){
 const on=studio.dataset.listen!=='on';
 studio.dataset.listen=on?'on':'off';
 vinyl.setAttribute('aria-pressed',String(on));spin.textContent=on?'暂停黑胶':'合拢黑胶';
}
vinyl.onclick=spin.onclick=playDemo;
$('#next-line').onclick=()=>{
 const example=['把一片海，挂在窗前','等晚风拨动银色的弦','再把星光送回海面'];
 lineIndex=(lineIndex+1)%example.length;
 $('#pendant small').textContent='0'+(lineIndex+1)+'   /   潮汐';
 $('#pendant b').textContent=example[lineIndex];animate($('#pendant b'));
};
function settle(angle){
 pendulum?.cancel();chain.style.setProperty('--swing','0deg');
 if(!paused&&chain.animate){
 const keys=[1,-.38,.14,-.046,0].map(x=>({transform:'rotate('+(x*angle)+'deg)'}));
 pendulum=chain.animate(keys,{duration:930,easing:'ease-out'});
 }
}
lyric.onpointerdown=e=>{
 if(activeDrag!==null||e.button!==0)return;
 pendulum?.cancel();activeDrag=e.pointerId;startX=e.clientX;swingAngle=0;lyric.setPointerCapture(activeDrag);
};
lyric.onpointermove=e=>{
 if(activeDrag!==e.pointerId)return;
 const cap=Math.min(24,Math.max(5,(studio.clientWidth-lyric.offsetWidth)/5));
 swingAngle=Math.max(-cap,Math.min(cap,(startX-e.clientX)/2.6));chain.style.setProperty('--swing',swingAngle+'deg');
};
lyric.onlostpointercapture=e=>{if(activeDrag===e.pointerId){activeDrag=null;settle(swingAngle||9)}};
lyric.onkeydown=e=>{
 if(['ArrowRight','ArrowLeft','Enter',' '].includes(e.key)){e.preventDefault();settle(e.key==='ArrowRight'?-13:13)}
};
// All copy is illustrative; no notification permission is requested in this demo.
const relayLabels={
 system:'软件默认不读取 Windows 通知。示例邮件按原来的系统设置，在右下角提醒。',
 both:'只开启「Windows 通知气泡」时，智能岛显示新邮件，Windows 也按原设置弹出横幅。',
 island:'已接管的普通通知只在顶部弹出，声音设置不变，按 Win + N 仍可回看。'
};
const routes=all('#relay button[data-route]');
routes.forEach(button=>button.addEventListener('click',()=>{
 const mode=button.dataset.route;
 $('#relay').dataset.mode=mode;
 routes.forEach(other=>other.setAttribute('aria-pressed',String(other===button)));
 $('#relay-state').textContent=relayLabels[mode];
}));

;(()=>{
 const demo=$('.tl-demo'), controls=all('.tl-choices button');
 const scenes=[
 ['WorkBuddy 国际版','海报方案 / 第 2 稿','手机 · 同一会话','保留第二稿，标题再短一点。','新标题：潮汐之间',$('.tl-text').textContent],
 ['反重力 · 桌面版','Gemini Helium · High','Gemini Helium','思考程度 → Low','已按 Low 档回复','点击输入框下的模型名，按电脑客户端提供的档位选择。下一条消息应用新选择；选「跟随原会话」即可恢复。可选项随账号和模型变化。'],
 ['电脑 · 备用入口','已配对设备','手机 · 入口切换','主入口断开','备用入口已连接','免账号公网连接可启用双入口热备。主入口失效时，手机会尝试使用就绪的备用入口。两路都离线时，需要等电脑网络与公网入口恢复。']
 ];
 let current=0,visible=false;
 function play(i){
   current=i;
   const [pc,context,mobile,q,a,note]=scenes[i];
   const flow=[['发送消息','同步回复'],['切换档位','返回结果'],['尝试重连','恢复连接']][i];
   all('.tl-wire span').forEach((el,k)=>el.textContent=flow[k]);
   controls.forEach((b,j)=>b.setAttribute('aria-pressed',String(i===j)));
   $('.tl-pc .tl-agent').textContent=pc;$('.tl-old').textContent=context;
   $('.tl-phone .tl-agent').textContent=mobile;
   all('.tl-question').forEach(e=>e.textContent=q);
   all('.tl-answer').forEach(e=>e.textContent=a);
   $('.tl-text').textContent=note;
   demo.dataset.scene=i;
   demo.classList.remove('tl-run');
   void demo.offsetWidth;
   if(!paused&&!reduce.matches) demo.classList.add('tl-run');
 }
 controls.forEach((button,i)=>button.onclick=()=>play(i));
 $('.tl-replay').onclick=()=>play(current);
 function motion(){
   const off=paused||reduce.matches;
   $('.tl-replay').hidden=off;
   if(off)demo.classList.remove('tl-run');else if(visible)play(current);
 }
 motion();
 $('#motion').addEventListener('click',()=>queueMicrotask(motion));
 reduce.addEventListener('change',()=>queueMicrotask(motion));
 new IntersectionObserver(([entry])=>{
   if(entry.isIntersecting&&!visible)play(current);
   visible=entry.isIntersecting;
 },{threshold:.35}).observe(demo);
})();
;(()=>{
 const lab=document.querySelector('.orbit-lab'),slots=[...lab.querySelectorAll('.orbit-slot')],core=lab.querySelector('.orbit-core'),toggle=lab.querySelector('.orbit-switch');
 const samples=['会议纪要.docx · 本周计划.pdf','海报初稿.png · 封面.jpg','浏览器 · 计算器','海岸.mov · 花絮.mp4','夜航.flac · 潮声.wav','设计稿.fig · 说明.md'];
 let selected=0,cards=false,angle=0,frame=0,progress=0;
 function draw(){
   slots.forEach((b,i)=>{
     const a=(i-angle)*Math.PI/3;
     const x=50+36*Math.sin(a),y=50-36*Math.cos(a);
     b.style.setProperty('--x',(x+(26+48*(i%2)-x)*progress)+'%');
     b.style.setProperty('--y',(y+(20+30*Math.floor(i/2)-y)*progress)+'%');
   });
 }
 function select(index){
   cancelAnimationFrame(frame);
   const start=angle,from=progress,delta=((index-start)%6+6)%6;
   const end=start+(delta>3?delta-6:delta),time=performance.now();
   selected=index;core.textContent=slots[index].textContent;
   slots.forEach((b,i)=>b.setAttribute('aria-pressed',String(index===i)));
   const list=lab.querySelector('.orbit-files');
   list.replaceChildren(...samples[index].split(' · ').map(name=>{
     const row=document.createElement('span');row.textContent=name;return row;
   }));
   const reduced=matchMedia('(prefers-reduced-motion: reduce)').matches;
   function move(now){
     const t=reduced||document.body.classList.contains('paused')?1:Math.min(1,Math.max(0,(now-time)/600));
     const k=1+2.35*(t-1)**3+1.35*(t-1)**2;
     angle=start+(end-start)*k;progress=from+(Number(cards)-from)*k;draw();
     if(t<1)frame=requestAnimationFrame(move);
   }
   move(time);
 }
 slots.forEach((b,i)=>b.onclick=()=>select(i));
 core.onclick=()=>select((selected+1)%6);
 toggle.querySelectorAll('button').forEach((btn,n)=>btn.onclick=()=>{
   if(cards===Boolean(n))return;
   cards=Boolean(n);lab.classList.toggle('cards',cards);
   [...toggle.children].forEach((el,j)=>el.setAttribute('aria-pressed',String(n===j)));
   core.disabled=cards;
   lab.querySelector('h3').textContent=cards?'卡片收纳':'圆环收纳';
   lab.querySelector('p').textContent=cards?'点击卡片查看分类。切回圆环时保留当前选择。':'点击分类，让它旋转到顶部。点击圆心，依次翻看。';
   select(selected);
 });
 lab.querySelector('.orbit-stage').addEventListener('keydown',e=>{
   if(!['ArrowLeft','ArrowRight','ArrowUp','ArrowDown'].includes(e.key))return;
   e.preventDefault();
   const sign=e.key==='ArrowLeft'||e.key==='ArrowUp'?-1:1;
   select((selected+sign*(cards&&['ArrowUp','ArrowDown'].includes(e.key)?2:1)+6)%6);
   if(e.target!==core)slots[selected].focus({preventScroll:true});
 });
 select(0);
 if('IntersectionObserver' in window){
   const intro=new IntersectionObserver(entries=>{
     if(!entries.some(e=>e.isIntersecting))return;
     intro.disconnect();
     if(document.body.classList.contains('paused')||matchMedia('(prefers-reduced-motion: reduce)').matches)return;
     angle=-1;select(0);
   },{threshold:.6});
   intro.observe(lab.querySelector('.orbit-stage'));
   for(const event of ['pointerdown','focusin'])lab.addEventListener(event,()=>intro.disconnect(),{once:true});
 }
})();

;(()=>{
const root=document.getElementById('tide112');if(!root)return;
const q=s=>root.querySelector(s),view=q('.labview'),nav=q('.labnav'),actions=q('.labactions');
let timer;
const scenes=[
['打开偏好','下次打开，从哪里开始？','在文件管理器里选择「打开偏好」。固定位置时只打开一栏，旧标签和布局仍保留。切回记忆模式即可恢复。',['上次工作区','此电脑','本地磁盘','当前文件夹'],['恢复工作区｜设计稿　/　下载　·　双栏布局','此电脑｜设备和驱动器　C:　D:','本地磁盘 D:｜单栏　/　项目　素材　归档','D: / 项目 / 海岸｜单栏　/　源文件　成片']],
['Wi-Fi','保存过的网络，少输一次密码。','优先显示当前连接，再按信号排序。已保存的网络复用系统配置；加入新网络时可选自动连接。',['已保存网络','新网络','自动连接','失败提示'],['家中网络　·　已保存｜使用系统配置连接…','工作室　·　新网络｜安全密钥　••••••••　　☐ 自动连接','工作室　·　新网络｜安全密钥　••••••••　　☑ 自动连接','连接超时｜请检查信号。若密钥错误或权限被撤销，会分别提示。']],
['音乐胶囊','切歌时，胶囊留在原位。','播放器窗口短暂隐藏或标题消失时，原进程和窗口仍匹配才短暂保留。切换主播放器时等新曲信息到达再更新。',['切歌','短暂隐藏','切换播放器'],['◉　潮汐电台　·　01｜正在读取下一首…','◉　潮汐电台　·　01｜窗口暂时隐藏，保留胶囊约 1.35 秒','◉　播放器 A　·　01｜等待播放器 B 的曲目信息…']],
['消息与代码','工作继续，消息不打架。','任务中再发送可选择排队或引导。只有支持本轮追加的 Codex 任务可引导；WorkBuddy、反重力等原会话按队列执行。点击代码可展开或收起。',['排队','本轮引导','不支持引导','展开代码'],['正在整理文件｜下一条：生成目录　·　排队中','正在整理文件｜已补充本轮：按日期分组','原会话不支持本轮追加｜已改为排队，当前任务继续','代码 · 3 行｜const list = files.slice();\nlist.sort();\nrender(list);']]
];
function paint(s){const [heading,text]=s.split('｜');const b=document.createElement('b');b.textContent=heading;view.replaceChildren(b,text);if(!matchMedia('(prefers-reduced-motion: reduce)').matches&&view.animate)view.animate([{opacity:.45,transform:'translateY(6px)'},{opacity:1,transform:'translateY(0)'}],{duration:280})}
function controls(el,labels,run){el.replaceChildren();labels.forEach((x,i)=>{const b=document.createElement('button');b.type='button';b.textContent=x;b.onclick=()=>{clearTimeout(timer);[...el.children].forEach(c=>c.setAttribute('aria-pressed',String(c===b)));run(i,b)};el.append(b)});el.firstChild.click()}
controls(nav,scenes.map(x=>x[0]),i=>{const [,title,desc,labels,frames]=scenes[i];q('h3').textContent=title;q('p').textContent=desc;controls(actions,labels,(j,b)=>{if(i===3){const open=j===3&&b.textContent==='收起代码';actions.lastChild.textContent=j===3&&!open?'收起代码':'展开代码';if(open){paint('代码 · 3 行｜已折叠，原文保留');return}}paint(frames[j]);let end=i===2?['◉　潮汐电台　·　02｜下一首已就绪','◉　潮汐电台　·　01｜窗口恢复，继续播放','◉　播放器 B　·　02｜主胶囊已切换'][j]:i===1&&j===0?'家中网络　·　已连接｜无需重复输入密钥':i===3&&j===0?'整理完成｜正在生成目录':'';if(end)timer=setTimeout(()=>paint(end),1350)})})
})();
