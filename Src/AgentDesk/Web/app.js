'use strict';

/* ---------- 資料 ---------- */
// 鍵值與 C# 的 EmCli 對應
// resume 只用來顯示，真正的指令由 C# 的 CliLauncher 組
const CLI = {
  claude:      { name: 'Claude',      resume: id => id ? `claude --resume ${id}` : 'claude --continue',    canPick: true,  fresh: 'claude' },
  codex:       { name: 'Codex',       resume: id => `codex resume ${id ?? '--last'}`,                      canPick: true,  fresh: 'codex' },
  antigravity: { name: 'Antigravity', resume: id => id ? `agy --conversation ${id}` : 'agy --continue',    canPick: false, fresh: 'agy' },  // 沒有 resume 選單的啟動參數
};

// projects 為 null 表示還在掃描；順序由 C# 排好，最近使用的在最前面。
// 專案的 sessions 是每個用過的 CLI 最近的 session，第一個就是上次用的；cli = 目前選定要用的 CLI（預設等於 lastCli）
// mode：compact 精簡畫面、search 因打字而展開、full 完整清單
const S = { projects: null, failedClis: [], q: '', sel: 'hero', mode: 'compact' };
const all = () => S.projects ?? [];
const find = id => id === 'hero' ? heroProject() : all().find(p => p.id === id);

/* ---------- 小工具 ---------- */
const $ = s => document.querySelector(s);
const esc = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
const label = p => p.worktree ? `${p.name} › ${p.worktree}` : p.name;
// 沒在這個專案用過的 CLI 沒有東西可以接續，只能新開
const session = p => p.sessions.find(s => s.cli === p.cli);
const canResume = p => !!session(p);

const pad = n => String(n).padStart(2, '0');
const hhmm = d => `${pad(d.getHours())}:${pad(d.getMinutes())}`;
function when(iso) {
  const d = new Date(iso), now = new Date(), day = x => new Date(x.getFullYear(), x.getMonth(), x.getDate());
  const diff = Math.round((day(now) - day(d)) / 864e5);
  if (diff === 0) return '今天 ' + hhmm(d);
  if (diff === 1) return '昨天';
  const md = `${d.getMonth() + 1}/${d.getDate()}`;
  return d.getFullYear() === now.getFullYear() ? md : `${d.getFullYear()}/${md}`;
}
function fullTime(iso) {
  const d = new Date(iso);
  return `${d.getFullYear()}/${pad(d.getMonth() + 1)}/${pad(d.getDate())} ${hhmm(d)}`;
}

const svg = (d, s = 16) => `<svg width="${s}" height="${s}" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true">${d}</svg>`;
const I = {
  down: svg('<path d="m4 6 4 4 4-4"/>', 12),
  branch: svg('<circle cx="4.500" cy="3.500" r="1.500"/><circle cx="4.500" cy="12.500" r="1.500"/><circle cx="11.500" cy="5" r="1.500"/><path d="M4.500 5v6M11.500 6.500c0 2.500-7 1.500-7 4"/>', 14),
  folder: svg('<path d="M1.500 4v8.500h13v-7h-6.500l-1.500-2h-5z"/>'),
  warn: svg('<path d="M8 2 14.500 13.500h-13zM8 6.500v3M8 11.700v.1"/>', 14),
};

function pathHtml(path, suffix = '') {
  const i = path.lastIndexOf('\\');
  return `<span class="path" title="${esc(path)}"><span class="head">${esc(path.slice(0, i))}</span><span class="tail">${esc(path.slice(i) + suffix)}</span></span>`;
}

/* ---------- 查詢 ---------- */
function matches(p) {
  const hay = `${label(p)} ${p.path}`.toLowerCase();
  return S.q.toLowerCase().split(/\s+/).every(w => hay.includes(w));
}
// 最後用過、而且資料夾還在的專案
const heroProject = () => all().find(p => !p.isMissing);
// 目前畫面上可以選的項目：「接續上次」在搜尋畫面不會出現，其他專案在精簡畫面不會出現
const order = () => [
  ...(S.mode !== 'search' && heroProject() ? ['hero'] : []),
  ...(S.mode !== 'compact' ? all().filter(matches).map(p => p.id) : []),
];

