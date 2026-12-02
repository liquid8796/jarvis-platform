const $ = (s, root = document) => root.querySelector(s);
const esc = value => String(value ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const icons = {
 grid:'<rect x="3" y="3" width="7" height="7" rx="1.5"/><rect x="14" y="3" width="7" height="7" rx="1.5"/><rect x="3" y="14" width="7" height="7" rx="1.5"/><rect x="14" y="14" width="7" height="7" rx="1.5"/>',
 device:'<rect x="3" y="4" width="18" height="13" rx="2"/><path d="M8 21h8M12 17v4"/>',
 tools:'<path d="m8 4-5 8 5 8m8-16 5 8-5 8m-5-3 2-10"/>',
 users:'<circle cx="9" cy="7" r="3"/><path d="M3 21v-3a6 6 0 0 1 12 0v3m2-15a3 3 0 0 1 0 6m1 3a5 5 0 0 1 3 5"/>',
 pulse:'<path d="M2 12h4l3-8 6 16 3-8h4"/>',
 shield:'<path d="m12 3 8 3v6c0 5-8 9-8 9s-8-4-8-9V6z"/><path d="m8 12 3 3 5-6"/>',
 link:'<path d="m9 15 6-6m-8 4-2 2a4 4 0 0 0 6 6l3-3M10 6l3-3a4 4 0 0 1 6 6l-2 2"/>',
 search:'<circle cx="10" cy="10" r="6"/><path d="m15 15 6 6"/>',
 logout:'<path d="M9 3H4v18h5m5-14 5 5-5 5M8 12h12"/>',
 arrow:'<path d="M5 12h14m-5-5 5 5-5 5"/>',
 menu:'<path d="M3 6h18M3 12h18M3 18h18"/>',
 chevron:'<path d="m9 6 6 6-6 6"/>',
 plus:'<path d="M12 5v14M5 12h14"/>',
 close:'<path d="M6 6l12 12M18 6 6 18"/>',
 copy:'<rect x="9" y="9" width="11" height="11" rx="2.5"/><path d="M5 15V6a2 2 0 0 1 2-2h9"/>',
 check:'<path d="m5 12.5 4.5 4.5L19 7.5"/>',
 sun:'<circle cx="12" cy="12" r="4"/><path d="M12 2.5v2M12 19.5v2M4.6 4.6 6 6M18 18l1.4 1.4M2.5 12h2M19.5 12h2M4.6 19.4 6 18M18 6l1.4-1.4"/>',
 moon:'<path d="M20 14.5A8 8 0 0 1 9.5 4a8 8 0 1 0 10.5 10.5Z"/>',
 sparkles:'<path d="M12 3.5 13.8 9l5.7 1.8-5.7 1.8-1.8 5.6-1.8-5.6-5.7-1.8L10.2 9Z"/><path d="M19 3v4M17 5h4M5 17v3M3.5 18.5h3"/>',
 key:'<circle cx="8" cy="15" r="4"/><path d="m11 12 8.5-8.5M16 7l2.5 2.5M14 9l2 2"/>',
 user:'<circle cx="12" cy="8" r="4"/><path d="M4 21a8 8 0 0 1 16 0"/>',
 terminal:'<rect x="3" y="4" width="18" height="16" rx="2.5"/><path d="m7 9 3 3-3 3M12.5 15H17"/>',
 folder:'<path d="M3 7.5A2.5 2.5 0 0 1 5.5 5H10l2 2.5h6.5A2.5 2.5 0 0 1 21 10v7.5a2.5 2.5 0 0 1-2.5 2.5h-13A2.5 2.5 0 0 1 3 17.5Z"/>',
 globe:'<circle cx="12" cy="12" r="9"/><path d="M3 12h18M12 3c2.5 2.6 3.8 5.6 3.8 9s-1.3 6.4-3.8 9c-2.5-2.6-3.8-5.6-3.8-9S9.5 5.6 12 3Z"/>',
 image:'<rect x="3" y="4" width="18" height="16" rx="2.5"/><circle cx="9" cy="10" r="2"/><path d="m21 16-5-5-9 9"/>',
 eye:'<path d="M2.5 12S6 5 12 5s9.5 7 9.5 7-3.5 7-9.5 7S2.5 12 2.5 12Z"/><circle cx="12" cy="12" r="3"/>',
 eyeOff:'<path d="M3 3l18 18M10.6 5.1A9.7 9.7 0 0 1 12 5c6 0 9.5 7 9.5 7a17 17 0 0 1-2.7 3.6M6.6 6.6C4 8.3 2.5 12 2.5 12s3.5 7 9.5 7a9.4 9.4 0 0 0 4.4-1.1M9.9 9.9a3 3 0 0 0 4.2 4.2"/>',
 lock:'<rect x="4.5" y="10.5" width="15" height="10" rx="2.5"/><path d="M8 10.5V7.5a4 4 0 0 1 8 0v3"/>',
 bolt:'<path d="M13 2.5 4.5 13.5H12l-1 8 8.5-11H12Z"/>',
 sliders:'<path d="M4 6h9M17 6h3M4 12h3M11 12h9M4 18h11M19 18h1"/><circle cx="15" cy="6" r="2"/><circle cx="9" cy="12" r="2"/><circle cx="17" cy="18" r="2"/>',
 chat:'<path d="M4 6.5A2.5 2.5 0 0 1 6.5 4h11A2.5 2.5 0 0 1 20 6.5v8a2.5 2.5 0 0 1-2.5 2.5H10l-4.5 3.5V17A2.5 2.5 0 0 1 4 14.5Z"/>',
 info:'<circle cx="12" cy="12" r="9"/><path d="M12 11v5.5M12 7.6v.1"/>',
 alert:'<path d="M10.3 4.2 2.6 17.5A2 2 0 0 0 4.3 20.5h15.4a2 2 0 0 0 1.7-3L13.7 4.2a2 2 0 0 0-3.4 0Z"/><path d="M12 9.5v4.5M12 17.2v.1"/>',
 refresh:'<path d="M20 11a8 8 0 0 0-14.6-4.5L4 8M4 4v4h4M4 13a8 8 0 0 0 14.6 4.5L20 16M20 20v-4h-4"/>'
};
const icon = name => `<svg class="ico" viewBox="0 0 24 24" aria-hidden="true" focusable="false">${icons[name] ?? icons.tools}</svg>`;
const pill = (value, label=value) => `<span class="pill ${esc(value)}"><span class="dot"></span>${esc(label)}</span>`;
const state = {user:null, registrationEnabled:false, page:'overview', csrf:'', overview:{}, devices:[], tools:[], capabilities:[], users:[], activity:[], query:'', toolPolicy:'All', busy:false, selectedTools:new Set(), bulkBusy:false, version:''};
const pageMeta = {
 overview:{title:'Overview', icon:'grid', tone:'violet'},
 devices:{title:'Devices', icon:'device', tone:'cyan'},
 tools:{title:'Tool catalog', icon:'tools', tone:'amber'},
 users:{title:'Users', icon:'users', tone:'pink'},
 activity:{title:'Activity', icon:'pulse', tone:'green'}
};
const categoryIcons = {computer:'device', browser:'globe', filesystem:'folder', workspace:'folder', process:'terminal', 'unified-exec':'terminal', visualize:'image', 'image-gen':'image', session:'chat', threads:'chat', audit:'shield'};
const activityKinds = [['tool.','Tool call','tools','violet'],['device.','Device','device','cyan'],['account.','Account','user','blue'],['oauth.','Authorization','key','amber'],['session.','Session','chat','pink']];
let pendingToolAvailability = null;
let toastTimer;

/* ---------- Theme ---------- */
const THEME_KEY = 'jarvis-theme';
const systemLight = matchMedia('(prefers-color-scheme: light)');
const currentTheme = () => document.documentElement.dataset.theme || (systemLight.matches ? 'light' : 'dark');
function themeLabel(){return currentTheme()==='light'?'Switch to dark theme':'Switch to light theme';}
function themeButton(extra=''){return `<button class="icon-btn ghost${extra?' '+extra:''}" data-action="toggle-theme" aria-label="${themeLabel()}" title="${themeLabel()}">${icon(currentTheme()==='light'?'moon':'sun')}</button>`;}
function syncTheme(){
 const light=currentTheme()==='light';
 document.querySelector('meta[name="theme-color"]')?.setAttribute('content',light?'#f4f5fb':'#070a15');
 document.querySelectorAll('[data-action="toggle-theme"]').forEach(button=>{button.setAttribute('aria-label',themeLabel());button.title=themeLabel();button.innerHTML=icon(light?'moon':'sun');});
}
function applyStoredTheme(){try{const saved=localStorage.getItem(THEME_KEY);if(saved==='light'||saved==='dark')document.documentElement.dataset.theme=saved;}catch{}syncTheme();}
function toggleTheme(){const next=currentTheme()==='light'?'dark':'light';document.documentElement.dataset.theme=next;try{localStorage.setItem(THEME_KEY,next);}catch{}syncTheme();}
systemLight.addEventListener?.('change',syncTheme);

/* ---------- Helpers ---------- */
function toast(message,kind='success'){
 const element=$('#toast');element.textContent=message;element.className=`toast ${kind} visible`;
 clearTimeout(toastTimer);toastTimer=setTimeout(()=>element.classList.remove('visible'),4500);
}
async function copyText(text,message='Copied to clipboard.'){
 try{await navigator.clipboard.writeText(text);toast(message);}
 catch{toast('Copy failed. Select the text and press Ctrl+C.','error');}
}
async function api(path, method='GET', body){
 const headers = {'Accept':'application/json'};
 if(method!=='GET'){headers['X-CSRF-TOKEN']=state.csrf;headers['Content-Type']='application/json';}
 const response=await fetch(path,{method,credentials:'same-origin',headers,body:body===undefined?undefined:JSON.stringify(body)});
 const data=response.status===204?null:await response.json().catch(()=>null);
 if(!response.ok) throw new Error(data?.error || Object.values(data?.errors||{}).flat().join(' ') || `Request failed (${response.status}).`);
 return data;
}
async function csrf(){state.csrf=(await api('/api/auth/csrf')).token;}
const versionLabel = () => state.version ? `v${state.version}` : '';
function setVersion(value){
 if(!value || value==='unknown')return;
 state.version=String(value);
 document.querySelectorAll('[data-version]').forEach(element=>element.textContent=versionLabel());
}
function loadVersion(){
 fetch('/health',{headers:{'Accept':'application/json'},credentials:'same-origin'})
  .then(response=>response.ok?response.json():null).then(health=>setVersion(health?.version)).catch(()=>{});
}
function toneIndex(text){let hash=0;for(const ch of String(text??''))hash=(hash*31+ch.codePointAt(0))>>>0;return hash%6;}
function avatar(name){const value=String(name??'').trim();return `<span class="avatar tone-${toneIndex(value)}" aria-hidden="true">${esc(([...value][0]??'?').toUpperCase())}</span>`;}
function greeting(){const hour=new Date().getHours();return hour>=5&&hour<12?'Good morning':hour>=12&&hour<18?'Good afternoon':'Good evening';}
function fullDate(timestamp){return timestamp?new Date(timestamp*1000).toLocaleString(undefined,{month:'short',day:'numeric',hour:'2-digit',minute:'2-digit'}):'';}
function timeAgo(timestamp){
 if(!timestamp)return 'Not connected yet';
 const seconds=Date.now()/1000-timestamp;
 if(seconds<45)return 'Just now';
 if(seconds<3600)return `${Math.round(seconds/60)} min ago`;
 if(seconds<86400)return `${Math.round(seconds/3600)} h ago`;
 if(seconds<172800)return 'Yesterday';
 return fullDate(timestamp);
}
function when(timestamp){return timestamp?`<time datetime="${new Date(timestamp*1000).toISOString()}" title="${esc(fullDate(timestamp))}">${esc(timeAgo(timestamp))}</time>`:esc(timeAgo(timestamp));}
function categorySlug(category){return String(category??'').toLowerCase().replace(/[^a-z0-9]+/g,'-').replace(/^-+|-+$/g,'')||'other';}

/* ---------- Boot and authentication ---------- */
async function boot(){
 applyStoredTheme();loadVersion();
 try{await csrf();Object.assign(state,await api('/api/auth/session'));if(state.user)await workspace();else auth();}
 catch(e){$('#app').innerHTML=`<main class="auth-shell" id="main">${themeButton('floating-theme')}<section class="auth-card page-enter"><div class="brand-orb">J</div><p class="eyebrow">Jarvis Control</p><h1>Connection unavailable</h1><p>${esc(e.message)}</p><div class="button-row"><button class="primary" data-action="reload">${icon('refresh')}Try again</button></div></section></main>`;}
}
function auth(register=false){
 const features=[['shield','Device access','Choose which computers your MCP client can use.',''],
  ['lock','Local approval','Sensitive actions wait for your consent on the device.','green'],
  ['bolt','Works with your AI tools','ChatGPT, GitHub Copilot, Claude Code and any MCP client.','cyan']];
 $('#app').innerHTML=`<main class="auth-shell" id="main">${themeButton('floating-theme')}<div class="auth-layout page-enter">
 <section class="auth-story">
  <div class="brand"><div class="brand-orb">J</div><div>Jarvis <small>CONTROL PLATFORM</small></div></div>
  <div class="orbit" aria-hidden="true"><span class="orbit-ring r1"></span><span class="orbit-ring r2"></span><div class="brand-orb">J</div><span class="orbit-node n1">${icon('tools')}</span><span class="orbit-node n2">${icon('device')}</span></div>
  <h1>Your tools.<br>Your computer.<br><em>One connection.</em></h1>
  <p>A private bridge between AI and your development workspace. Build, debug and create — with you in control.</p>
  <ul class="feature-list">${features.map(([name,title,text,tone])=>`<li><span class="feature-ico ${tone}">${icon(name)}</span><span><b>${title}</b>${text}</span></li>`).join('')}</ul>
  <div class="story-footer"><span>MCP · WEBSOCKET TLS</span><span class="version-tag" data-version>${esc(versionLabel())}</span></div>
 </section>
 <section class="auth-card">
  <p class="eyebrow">${icon('sparkles')}${register?'Create your workspace':'Your workspace, connected'}</p>
  <h1>${register?'Start your workspace.':'Welcome back.'}</h1>
  <p>${register?'Create an account to connect your first device.':'Sign in to manage your devices and tools.'}</p>
  <form id="auth-form" data-register="${register}">
   ${register?'<label>Your name<input name="displayName" autocomplete="name" maxlength="100" required placeholder="How should we call you?"></label>':''}
   <label>Email address<input name="email" type="email" autocomplete="username" maxlength="254" required placeholder="you@company.com"></label>
   <label>Password<span class="password-field"><input name="password" type="password" autocomplete="${register?'new-password':'current-password'}" ${register?'minlength="14"':''} maxlength="256" required placeholder="${register?'At least 14 characters':'Your password'}"><button type="button" class="icon-btn ghost" data-action="toggle-password" aria-label="Show password" aria-pressed="false">${icon('eye')}</button></span></label>
   <div class="form-error" role="alert"></div>
   <button class="primary" type="submit">${register?'Create account':'Sign in to workspace'}${icon('arrow')}</button>
  </form>
  ${state.registrationEnabled?`<p class="auth-switch">${register?'Already have an account?':'New to Jarvis?'} <button type="button" data-action="auth-switch" data-register="${!register}">${register?'Sign in':'Create an account'}</button></p>`:''}
  <div class="auth-notice">${icon('shield')}<span>${register?'New accounts need administrator approval by default. No device access is granted automatically.':'Computer control requires an enrolled agent and explicit approval on your device.'}</span></div>
  <p class="small muted">Passwords require uppercase, lowercase, a number and a symbol. Contact your administrator for account recovery.</p>
 </section></div></main>`;
}

/* ---------- Workspace shell ---------- */
async function workspace(){
 const returnUrl=new URLSearchParams(location.search).get('returnUrl');
 if(returnUrl?.startsWith('/connect/authorize?')){location.assign(returnUrl);return;}
 const pages=['overview','devices','tools',...(state.user.role==='admin'?['users']:[]),'activity'];
 const initial=avatar(state.user.displayName);
 $('#app').innerHTML=`<div class="layout"><aside class="sidebar">
  <div class="brand"><div class="brand-orb">J</div><div>Jarvis <small>CONTROL PLATFORM</small></div></div>
  <div class="nav-title">Workspace</div>
  <nav class="nav" aria-label="Workspace">${pages.map(p=>`<button data-page="${p}" class="tone-${pageMeta[p].tone}${p===state.page?' selected':''}"><span class="nav-ico">${icon(pageMeta[p].icon)}</span>${pageMeta[p].title}</button>`).join('')}</nav>
  <div class="nav-title">Connect</div>
  <nav class="nav" aria-label="Connection"><button class="tone-blue" data-action="connection-help"><span class="nav-ico">${icon('link')}</span>Connect an AI client</button><button class="tone-green" data-action="security"><span class="nav-ico">${icon('shield')}</span>Security &amp; access</button></nav>
  <div class="sidebar-bottom"><div class="connection-note">${icon('shield')}<b>Local approval protected</b><span>Every sensitive action stays under your control.</span></div>
   <div class="profile">${initial}<div><div class="profile-name">${esc(state.user.displayName)}</div><div class="profile-sub">${state.user.role==='admin'?'Administrator':'Personal workspace'}</div></div><button class="icon-btn ghost" data-action="logout" title="Sign out" aria-label="Sign out">${icon('logout')}</button></div></div>
 </aside><button class="scrim" data-action="menu" aria-label="Close navigation" tabindex="-1"></button>
 <div class="main-column"><header class="topbar"><button class="menu-toggle icon-btn" data-action="menu" aria-label="Open navigation" aria-expanded="false">${icon('menu')}</button><div class="topbar-brand"><div class="brand-orb">J</div>Jarvis</div><div class="breadcrumb"><span>Workspace</span>${icon('chevron')}<strong id="breadcrumb">${pageMeta[state.page].title}</strong></div><div class="top-right"><span class="pill active"><span class="dot"></span>Authenticated session</span>${themeButton()}${initial}</div></header><main id="main" class="content"></main></div></div>`;
 await loadPage();
}
async function loadPage(silent=false){
 if(state.busy)return;state.busy=true;const requestedPage=state.page;
 try{
  if(state.page==='overview'){[state.overview,state.devices,state.activity]=await Promise.all([api('/api/overview'),api('/api/devices'),api('/api/activity')]);setVersion(state.overview?.version);}
  if(state.page==='devices')state.devices=await api('/api/devices');
  if(state.page==='tools'){
   if(state.user.role==='admin')[state.tools,state.capabilities]=await Promise.all([api('/api/admin/tools'),api('/api/admin/capabilities')]);
   else{state.devices=await api('/api/devices');state.tools=(await Promise.all(state.devices.map(d=>api(`/api/devices/${d.id}/tools`)))).flat().filter((t,i,a)=>a.findIndex(x=>x.id===t.id)===i);}
  }
  if(state.page==='users')state.users=await api('/api/admin/users');
  if(state.page==='activity')state.activity=await api('/api/activity');
  if(requestedPage!==state.page){state.busy=false;await loadPage();return;}
  pruneToolSelection();
  render(!silent);
 }catch(e){if(!silent)toast(e.message,'error');}finally{state.busy=false;}
}
function pageHeader(title,description,actions='',eyebrow=''){return `<div class="page-header"><div class="page-title">${eyebrow?`<p class="eyebrow">${eyebrow}</p>`:''}<h1>${title}</h1><p>${description}</p></div>${actions?`<div class="button-row">${actions}</div>`:''}</div>`;}
function empty(title,description,action='',art='sparkles'){return `<div class="empty"><div class="empty-art">${icon(art)}</div><h3>${title}</h3><p>${description}</p>${action}</div>`;}
function deviceStatus(device){return !device.enabled?'disabled':device.online?'online':'offline';}
function deviceTable(devices,compact=false){
 if(!devices.length)return empty('Your workspace starts here.','Enroll a device, open Jarvis Agent and connect it to this server. It only takes a minute.',`<button class="primary" data-action="add-device">${icon('plus')}Enroll your first device</button>`,'device');
 return `<div class="table-wrap"><table><thead><tr><th>Device</th><th>Status</th><th>Tools</th><th>Version</th>${compact?'':'<th>Last connected</th>'}<th><span class="sr-only">Actions</span></th></tr></thead><tbody>${devices.map(d=>{const status=deviceStatus(d);return `<tr><td><div class="cell-title"><div class="device-icon ${status}">${icon('device')}</div><div><strong>${esc(d.name)}</strong><small>${esc(d.platform||'Waiting for first connection')}</small></div></div></td><td>${pill(status)}</td><td><span class="count-chip">${icon('tools')}${esc(d.toolCount)}</span></td><td class="mono muted">${esc(d.agentVersion||'—')}</td>${compact?'':`<td class="muted">${when(d.lastSeenAt)}</td>`}<td><div class="row-actions"><button class="ghost" data-action="edit-device" data-id="${esc(d.id)}">${icon('sliders')}Manage</button></div></td></tr>`;}).join('')}</tbody></table></div>`;
}
function devicesSummary(){
 const devices=state.devices;if(!devices.length)return '';
 const online=devices.filter(d=>d.enabled&&d.online).length, disabled=devices.filter(d=>!d.enabled).length;
 return `<div class="summary-chips"><span class="chip tone-violet">${icon('device')}${devices.length} enrolled</span><span class="chip tone-green"><span class="dot"></span>${online} online</span>${disabled?`<span class="chip tone-rose">${disabled} disabled</span>`:''}</div>`;
}
function activityKind(action){const value=String(action??'');return activityKinds.find(([prefix])=>value.startsWith(prefix))??['','Event','pulse','green'];}
function activityFeed(limit=6){
 if(!state.activity.length)return empty('No activity yet.','Your first enrollment and tool calls will appear here.','','pulse');
 return `<ol class="feed">${state.activity.slice(0,limit).map(a=>{const [,kind,name,tone]=activityKind(a.action);return `<li class="feed-row tone-${tone}"><span class="feed-icon">${icon(name)}</span><div class="feed-main"><strong>${esc(a.action)}</strong><small>${kind} · ${when(a.time)}${a.durationMs?` · ${esc(a.durationMs)} ms`:''}</small></div>${pill(a.outcome)}</li>`;}).join('')}</ol>`;
}
function overviewPage(addDevice){
 const m=state.overview??{}, devices=state.devices, first=esc(String(state.user.displayName).split(' ')[0]);
 const total=Number(m.devices??devices.length)||0, online=Number(m.online)||0;
 const metrics=[[m.devices,'Enrolled devices','device','Connected to your account','violet'],
  [m.online,'Online right now','pulse',total?`${online} of ${total} ready for local authorization`:'Ready for local authorization','green',total?online/total:0],
  [m.tools,'Visible policies','tools','Auto or Published in the server catalog','cyan'],
  [m.callsToday,'Tool calls today','bolt','Started calls · UTC day','amber']];
 const steps=[['Enroll a device','Create its identity and copy the one-time token.',devices.length>0,`<button class="small-btn" data-action="add-device">${icon('plus')}Enroll now</button>`],
  ['Connect Jarvis Agent','Choose a workspace, connect, and arm local control.',devices.some(d=>d.online||d.lastSeenAt),''],
  ['Authorize your MCP client','Choose device access during OAuth consent and call an enabled tool.',Number(m.callsToday)>0||state.activity.some(a=>String(a.action).startsWith('tool.')),`<button class="small-btn" data-action="connection-help">${icon('link')}Open setup guide</button>`]];
 const done=steps.filter(step=>step[2]).length;
 return pageHeader(`${greeting()}, ${first} <span class="wave" aria-hidden="true">👋</span>`,'Here’s what’s happening across your connected workspace.',addDevice,'Workspace overview')+
  `<section class="hero"><div class="hero-copy"><p class="eyebrow">${icon('sparkles')}Your next workflow starts here</p><h2>Bring AI closer<br>to the work that <span class="gradient-text">matters.</span></h2><p>Connect ChatGPT, GitHub Copilot or Claude Code once. Reach your tools through MCP — with secure routing and local consent.</p><div class="button-row"><button class="primary" data-action="connection-help">${icon('link')}Connect an AI client</button><button class="ghost" data-page="tools">Explore your tools${icon('arrow')}</button></div><div class="hero-chips"><span class="hero-chip"><span class="dot live"></span>${online} of ${total} devices online</span><span class="hero-chip">${icon('shield')}Local approval required</span></div></div><div class="orbit" aria-hidden="true"><span class="orbit-ring r1"></span><span class="orbit-ring r2"></span><div class="brand-orb">J</div><span class="orbit-node n1">${icon('tools')}</span><span class="orbit-node n2">${icon('device')}</span><span class="orbit-node n3">${icon('sparkles')}</span></div></section>`+
  `<div class="metrics">${metrics.map(([value,label,name,caption,tone,ratio])=>`<article class="metric tone-${tone}"><div class="metric-head"><span>${label}</span><span class="metric-icon">${icon(name)}</span></div><div class="metric-value">${esc(value??0)}</div><div class="metric-caption">${caption}</div>${ratio===undefined?'':`<div class="meter"><span data-meter="${ratio}"></span></div>`}</article>`).join('')}</div>`+
  `<section class="panel"><header class="panel-header"><div class="panel-title"><span class="bubble tone-cyan">${icon('device')}</span><div><h2>Your devices</h2><p>The computers powering your workspace</p></div></div><button class="ghost" data-page="devices">View all${icon('arrow')}</button></header>${deviceTable(devices.slice(0,4),true)}</section>`+
  `<div class="split"><section class="panel"><header class="panel-header"><div class="panel-title"><span class="bubble tone-green">${icon('pulse')}</span><div><h2>Recent activity</h2><p>Latest events from your devices</p></div></div><button class="ghost" data-page="activity">View log${icon('arrow')}</button></header>${activityFeed(5)}</section>`+
  `<section class="panel"><header class="panel-header"><div class="panel-title"><span class="bubble tone-violet">${icon('sparkles')}</span><div><h2>From connected to productive</h2><p>${done===steps.length?'All set — you’re ready to go!':`${done} of ${steps.length} steps complete`}</p></div></div></header><div class="steps-progress"><div class="progress-track"><span data-meter="${done/steps.length}"></span></div></div><ol class="steps">${steps.map(([title,text,ok,action],i)=>`<li class="step${ok?' done':''}"><span class="step-number">${ok?icon('check'):i+1}</span><div class="step-body"><h3>${title}</h3><p>${text}</p>${ok?'':action}</div></li>`).join('')}</ol></section></div>`;
}
function render(animate=true){
 const main=$('#main');if(!main)return;
 const title=pageMeta[state.page].title;
 $('#breadcrumb').textContent=title;document.title=`${title} · Jarvis Control`;
 document.querySelectorAll('.nav [data-page]').forEach(b=>{const current=b.dataset.page===state.page;b.classList.toggle('selected',current);if(current)b.setAttribute('aria-current','page');else b.removeAttribute('aria-current');});
 const addDevice=`<button class="primary" data-action="add-device">${icon('plus')}Enroll device</button>`;
 let html='';
 if(state.page==='overview')html=overviewPage(addDevice);
 if(state.page==='devices')html=pageHeader('Your devices.','Connect each computer with its own Device ID and enrollment token. Each Agent appears online after it connects.',addDevice,'Devices')+devicesSummary()+`<section class="panel">${deviceTable(state.devices)}</section>`;
 if(state.page==='tools'){
  const admin=state.user.role==='admin';
  html=pageHeader(admin?'Tools, under your control.':'Your agent capabilities.',admin?'New capabilities are automatic by default. Override metadata, explicitly publish, or hide individual tools.':'Capabilities installed on your devices. New tools are exposed automatically unless an administrator explicitly hides them.',admin?`<button data-action="import-tools">${icon('refresh')}Sync catalog</button><button class="primary" data-action="add-tool">${icon('plus')}Add tool</button>`:'','Tool catalog')+
  `<div class="toolbar"><div class="toolbar-controls"><div class="search">${icon('search')}<input id="tool-search" type="search" aria-label="Search tools" placeholder="Search tools, category or description…" value="${esc(state.query)}" autocomplete="off" spellcheck="false"></div>${admin?`<label class="policy-filter"><span>Availability</span><select id="tool-policy-filter" aria-label="Filter tools by availability">${['All','Auto','Hidden','Published'].map(mode=>`<option value="${mode}" ${state.toolPolicy===mode?'selected':''}>${mode}</option>`).join('')}</select></label>`:''}</div><span id="tool-result-count" class="result-count">${toolCountText()}</span></div>${admin?toolSelectionToolbar():''}<div id="tool-cards">${toolCards()}</div>`;
 }
 if(state.page==='users'){
  const pending=state.users.filter(u=>u.status==='pending').length;
  html=pageHeader('People & permissions.','Approve registrations and manage access to the control plane.',`<button class="primary" data-action="add-user">${icon('plus')}Add user</button>`,'Users')+
  (pending?`<div class="notice info">${icon('info')}<span>${pending} ${pending===1?'registration is':'registrations are'} waiting for approval. Open <b>Manage</b> to activate an account.</span></div>`:'')+
  `<section class="panel"><div class="table-wrap"><table><thead><tr><th>User</th><th>Role</th><th>Status</th><th><span class="sr-only">Actions</span></th></tr></thead><tbody>${state.users.map(u=>`<tr><td><div class="cell-title">${avatar(u.displayName)}<div><strong>${esc(u.displayName)}</strong><small>${esc(u.email)}</small></div></div></td><td>${pill(u.role,u.role==='admin'?'Administrator':'User')}</td><td>${pill(u.status)}</td><td><div class="row-actions"><button class="ghost" data-action="edit-user" data-id="${esc(u.id)}">${icon('sliders')}Manage</button></div></td></tr>`).join('')}</tbody></table></div></section>`;
 }
 if(state.page==='activity')html=pageHeader('An accountable workspace.','Your latest 100 audit events. Arguments, tokens and screenshots are not recorded.','','Activity')+`<section class="panel">${activityFeed(100)}</section>`;
 main.innerHTML=`<div${animate?' class="page-enter"':''}>${html}<footer class="footer-note"><span>Jarvis Control<span class="version-tag" data-version>${esc(versionLabel())}</span></span><span>OAuth device access &nbsp;·&nbsp; Local approval required</span></footer></div>`;
 const meters=main.querySelectorAll('[data-meter]');
 const fill=()=>meters.forEach(element=>element.style.setProperty('--value',String(Math.max(0,Math.min(1,Number(element.dataset.meter)||0)))));
 if(animate)requestAnimationFrame(()=>requestAnimationFrame(fill));else fill();
 if(state.page==='tools')syncToolSelection();
}

/* ---------- Tool catalog ---------- */
function visibleTools() {
 const query=state.query.toLowerCase();
 return state.tools.filter(t => {
  const policy=String(t.publicationMode??'Auto');
  return (state.toolPolicy==='All' || policy===state.toolPolicy) &&
   (t.name+' '+t.category+' '+t.description).toLowerCase().includes(query);
 });
}
function toolCountText(){return `${visibleTools().length} of ${state.tools.length} ${state.user?.role==='admin'?'registered tools':'installed capabilities'}`;}
function refreshToolResults() {
 pruneToolSelection();
 const cards=$('#tool-cards'); if(cards)cards.innerHTML=toolCards();
 const count=$('#tool-result-count'); if(count)count.textContent=toolCountText();
 syncToolSelection();
}
function pruneToolSelection() {
 const visible = new Set(visibleTools().map(t => t.id));
 for(const id of state.selectedTools) if(!visible.has(id)) state.selectedTools.delete(id);
 if(state.user?.role!=='admin')state.selectedTools.clear();
}
function toolSelectionToolbar() {
 return `<section class="bulk-toolbar" aria-label="Bulk tool actions">
  <div class="bulk-selection"><label class="tool-select-all"><input type="checkbox" id="select-all-tools"><span id="select-all-label">Select all</span></label>
   <span id="tool-selection-count" class="selection-count" role="status" aria-live="polite"></span></div>
  <div class="button-row"><button class="ghost" data-action="clear-tool-selection">Clear selection</button>
   <button data-action="bulk-auto-tools">${icon('sparkles')}Use automatic</button>
   <button class="danger" data-action="bulk-hide-tools">${icon('eyeOff')}Hide selected</button>
   <button class="primary" data-action="bulk-publish-tools">${icon('check')}Publish selected</button></div>
  <p class="bulk-hint">Auto exposes capabilities whenever they exist on the selected device. Hidden is an explicit deny; local approval still applies to Auto and Published tools.</p>
 </section>`;
}
function syncToolSelection() {
 const master=$('#select-all-tools'); if(!master)return;
 const visible=visibleTools(), count=visible.filter(t=>state.selectedTools.has(t.id)).length;
 master.checked=visible.length>0 && count===visible.length;
 master.indeterminate=count>0 && count<visible.length;
 master.disabled=state.bulkBusy || !visible.length;
 $('#select-all-label').textContent=(state.query || state.toolPolicy!=='All')?'Select all filtered':'Select all';
 $('#tool-selection-count').textContent=`${count} selected / ${visible.length} shown`;
 for(const action of ['clear-tool-selection','bulk-auto-tools','bulk-hide-tools','bulk-publish-tools'])
  $(`[data-action="${action}"]`).disabled=state.bulkBusy || count===0;
 document.querySelectorAll('input[data-tool-select]').forEach(input=>{
  input.checked=state.selectedTools.has(input.dataset.toolSelect);
  input.disabled=state.bulkBusy;
  input.closest('.tool-card').classList.toggle('is-selected',input.checked);
 });
}
function toolCards() {
 const admin=state.user.role==='admin', list=visibleTools();
 if(!list.length)return empty('No tools to show.',state.query||state.toolPolicy!=='All'?'Nothing matches the current search or filter. Try another keyword or availability.':'Connect an agent. New capabilities are automatically discoverable unless an administrator explicitly hides them.','','search');
 return `<div class="cards">${list.map(t=>{
  const mode=String(t.publicationMode??'Auto'), category=categorySlug(t.category);
  const status=admin?(mode.toLowerCase()==='hidden'?'disabled':mode.toLowerCase()==='published'?'active':'installed'):'installed';
  return `<article class="tool-card cat-${category}${admin&&state.selectedTools.has(t.id)?' is-selected':''}">
  <div class="tool-top"><span class="tool-icon">${icon(categoryIcons[category]??'tools')}</span>
   <div class="tool-card-actions">${pill(status,admin?mode:'Installed')}
   ${admin?`<input type="checkbox" class="tool-checkbox" data-tool-select="${esc(t.id)}" aria-label="Select ${esc(t.name)}" ${state.selectedTools.has(t.id)?'checked':''}>`:''}</div></div>
  <h3>${esc(t.name)}</h3><p>${esc(t.description)}</p><footer><span class="chip">${esc(t.category)}</span><button class="ghost" data-action="tool-detail" data-id="${esc(t.id)}">View details${icon('arrow')}</button></footer>
 </article>`;}).join('')}</div>`;
}
function reviewToolAvailability(publicationMode) {
 if(state.user?.role!=='admin' || state.bulkBusy)return;
 const tools=visibleTools().filter(t=>state.selectedTools.has(t.id));
 if(!tools.length)return;
 pendingToolAvailability={publicationMode,tools:tools.map(({id,revision})=>({id,revision}))};
 const copy={
  Auto:{verb:'Use automatic',body:'These tools will follow the selected device live capability set and appear automatically whenever installed.',notice:'Automatic publication changes discoverability only. Agent Arm, permission and approval rules are unchanged.',button:'',tone:'info'},
  Published:{verb:'Publish',body:'These tools will be explicitly published whenever the selected device provides them.',notice:'This selection may include file writes, terminal commands, browser and desktop actions. Agent approval rules are unchanged.',button:'primary',tone:'warn'},
  Hidden:{verb:'Hide',body:'These tools will be hidden from direct lists, live search and the generic call gateway.',notice:'This does not undo actions already completed. Use Pause in the Agent to cancel active jobs.',button:'danger',tone:'warn'}
 }[publicationMode];
 modal(`${copy.verb} ${tools.length} selected tools?`, `<div class="modal-body">
  <p>${copy.body}</p>
  <div class="notice ${copy.tone}">${icon(copy.tone==='info'?'info':'alert')}<span>${copy.notice}</span></div>
  <p class="small muted">All selected changes are applied together. A stale or missing tool rejects the whole batch.</p>
  <ul class="bulk-preview">${tools.slice(0,6).map(t=>`<li>${esc(t.name)}</li>`).join('')}</ul>
  ${tools.length>6?`<p class="small muted">And ${tools.length-6} more selected tools.</p>`:''}
  <div id="bulk-tool-error" class="form-error" role="alert"></div></div>`,
  `<button data-action="close-modal">Cancel</button><button class="${copy.button}" data-action="confirm-tool-availability">${copy.verb} ${tools.length} tools</button>`);
}
async function applyToolAvailability() {
 if(!pendingToolAvailability || state.bulkBusy || state.user?.role!=='admin')return;
 const request=pendingToolAvailability;
 state.bulkBusy=true; syncToolSelection();
 const button=$('[data-action="confirm-tool-availability"]'); button.disabled=true; button.textContent='Applying…';
 document.querySelectorAll('#modal-content [data-action="close-modal"]').forEach(b=>b.disabled=true);
 try {
  const result=await api('/api/admin/tools/bulk-availability','POST',request);
  state.selectedTools.clear(); pendingToolAvailability=null;
  $('#modal').close(); $('#modal-content').replaceChildren();
  toast(`${result.updated} of ${result.selected} tools set to ${request.publicationMode}. Connected stateful MCP clients are asked to refresh automatically.`);
  await loadPage();
 } catch(e) {
  $('#bulk-tool-error').textContent=e.message;
  button.disabled=false; button.textContent='Retry '+({Auto:'automatic',Published:'publish',Hidden:'hide'}[request.publicationMode]??'change');
 } finally {
  state.bulkBusy=false; syncToolSelection();
  document.querySelectorAll('#modal-content [data-action="close-modal"]').forEach(b=>b.disabled=false);
 }
}

/* ---------- Dialogs ---------- */
function modal(title,body,actions='<button data-action="close-modal">Close</button>'){
 $('#modal-content').innerHTML=`<div class="modal-header"><h2 id="modal-title">${title}</h2><button data-action="close-modal" class="icon-btn ghost" aria-label="Close dialog">${icon('close')}</button></div>${body}<div class="modal-actions">${actions}</div>`;
 $('#modal').showModal();
}
function formModal(title,fields,onSubmit,extra=''){
 modal(title,`<form id="modal-form"><div class="modal-body">${fields}<div class="form-error" role="alert"></div></div></form>`,`${extra}<button data-action="close-modal">Cancel</button><button class="primary" type="submit" form="modal-form">Save changes</button>`);
 $('#modal-form').addEventListener('submit',async event=>{event.preventDefault();const button=$('button[form="modal-form"]');button.disabled=true;try{await onSubmit(Object.fromEntries(new FormData(event.currentTarget)));$('#modal').close();await loadPage();}catch(e){$('#modal-form .form-error').textContent=e.message;}finally{button.disabled=false;}});
}
function textField(name,label,value='',type='text',required=true){return `<label>${label}<input name="${name}" type="${type}" value="${esc(value)}" ${required?'required':''} ${type==='password'?'autocomplete="new-password" minlength="14" maxlength="256"':''}></label>`;}
function selectField(name,label,values,value){return `<label>${label}<select name="${name}">${values.map(([v,l])=>`<option value="${esc(v)}" ${v===value?'selected':''}>${esc(l)}</option>`).join('')}</select></label>`;}
function copyField(label,value,id=''){return `<label>${label}<span class="copy-field"><input ${id?`id="${id}" `:''}readonly value="${esc(value)}"><button type="button" class="icon-btn ghost" data-action="copy-input" aria-label="Copy ${label.toLowerCase()}" title="Copy">${icon('copy')}</button></span></label>`;}
function enrollment(result){modal('Your device is ready to pair.',`<div class="modal-body"><div class="success-banner">${icon('check')}<span>Paste this Device ID and token into <b>Jarvis Agent → Connection center</b> on the computer you enrolled.</span></div>${copyField('Server URL',result.serverUrl)}${copyField('Device ID',result.deviceId)}${copyField('Enrollment token',result.token,'enrollment-token')}<div class="notice warn">${icon('alert')}<span>The token is displayed only once and expires after 30 days. Treat it as a password: do not paste it into a chat, commit it to Git or share it with another user.</span></div></div>`, `<button data-action="copy-enrollment">${icon('copy')}Copy token</button><button class="primary" data-action="close-modal">I’ve saved it</button>`);}
function deviceEditor(device){
 formModal(device?'Manage device':'Enroll a new device',textField('name','Device name',device?.name??'')+(device?selectField('enabled','Remote connection',[['true','Enabled'],['false','Disabled']],String(device.enabled))+'<p class="small muted">Rotation disconnects the agent. Update its saved token before reconnecting.</p>':'<p class="small muted">Give it a name you will recognize, like “Work laptop”. You will get a one-time enrollment token next.</p>'),async values=>{
  if(device){await api(`/api/devices/${device.id}`,'PUT',{name:values.name,enabled:values.enabled==='true',revision:device.revision});toast('Device updated.');}
  else{const result=await api('/api/devices','POST',{name:values.name});setTimeout(()=>enrollment(result),0);}
 },device?`<button class="danger" data-action="delete-device" data-id="${esc(device.id)}">${icon('close')}Delete</button><button data-action="rotate-device" data-id="${esc(device.id)}">${icon('refresh')}Rotate token</button>`:'');
}
function toolEditor(tool){
 if(!state.capabilities.length){toast('Connect an agent first so its installed capabilities can be registered.','info');return;}
 formModal(tool?'Edit tool policy':'Add a tool policy',textField('name','MCP tool name',tool?.name??'')+selectField('agentToolId','Installed capability',state.capabilities.map(t=>[t.id,t.name]),tool?.agentToolId??state.capabilities[0].id)+`<label>Description<textarea name="description" required maxlength="8000">${esc(tool?.description??'')}</textarea></label>`+selectField('publicationMode','Availability',[['Auto','Automatic'],['Published','Published'],['Hidden','Hidden']],tool?.publicationMode??'Auto')+'<p class="small muted">Automatic follows the live Agent name/description/schema. Published can keep an explicit public name/description. Hidden blocks direct and generic gateway calls. Local consent rules cannot be weakened here.</p>',async v=>{
 await api('/api/admin/tools'+(tool?'/'+tool.id:''),tool?'PUT':'POST',{...v,publicationMode:v.publicationMode,revision:tool?.revision});toast('Tool policy saved. Connected stateful MCP clients are asked to refresh automatically.');
 },tool?`<button class="danger" data-action="delete-tool" data-id="${esc(tool.id)}">${icon('close')}Delete</button>`:'');
}
function userEditor(user){
 formModal(user?'Manage user':'Create user',textField('displayName','Display name',user?.displayName??'')+textField('email','Email',user?.email??'','email')+`<div class="field-row">${selectField('role','Role',[['user','User'],['admin','Administrator']],user?.role??'user')}${selectField('status','Status',[['pending','Pending approval'],['active','Active'],['disabled','Disabled']],user?.status??'active')}</div>`+textField('password',user?'New password (leave blank to keep current)':'Initial password','','password',!user)+'<p class="small muted">Updating an account revokes its existing MCP grants and disconnects its agents.</p>',async v=>{
 await api('/api/admin/users'+(user?'/'+user.id:''),user?'PUT':'POST',{...v,password:v.password||null});toast('Account saved.');
 },user?`<button class="danger" data-action="delete-user" data-id="${esc(user.id)}">${icon('close')}Delete</button>`:'');
}
async function confirmDelete(kind,id){
 if(!confirm(`Delete this ${kind}? This cannot be undone.`))return;
 await api(kind==='device'?`/api/devices/${id}`:`/api/admin/${kind}s/${id}`,'DELETE');$('#modal').close();toast(`${kind[0].toUpperCase()+kind.slice(1)} deleted.`);await loadPage();
}
function connectionHelp(){
 const endpoint=state.mcpEndpoint??location.origin+'/mcp';
 const clients=[['GitHub Copilot CLI','terminal',`copilot mcp add --transport http jarvis ${endpoint}`],
  ['Claude Code','terminal',`claude mcp add --transport http jarvis ${endpoint}`],
  ['VS Code · .vscode/mcp.json','folder',JSON.stringify({servers:{jarvis:{type:'http',url:endpoint}}})]];
 modal('Connect your MCP client',`<div class="modal-body"><p>Register this HTTPS endpoint in your MCP client. Choose OAuth and sign in. Select one computer or “All my enabled devices (current and future)”. With all devices enabled, name the computer in your prompt.</p>
  <div class="endpoint"><pre>${esc(endpoint)}</pre><button type="button" class="icon-btn ghost" data-action="copy-text" data-copy="${esc(endpoint)}" aria-label="Copy MCP endpoint" title="Copy">${icon('copy')}</button></div>
  <h3>Quick setup</h3><div class="snippets">${clients.map(([name,glyph,command])=>`<div class="snippet"><div class="snippet-head">${icon(glyph)}<b>${name}</b><button type="button" class="ghost small-btn" data-action="copy-text" data-copy="${esc(command)}" aria-label="Copy ${name} setup">${icon('copy')}Copy</button></div><code>${esc(command)}</code></div>`).join('')}
  <div class="snippet"><div class="snippet-head">${icon('chat')}<b>ChatGPT</b></div><p>Enable developer mode for connectors, add a custom connector with the endpoint above and choose OAuth.</p></div></div>
  <div class="notice info">${icon('info')}<span>Your administrator must allowlist the OAuth callback used by your client. Native clients such as GitHub Copilot and Claude Code use a loopback callback on 127.0.0.1. HTTPS and valid server certificates are required outside development.</span></div>
  <p>Connect the agent and locally arm control. New Agent capabilities are automatically discoverable; stateful clients receive tool-list refresh notifications and every session also has permanent live search/call fallback tools. Each sensitive action still follows local approval.</p></div>`);
}
function securityHelp(){
 modal('You remain in control.',`<div class="modal-body"><p>Three independent gates protect every remote action.</p>
  <div class="gate-grid"><div class="gate tone-violet">${icon('user')}<b>Active account</b><span>Disable an account or revoke its grants at any time.</span></div><div class="gate tone-cyan">${icon('key')}<b>Authorized devices</b><span>A client can use the enabled devices you authorize during sign-in.</span></div><div class="gate tone-green">${icon('lock')}<b>Locally armed agent</b><span>Auto or Published tools cannot bypass the agent’s consent prompts.</span></div></div>
  <h3>Pause from your computer</h3><p>Use the tray menu or <kbd>Ctrl</kbd> + <kbd>Alt</kbd> + <kbd>Pause</kbd>. Only Jarvis-owned command processes are terminated.</p>
  <div class="notice warn">${icon('alert')}<span>Terminal, browser and desktop tools can access resources beyond a project folder. Use a dedicated Windows account for sensitive work. Never authorize an unknown client.</span></div>
  <p>Revoke all MCP grants to force authorization again and disconnect your agents.</p></div>`,`<button class="danger" data-action="revoke">${icon('key')}Revoke my grants</button><button data-action="close-modal">Close</button>`);
}
function closeSidebar(){$('.sidebar')?.classList.remove('open');$('.menu-toggle')?.setAttribute('aria-expanded','false');}

/* ---------- Events ---------- */
document.addEventListener('submit',async event=>{
 if(event.target.id!=='auth-form')return;event.preventDefault();const form=event.target,button=$('button[type="submit"]',form);button.disabled=true;
 try{const data=Object.fromEntries(new FormData(form));if(form.dataset.register==='true'){const result=await api('/api/auth/register','POST',data);auth();toast(result.message);}else{await api('/api/auth/login','POST',data);await csrf();Object.assign(state,await api('/api/auth/session'));await workspace();}}catch(e){$('.form-error',form).textContent=e.message;}finally{button.disabled=false;}
});
document.addEventListener('input',event=>{if(event.target.id==='tool-search'){
 state.query=event.target.value;refreshToolResults();
}});
document.addEventListener('change',event=>{
 const input=event.target;
 if(input.id==='tool-policy-filter'){
  state.toolPolicy=input.value;refreshToolResults();return;
 }
 if(state.user?.role!=='admin' || state.bulkBusy)return;
 if(input.id==='select-all-tools'){
  for(const tool of visibleTools())if(input.checked)state.selectedTools.add(tool.id);else state.selectedTools.delete(tool.id);
 }else if(input.matches('input[data-tool-select]')){
  if(input.checked)state.selectedTools.add(input.dataset.toolSelect);else state.selectedTools.delete(input.dataset.toolSelect);
 }else return;
 syncToolSelection();
});
document.addEventListener('keydown',event=>{if(event.key==='Escape'&&$('.sidebar.open')){closeSidebar();$('.menu-toggle')?.focus();}});
$('#modal').addEventListener('cancel',event=>{if(state.bulkBusy)event.preventDefault();else pendingToolAvailability=null;});
document.addEventListener('click',async event=>{
 const button=event.target.closest('button');if(!button || state.bulkBusy)return;
 try{
  if(button.dataset.page){state.page=button.dataset.page;state.query='';state.toolPolicy='All';state.selectedTools.clear();closeSidebar();window.scrollTo(0,0);await loadPage();return;}
  const {action,id}=button.dataset;
  switch(action){
   case 'reload':location.reload();break;
   case 'menu':{const open=$('.sidebar').classList.toggle('open');$('.menu-toggle')?.setAttribute('aria-expanded',String(open));break;}
   case 'toggle-theme':toggleTheme();break;
   case 'toggle-password':{const input=button.closest('.password-field')?.querySelector('input');if(!input)break;const show=input.type==='password';input.type=show?'text':'password';button.setAttribute('aria-pressed',String(show));button.setAttribute('aria-label',show?'Hide password':'Show password');button.innerHTML=icon(show?'eyeOff':'eye');break;}
   case 'auth-switch':auth(button.dataset.register==='true');break;
   case 'close-modal':pendingToolAvailability=null;$('#modal').close();$('#modal-content').replaceChildren();break;
   case 'logout':await api('/api/auth/logout','POST',{});state.user=null;state.selectedTools.clear();pendingToolAvailability=null;state.page='overview';await csrf();auth();break;
   case 'add-device':deviceEditor();break;
   case 'edit-device':deviceEditor(state.devices.find(d=>d.id===id));break;
   case 'delete-device':await confirmDelete('device',id);break;
   case 'rotate-device':if(confirm('Rotate this device token and disconnect it now?')){const result=await api(`/api/devices/${id}/rotate`,'POST',{});enrollment(result);await loadPage();}break;
   case 'copy-enrollment':await copyText($('#enrollment-token').value,'Copied. Keep the token private.');break;
   case 'copy-input':{const input=button.closest('.copy-field')?.querySelector('input');if(input)await copyText(input.value);break;}
   case 'copy-text':await copyText(button.dataset.copy??'');break;
   case 'clear-tool-selection':state.selectedTools.clear();syncToolSelection();break;
   case 'bulk-auto-tools':reviewToolAvailability('Auto');break;
   case 'bulk-publish-tools':reviewToolAvailability('Published');break;
   case 'bulk-hide-tools':reviewToolAvailability('Hidden');break;
   case 'confirm-tool-availability':await applyToolAvailability();break;
   case 'add-tool':toolEditor();break;
   case 'import-tools':{const result=await api('/api/admin/tools/import','POST',{});toast(`${result.imported} added, ${result.updated} refreshed, ${result.removed} stale records removed.`);await loadPage();break;}
   case 'tool-detail':{const tool=state.tools.find(t=>t.id===id),admin=state.user.role==='admin';const details=admin?await api(`/api/admin/tools/${id}`):{tool,capability:tool};const category=categorySlug(tool.category);modal(esc(tool.name),`<div class="modal-body"><div class="tool-detail-head cat-${category}"><span class="tool-icon">${icon(categoryIcons[category]??'tools')}</span><div><p>${esc(tool.description)}</p><div class="button-row">${pill(tool.category)} ${pill(details.capability?.readOnly?'read-only':'mutating')}</div></div></div><h3>Input schema</h3><pre>${esc(JSON.stringify(details.capability?.inputSchema??{},null,2))}</pre></div>`,`${admin?`<button class="primary" data-action="edit-tool" data-id="${esc(id)}">${icon('sliders')}Edit tool</button>`:''}<button data-action="close-modal">Close</button>`);break;}
   case 'edit-tool':toolEditor(state.tools.find(t=>t.id===id));break;
   case 'delete-tool':await confirmDelete('tool',id);break;
   case 'add-user':userEditor();break;
   case 'edit-user':userEditor(state.users.find(u=>u.id===id));break;
   case 'delete-user':await confirmDelete('user',id);break;
   case 'connection-help':connectionHelp();break;
   case 'security':securityHelp();break;
   case 'revoke':if(confirm('Revoke your current grants, disconnect agents and sign out?')){await api('/api/auth/revoke','POST',{});$('#modal').close();state.user=null;state.selectedTools.clear();pendingToolAvailability=null;await csrf();auth();}break;
  }
 }catch(e){toast(e.message,'error');}
});
// Only refresh a stable visible overview; never destroy a form or the user's search cursor.
setInterval(()=>{if(state.user&&document.visibilityState==='visible'&&!$('#modal').open&&state.page==='overview')loadPage(true);},15000);
boot();