/* ---------- 畫面 ---------- */
const cliTab = (p, key, tab, tag = 'button') => tag === 'button'
  ? `<button class="cli cli-${p.cli}" data-act="cli" data-id="${key}" data-k="${key}:cli" tabindex="${tab}" aria-haspopup="menu" title="換成別的 CLI" aria-label="${CLI[p.cli].name}，換成別的 CLI">${CLI[p.cli].name}${I.down}</button>`
  : `<span class="cli cli-${p.cli}">${CLI[p.cli].name}</span>`;

function renderHero() {
  const p = heroProject(), el = $('#hero');
  el.hidden = !p || S.mode !== 'full';
  if (el.hidden) { el.innerHTML = ''; return; }
  const sel = S.sel === 'hero', c = CLI[p.cli], b = (act, cls, text, extra = '') =>
    `<button class="btn ${cls}" data-act="${act}" data-id="hero" data-k="hero:${act}" ${extra}>${text}</button>`;
  const title = session(p)?.title, main = 'go ' + (sel ? 'solid' : 'outline'), enter = sel ? '<kbd>Enter</kbd>' : '', popup = 'aria-haspopup="menu"';
  el.innerHTML = `
  <section class="hero term cli-${p.cli} ${sel ? 'sel' : ''}" id="row-hero" data-row="hero" aria-label="接續上次">
    <div class="strip">${cliTab(p, 'hero', 0)}<h1>接續上次</h1><time title="${fullTime(p.sessions[0].lastUsed)}">${when(p.sessions[0].lastUsed)}</time></div>
    <div class="hero-body">
      <div class="hero-id">
        <div class="hero-name">${esc(label(p))}</div>
        <div class="hero-session">${p.cli !== p.lastCli ? `改用 ${c.name}（上次用 ${CLI[p.lastCli].name}）` : ''}${title ? `<b title="${esc(title)}">${esc(title)}</b>` : canResume(p) ? '無標題的 session' : ''}</div>
      </div>
      <div class="hero-act">
        ${canResume(p)
          ? b('resume', main, '接續' + enter) + (c.canPick ? b('pick', '', '歷史對話') : '') + b('new', '', '新開' + I.down, popup)
          : b('new', main, '新開' + enter + I.down, popup)}
        ${b('open', 'icon', I.folder, 'title="開啟目錄" aria-label="開啟目錄"')}
      </div>
    </div>
    <div class="prompt">${pathHtml(p.path, '>')}<span class="cmd" title="啟動時會加上跳過權限確認的參數">${canResume(p) ? c.resume(session(p).id) : c.fresh}</span></div>
  </section>`;
}

// 精簡畫面的那一行；沒有可以接續的專案時要說明原因
function renderLast() {
  const p = heroProject(), el = $('#last');
  el.hidden = S.mode !== 'compact';
  if (el.hidden) { el.innerHTML = ''; return; }
  if (!p) {
    el.innerHTML = `<span class="msg">${!S.projects ? '正在讀取 CLI 的記錄…'
      : S.projects.length ? '沒有可以接續的專案：用過的資料夾都找不到了。'
      : S.failedClis.length ? '沒有讀到任何專案。'
      : '還沒有任何專案。用過 Claude、Codex 或 Antigravity 之後會自動出現在這裡。'}</span>`;
    return;
  }
  // 標題跟專案同名時不重複顯示
  const title = session(p)?.title, time = p.sessions[0].lastUsed;
  el.innerHTML = `${cliTab(p, 'hero', -1, 'span')}
    <div class="id"><b title="${esc(p.path)}">${esc(label(p))}</b>
      <div class="sub">${title && title !== p.name ? `<span class="title" title="${esc(title)}">${esc(title)}</span><span>·</span>` : ''}<span title="${fullTime(time)}">上次使用 ${when(time)}</span></div></div>
    <button class="btn solid" data-act="resume" data-id="hero" data-k="hero:resume">${canResume(p) ? '接續' : '新開'}<kbd>Enter</kbd></button>
    <button class="btn icon" data-act="open" data-id="hero" data-k="hero:open" title="開啟目錄" aria-label="開啟目錄">${I.folder}</button>`;
}

function rowHtml(p) {
  const sel = S.sel === p.id, tab = sel ? 0 : -1, c = CLI[p.cli], main = sel ? 'solid' : 'outline';
  const b = (act, cls, text, extra = '') => `<button class="btn ${cls}" data-act="${act}" data-id="${p.id}" data-k="${p.id}:${act}" tabindex="${tab}" ${extra}>${text}</button>`;

  const name = `<div class="name" title="${esc(label(p))}"><b>${esc(p.name)}</b>${p.worktree ? `<span class="wt" title="worktree：${esc(p.worktree)}">${I.branch}<span>${esc(p.worktree)}</span></span>` : ''}</div>`;

  let title, sub = when(p.sessions[0].lastUsed), acts = '';
  if (p.isMissing) {
    title = `<div class="title">${I.warn}找不到資料夾</div>`;
  } else {
    const s = session(p);
    title = !s ? `<div class="title">改用 ${c.name}</div>`
      : s.title ? `<div class="title" title="${esc(s.title)}">${esc(s.title)}</div>` : '<div class="title none">無標題</div>';
    if (p.cli !== p.lastCli) sub = `上次用 ${CLI[p.lastCli].name}，${sub}`;
    acts = (canResume(p) ? b('resume', 'go ' + main, '接續') + (c.canPick ? b('pick', 'pick', '歷史對話') : '') : '')
      + b('new', 'new ' + (canResume(p) ? '' : main), '新開' + I.down, 'aria-haspopup="menu"')
      + b('open', 'icon', I.folder, `title="開啟目錄" aria-label="開啟 ${esc(label(p))} 的目錄"`);
  }
  return `<div class="row ${sel ? 'sel' : ''} ${p.isMissing ? 'gone' : ''}" role="row" id="row-${p.id}" data-row="${p.id}" aria-selected="${sel}">
    <div class="c-cli" role="gridcell">${cliTab(p, p.id, tab, p.isMissing ? 'span' : 'button')}</div>
    <div class="c-id" role="gridcell">${name}<div class="sub">${pathHtml(p.path)}</div></div>
    <div class="c-sess" role="gridcell">${title}<div class="sub" title="${fullTime(p.sessions[0].lastUsed)}">${sub}</div></div>
    <div class="c-act" role="gridcell">${acts}</div></div>`;
}

function renderList() {
  const el = $('#list'), isEmpty = S.projects?.length === 0;
  el.classList.toggle('empty', isEmpty);
  if (!S.projects) {
    el.innerHTML = '<div class="blank"><p>正在讀取 CLI 的記錄…</p></div>';
  } else if (isEmpty) {
    el.innerHTML = `<div class="blank first"><div class="tabs">${Object.keys(CLI).map(k => `<span class="cli cli-${k}">${CLI[k].name}</span>`).join('')}</div>
      <strong>${S.failedClis.length ? '沒有讀到任何專案' : '還沒有任何專案'}</strong>
      <p>在專案資料夾裡用過 Claude、Codex 或 Antigravity 之後，專案會自動出現在這裡。</p></div>`;
  } else {
    const hit = all().filter(matches);
    el.innerHTML = hit.length
      ? `<h2>${S.mode === 'search' ? '搜尋結果' : '最近'}</h2>` + hit.map(rowHtml).join('')
      : `<div class="blank"><strong>找不到符合「${esc(S.q)}」的專案</strong><p>名稱和路徑都比對過了，換個關鍵字試試。</p><button class="btn outline" data-act="clear">清除搜尋</button></div>`;
  }
}

// 搜尋中 Enter 應該打開搜尋結果，不是「接續上次」；沒有結果時也不可以誤開
function defaultSel() {
  const ord = order(), rows = ord.filter(id => id !== 'hero');
  return (S.q ? rows.find(id => !find(id).isMissing) ?? rows[0] : ord[0]) ?? null;
}

function render({ scroll = false } = {}) {
  const ord = order();
  if (!ord.includes(S.sel)) S.sel = defaultSel();
  const key = document.activeElement?.dataset?.k;
  document.body.dataset.mode = S.mode;
  renderHero(); renderLast(); renderList();
  const isExpanded = S.mode !== 'compact', t = $('#toggle');
  t.innerHTML = (isExpanded ? '縮回' : '全部專案') + I.down;
  t.title = isExpanded ? '縮回精簡畫面（Esc）' : '展開全部專案（↓）';
  t.setAttribute('aria-expanded', isExpanded);
  $('#clear').hidden = !S.q;
  const q = $('#q');
  S.sel ? q.setAttribute('aria-activedescendant', 'row-' + S.sel) : q.removeAttribute('aria-activedescendant');
  // 重畫後把焦點還給同一顆按鈕；按鈕不在了就回搜尋框
  if (key && !document.activeElement?.dataset?.k) (document.querySelector(`[data-k="${key}"]`) || q).focus({ preventScroll: true });
  if (scroll) {
    if (S.sel === ord.find(id => id !== 'hero')) $('#list').scrollTop = 0;
    else document.getElementById('row-' + S.sel)?.scrollIntoView({ block: 'nearest' });
  }
  syncWindow();
}

// 把目前模式與精簡畫面需要的高度告訴外殼，由它改變視窗大小
let sentHeight = 0, sentExpanded = false;
function syncWindow() {
  const isExpanded = S.mode !== 'compact';
  if (!isExpanded) {
    const height = Math.ceil($('#app').getBoundingClientRect().height + $('#toasts').getBoundingClientRect().height);
    if (height !== sentHeight) chrome.webview.postMessage({ type: 'compactHeight', height: sentHeight = height });
  }
  if (isExpanded !== sentExpanded) chrome.webview.postMessage({ type: 'expanded', value: sentExpanded = isExpanded });
}
function setMode(mode) {
  S.mode = mode;
  if (mode === 'compact') { S.sel = 'hero'; closeToast(); }
  render();
}

/* ---------- 提示 ---------- */
let toastTimer;
function note(text, isError = false) {
  clearTimeout(toastTimer);
  $('#toasts').innerHTML = `<div class="toast term"${isError ? ' role="alert"' : ''}><span>${esc(text)}</span><button class="btn" data-act="toast-close">關閉</button></div>`;
  if (!isError) toastTimer = setTimeout(closeToast, 4000);      // 錯誤留到使用者關掉或做別的事
  if (S.sel !== 'hero') document.getElementById('row-' + S.sel)?.scrollIntoView({ block: 'nearest' });
}
function closeToast() { clearTimeout(toastTimer); $('#toasts').innerHTML = ''; }

/* ---------- 動作 ---------- */
// 交給外殼開 Windows Terminal 新分頁；等它回覆 launched 之前不再送，避免連按開出兩個
let isLaunching = false;
function launch(p, action, cli = p.cli) {
  if (p.isMissing) return note(`無法啟動：找不到 ${label(p)} 的資料夾`, true);
  if (isLaunching) return;
  isLaunching = true;
  closeToast();
  chrome.webview.postMessage({ type: 'launch', cli, action, path: p.path, sessionId: action === 'resume' ? session(p).id : null });
}
function primary(id) {
  const p = find(id);
  if (!p) return;
  if (!p.isMissing && !canResume(p)) {
    if (S.mode === 'compact') return setMode('full');   // 精簡畫面放不下選單，展開後再選
    return openNewMenu(id);
  }
  launch(p, 'resume');
}
const swatch = k => `<span class="swatch cli-${k}"></span>`;
const trigger = (id, act) => document.querySelector(`[data-k="${id}:${act}"]`);

function openNewMenu(id) {
  const p = find(id);
  openMenu(trigger(id, 'new'), '用哪個 CLI 開新的 session', Object.keys(CLI).map(k => ({
    html: `${swatch(k)}${CLI[k].name}<span class="note code">${CLI[k].fresh}</span>`, run: () => launch(p, 'new', k),
  })), p.cli);
}

const actions = {
  resume: (p, id) => primary(id),
  pick: p => launch(p, 'pick'),
  open: p => chrome.webview.postMessage({ type: 'openFolder', path: p.path }),
  new: (p, id) => openNewMenu(id),
  cli: (p, id) => openMenu(trigger(id, 'cli'), '這個專案改用', Object.keys(CLI).map(k => ({
    html: `${swatch(k)}${CLI[k].name}${k === p.lastCli ? '<span class="note">上次使用</span>' : ''}`, checked: k === p.cli,
    run: () => { p.cli = k; render(); },
  })), p.cli),
  clear: () => { setQuery(''); $('#q').focus(); },
  toggle: () => {
    if (S.mode === 'compact') setMode('full');
    else { S.q = $('#q').value = ''; setMode('compact'); }
    $('#q').focus();
  },
  'toast-close': closeToast,
};

function setQuery(v) {
  S.q = v.trim();
  if ($('#q').value.trim() !== S.q) $('#q').value = v;
  // 因打字才展開的，清空就縮回；自己展開的維持展開
  if (S.q && S.mode === 'compact') S.mode = 'search';
  else if (!S.q && S.mode === 'search') { S.mode = 'compact'; closeToast(); }
  S.sel = defaultSel();
  render({ scroll: true });
}

/* ---------- 選單 ---------- */
let menuItems = null, menuFrom = null, menuTop = 0;
function openMenu(anchor, heading, items, focusCli) {
  closeMenu();
  const m = $('#menu');
  menuItems = items; menuFrom = anchor.dataset.k;
  m.innerHTML = `<p>${heading}</p>` + items.map((it, i) =>
    `<button role="${it.checked === undefined ? 'menuitem' : 'menuitemradio'}" ${it.checked === undefined ? '' : `aria-checked="${it.checked}"`} data-i="${i}">${it.html}</button>`).join('');
  m.hidden = false;
  const a = anchor.getBoundingClientRect(), r = m.getBoundingClientRect();
  menuTop = a.top;
  m.style.left = Math.max(8, Math.min(a.left, innerWidth - r.width - 8)) + 'px';
  m.style.top = (a.bottom + 4 + r.height > innerHeight - 8 ? Math.max(8, a.top - r.height - 4) : a.bottom + 4) + 'px';
  m.querySelectorAll('button')[Object.keys(CLI).indexOf(focusCli)].focus();
}
function closeMenu(refocus) {
  if (!menuItems) return;
  menuItems = null; $('#menu').hidden = true;
  if (refocus) (document.querySelector(`[data-k="${menuFrom}"]`) || $('#q')).focus({ preventScroll: true });
}
$('#menu').addEventListener('click', e => {
  const b = e.target.closest('button'); if (!b) return;
  const it = menuItems[b.dataset.i];
  closeMenu(true); it.run();
});
$('#menu').addEventListener('keydown', e => {
  e.stopPropagation();
  const bs = [...$('#menu').querySelectorAll('button')], i = bs.indexOf(document.activeElement);
  const to = { ArrowDown: (i + 1) % bs.length, ArrowUp: (i - 1 + bs.length) % bs.length, Home: 0, End: bs.length - 1 }[e.key];
  if (to !== undefined) { e.preventDefault(); bs[to].focus(); }
  else if (e.key === 'Escape' || e.key === 'Tab') { e.preventDefault(); closeMenu(true); }
});
document.addEventListener('pointerdown', e => { if (menuItems && !e.target.closest('#menu')) closeMenu(); });
addEventListener('resize', () => closeMenu());
// 精簡畫面的內容高度變了（出現提示、文字折行），視窗要跟著變
const observer = new ResizeObserver(syncWindow);
observer.observe($('#app')); observer.observe($('#toasts'));
// scroll 事件會晚一拍才到，按鈕真的移動了才關選單
$('#list').addEventListener('scroll', () => {
  const a = menuItems && document.querySelector(`[data-k="${menuFrom}"]`);
  if (a && Math.abs(a.getBoundingClientRect().top - menuTop) > 2) closeMenu();
});

/* ---------- 滑鼠 ---------- */
document.addEventListener('click', e => {
  if (e.target.closest('#menu')) return;
  const btn = e.target.closest('[data-act]'), row = e.target.closest('[data-row]');
  if (row && S.sel !== row.dataset.row) { S.sel = row.dataset.row; render(); }
  if (btn) return actions[btn.dataset.act](find(btn.dataset.id), btn.dataset.id);
  if (!e.target.closest('input') && !getSelection().toString()) $('#q').focus({ preventScroll: true });
});
// 按下時就重畫會讓 click 落空，所以選取在 click 才處理；雙擊整列等於接續
document.addEventListener('dblclick', e => {
  const row = e.target.closest('[data-row]');
  if (row && !e.target.closest('button, input')) primary(row.dataset.row);
});

/* ---------- 鍵盤 ---------- */
// 焦點平常就在搜尋框，所以注音等輸入法直接打字也能從第一個鍵開始組字
// 組字途中不搜尋：注音符號一定找不到東西，也避免視窗在組字時改變大小
$('#q').addEventListener('input', e => { if (!e.isComposing) setQuery(e.target.value); });
$('#q').addEventListener('compositionend', e => setQuery(e.target.value));
document.addEventListener('keydown', e => {
  if (e.isComposing) return;
  const q = $('#q');
  if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
    e.preventDefault();
    if (S.mode === 'compact') { if (e.key === 'ArrowDown') { setMode('full'); q.focus(); } return; }
    const ord = order(); if (!ord.length) return;
    const i = ord.indexOf(S.sel);
    if (S.sel === null && S.q) return;
    S.sel = ord[Math.max(0, Math.min(ord.length - 1, i + (e.key === 'ArrowDown' ? 1 : -1)))];
    q.focus({ preventScroll: true });
    render({ scroll: true });
  } else if (e.key === 'Enter') {
    if (e.target.closest?.('button, .options')) return;      // 焦點在按鈕上就按那顆按鈕
    e.preventDefault();
    if (!e.repeat && S.sel) primary(S.sel);
  } else if (e.key === 'Escape') {
    e.preventDefault();
    if (S.q || q.value) actions.clear();
    else { setMode('compact'); q.focus(); }
  } else if (e.key.length === 1 && e.key !== ' ' && !e.ctrlKey && !e.altKey && !e.metaKey && e.target !== q) {
    q.focus();                                     // 這個字會直接打進搜尋框
  }
});

// 勾選項的 id 就是傳給外殼的訊息種類
$('.options').addEventListener('change', e => {
  chrome.webview.postMessage({ type: e.target.id, value: e.target.checked });
  $('#q').focus();
});

/* ---------- 與 C# 外殼溝通 ---------- */
// 重新掃描時沿用同一個物件與 id：正在打的字、選取、選好的 CLI 與開著的選單都不受影響
let lastId = 0;
function updateProjects(projects, failedClis) {
  const old = new Map(all().map(p => [p.path.toLowerCase(), p]));
  S.projects = projects.map(n => {
    const o = old.get(n.path.toLowerCase()) ?? { id: 'p' + ++lastId }, lastCli = n.sessions[0].cli;
    return Object.assign(o, n, { lastCli, cli: o.cli && o.cli !== o.lastCli ? o.cli : lastCli });
  });
  S.failedClis = failedClis;
  const alert = $('#alert');
  alert.hidden = !failedClis.length;
  alert.innerHTML = `${I.warn}<span>讀不到 ${failedClis.map(k => CLI[k].name).join('、')} 的記錄，只有用它開過的專案不會出現在清單裡。原因記在 %LOCALAPPDATA%\\MCW\\AgentDesk\\Log。</span>`;
  render();
}

const onMessage = {
  projects: m => updateProjects(m.projects, m.failedClis),
  settings: m => { for (const id of ['minimizeAfterLaunch', 'alwaysOnTop']) $('#' + id).checked = m[id]; },
  // 從系統匣叫出：回到剛開啟的樣子
  reset: () => { closeMenu(); S.q = $('#q').value = ''; $('#list').scrollTop = 0; setMode('compact'); $('#q').focus(); },
  // 使用者直接拉高或最大化視窗
  expand: () => { sentExpanded = true; if (S.mode === 'compact') setMode('full'); },
  launched: m => { isLaunching = false; m.error ? note(m.error, true) : note('已在 Windows Terminal 開新分頁'); },
  error: m => note(m.text, true),
};
chrome.webview.addEventListener('message', e => onMessage[e.data.type](e.data));

// 標題列要跟網頁背景同色，顏色以 CSS 為準
const darkQuery = matchMedia('(prefers-color-scheme: dark)');
function syncTheme() {
  const background = getComputedStyle(document.body).backgroundColor.match(/\d+/g).slice(0, 3).map(Number);
  chrome.webview.postMessage({ type: 'theme', background, isDark: darkQuery.matches });
}
darkQuery.addEventListener('change', syncTheme);

syncTheme();
render();
$('#q').focus();
chrome.webview.postMessage({ type: 'ready' });
