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
// 手動加入、還沒用過 CLI 的專案，sessions 是空的，lastCli 是 null
// mode：compact 精簡畫面、search 因打字而展開、full 完整清單
// renaming：正在改名的專案 id
// filter：只看用過這個 CLI 的專案，null 表示全部
const S = { projects: null, failedClis: [], q: '', filter: null, sel: 'hero', mode: 'compact', renaming: null, showHidden: false, settings: null, isRecording: false };
// 開新 session 的面板：items 是外殼送來的候選路徑（null 表示還沒送來），sel 是選到第幾個，cli 是要用的 CLI
// pick：選到已在清單的路徑後進入第二步，{ p: 那個專案, sel: 0 接續上次／1 開新對話 }，null 表示在第一步
const NP = { isOpen: false, items: null, sel: 0, cli: 'claude', pick: null };
// 執行中的 session：items 由外殼每隔一兩秒送來（有變化才送），已排好順序：等你、運作中、狀態不明，同組等最久的在前
// isOpen 是「執行中」畫面開著；selId 是選到的那個 session 的 id，列表重排時選取跟著 session 走
const RUN = { items: [], isOpen: false, selId: null };
const all = () => S.projects ?? [];
const find = id => id === 'hero' ? heroProject() : all().find(p => p.id === id);

/* ---------- 小工具 ---------- */
const $ = s => document.querySelector(s);
const esc = s => String(s).replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
const defaultName = p => p.worktree ? `${p.name} › ${p.worktree}` : p.name;
const label = p => p.alias || defaultName(p);
const hasSession = p => p.sessions.length > 0;
// 沒在這個專案用過的 CLI 沒有東西可以接續，只能新開
const session = p => p.sessions.find(s => s.cli === p.cli);
const canResume = p => !!session(p);
const defaultCli = p => p.lastCli ?? 'claude';
const activeTime = p => hasSession(p) ? p.sessions[0].lastUsed : p.addedAt;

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
  dots: svg('<g fill="currentColor" stroke="none"><circle cx="3.500" cy="8" r="1.300"/><circle cx="8" cy="8" r="1.300"/><circle cx="12.500" cy="8" r="1.300"/></g>'),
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
  const hay = `${label(p)} ${defaultName(p)} ${p.path}`.toLowerCase();
  return S.q.toLowerCase().split(/\s+/).every(w => hay.includes(w));
}
// 最後用過、而且真的能接續的專案
const hasCli = (p, k) => !k || p.sessions.some(s => s.cli === k);
// 篩選時，清單上的專案當作只用過那個 CLI：標題、時間與「接續」都是它的。這是唯讀的複本，要改資料請用 find
const inList = p => S.filter ? { ...p, cli: S.filter, lastCli: S.filter, sessions: p.sessions.filter(s => s.cli === S.filter) } : p;
const findShown = id => { const p = find(id); return p && id !== 'hero' ? inList(p) : p; };
const heroProject = () => all().find(p => !p.isHidden && !p.isMissing && hasSession(p));
function groups() {
  const hit = all().filter(p => matches(p) && hasCli(p, S.filter)).map(inList);
  if (S.filter) hit.sort((a, b) => new Date(activeTime(b)) - new Date(activeTime(a)));      // C# 排的是所有 CLI 的最後使用時間
  const shown = hit.filter(p => !p.isHidden);
  return { pinned: shown.filter(p => p.isPinned), recent: shown.filter(p => !p.isPinned), hidden: hit.filter(p => p.isHidden) };
}
// 目前畫面上可以選的項目：「接續上次」在搜尋畫面不會出現，其他專案在精簡畫面不會出現
function order() {
  const g = groups();
  return [
    ...(S.mode !== 'search' && heroProject() ? ['hero'] : []),
    ...(S.mode !== 'compact' ? [...g.pinned, ...g.recent].map(p => p.id) : []),
  ];
}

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

function noHeroText() {
  const shown = all().filter(p => !p.isHidden);
  return !S.projects ? '正在讀取 CLI 的記錄…'
    : !S.projects.length ? (S.failedClis.length ? '沒有讀到任何專案。' : '還沒有任何專案。用過 Claude、Codex 或 Antigravity 之後會自動出現在這裡。')
    : !shown.length ? '所有專案都已隱藏。按 ↓ 展開後，可以從清單最下面找回來。'
    : shown.every(p => p.isMissing) ? '沒有可以接續的專案：清單上的資料夾都找不到了。'
    : '沒有可以接續的專案：加入的資料夾還沒用過 CLI。按 ↓ 展開後可以新開。';
}

// 精簡畫面的那一行；沒有可以接續的專案時要說明原因
function renderLast() {
  const p = heroProject(), el = $('#last');
  el.hidden = S.mode !== 'compact' || NP.isOpen || RUN.isOpen;      // 開新 session 或執行中的面板開著時讓位
  if (el.hidden) { el.innerHTML = ''; return; }
  if (!p) {
    el.innerHTML = `<span class="msg">${noHeroText()}</span>`;
    return;
  }
  // 標題跟專案同名時不重複顯示
  const title = session(p)?.title, time = p.sessions[0].lastUsed;
  el.innerHTML = `${cliTab(p, 'hero', -1, 'span')}
    <div class="id"><b title="${esc(p.path)}">${esc(label(p))}</b>
      <div class="sub">${title && title !== (p.alias || p.name) ? `<span class="title" title="${esc(title)}">${esc(title)}</span><span>·</span>` : ''}<span title="${fullTime(time)}">上次使用 ${when(time)}</span></div></div>
    <button class="btn solid" data-act="resume" data-id="hero" data-k="hero:resume">${canResume(p) ? '接續' : '新開'}<kbd>Enter</kbd></button>
    <button class="btn icon" data-act="open" data-id="hero" data-k="hero:open" title="開啟目錄" aria-label="開啟目錄">${I.folder}</button>`;
}

// 鍵值與 C# 的 EmPathSource 對應，順序由外殼決定（檔案總管在前）
const SOURCE = { explorer: '📂 檔案總管', clipboard: '📋 剪貼簿' };
// 隱藏的專案不算：要走加入資料夾的流程讓它回到清單
const listed = path => all().find(p => !p.isHidden && p.path.toLowerCase() === path.toLowerCase());
// 第二步一律用面板選的 CLI，比照依 CLI 篩選時的做法換掉專案的 cli。
// 叫出時會重新掃描，清單可能在第二步途中更新，所以每次用路徑重找
const pickProject = () => ({ ...(listed(NP.pick.p.path) ?? NP.pick.p), cli: NP.cli });

function renderNew() {
  const el = $('#newpanel'), items = NP.items;
  el.hidden = !NP.isOpen;
  if (el.hidden) { el.innerHTML = ''; return; }
  if (NP.pick) return renderPick(el);
  el.innerHTML = `<div class="np-head"><h2>開新 session</h2><span class="np-cli">◀<span class="cli cli-${NP.cli}">${CLI[NP.cli].name}</span>▶</span></div>
    <div class="np-list" role="listbox" aria-label="候選路徑">${!items ? '<p class="msg">正在讀取檔案總管與剪貼簿…</p>' : !items.length ? '<p class="msg">沒有可用的路徑</p>'
      : items.map((it, i) => `<div class="np-row ${i === NP.sel ? 'sel' : ''}" role="option" aria-selected="${i === NP.sel}" data-np="${i}">
        <span class="np-num">${i + 1}</span><span class="np-src">${SOURCE[it.source]}</span>${pathHtml(it.path)}${listed(it.path) ? '<span class="np-tag">已在清單</span>' : ''}</div>`).join('')}</div>
    <div class="np-foot"><div class="np-keys" aria-hidden="true"><span><kbd>Enter</kbd>開啟</span><span><kbd>↑</kbd><kbd>↓</kbd>換路徑</span><span><kbd>←</kbd><kbd>→</kbd>換 CLI</span><span><kbd>Esc</kbd>取消</span></div>
      ${items?.length ? '<button class="btn solid" data-act="npOpen" tabindex="-1">開啟</button>' : ''}</div>`;
}

// 第二步：路徑已在清單時，選接續上次或開新對話。這個 CLI 沒在專案用過就不能接續
function renderPick(el) {
  const p = pickProject(), s = session(p), c = CLI[p.cli];
  const opts = [
    { text: '接續上次', note: s ? esc(s.title || '無標題的 session') + ` · ${when(s.lastUsed)}` : `${c.name} 還沒在這個專案用過`, isOff: !s },
    { text: '開新對話', note: '', isOff: false },
  ];
  el.innerHTML = `<div class="np-head"><h2>${esc(label(p))}</h2><span class="np-cli"><span class="cli cli-${p.cli}">${c.name}</span></span></div>
    <div class="np-list" role="listbox" aria-label="要接續還是開新對話">${opts.map((o, i) => `<div class="np-row ${i === NP.pick.sel ? 'sel' : ''}" role="option"
      aria-selected="${i === NP.pick.sel}" aria-disabled="${o.isOff}" data-pick="${i}"><span class="np-num">${i + 1}</span><span>${o.text}</span><span class="np-note">${o.note}</span></div>`).join('')}</div>
    <div class="np-foot"><div class="np-keys" aria-hidden="true"><span><kbd>Enter</kbd>確定</span><span><kbd>↑</kbd><kbd>↓</kbd>選擇</span><span><kbd>Esc</kbd>返回</span></div>
      <button class="btn solid" data-act="npOpen" tabindex="-1">確定</button></div>`;
}

// 鍵值與 C# 的 EmRunStatus 對應。符號沿用 Claude 分頁標題的寫法；✳ 後面加 U+FE0E，否則會畫成彩色 emoji
const RUN_STATUS = {
  idle:    { mark: '✳\uFE0E', text: '等你', dot: '有 session 在等你回覆' },
  busy:    { mark: '◐', text: '運作', dot: '有 session 正在運作' },
  unknown: { mark: '◌', text: '已開', dot: '有 session 在執行，狀態不明' },
};
const samePath = (a, b) => a.toLowerCase() === b.toLowerCase();
// 清單有別名就用別名，不在清單（例如暫存目錄）就用資料夾名稱
const runName = r => { const p = all().find(x => samePath(x.path, r.path)); return p ? label(p) : r.path.slice(r.path.lastIndexOf('\\') + 1) || r.path; };
const runIndex = () => Math.max(0, RUN.items.findIndex(r => r.id === RUN.selId));
function elapsed(iso) {
  const m = Math.max(0, Math.floor((Date.now() - new Date(iso)) / 6e4));
  return m < 1 ? '不到 1 分' : m < 60 ? `${m} 分` : m < 1440 ? `${Math.floor(m / 60)} 小時${m % 60 ? ` ${m % 60} 分` : ''}` : `${Math.floor(m / 1440)} 天`;
}
// 同一個專案有好幾個 session 時取排最前面的，也就是有在等你就顯示等你
function runDot(p) {
  const s = RUN.items.find(r => samePath(r.path, p.path))?.status;
  return s ? `<span class="run-dot ${s}" title="${RUN_STATUS[s].dot}"></span>` : '';
}

// 搜尋列下方的一行；沒有執行中的 session 時整行藏起來，不佔精簡畫面的高度
function renderRunbar() {
  const el = $('#runbar'), n = s => RUN.items.filter(r => r.status === s).length;
  el.hidden = !RUN.items.length || RUN.isOpen;
  el.innerHTML = el.hidden ? '' : `<span>${RUN_STATUS.busy.mark} ${n('busy')} 運作中</span><span>${RUN_STATUS.idle.mark} ${n('idle')} 等你</span>${n('unknown') ? `<span>${RUN_STATUS.unknown.mark} ${n('unknown')} 狀態不明</span>` : ''}<span class="go">執行中 ▸</span>`;
}

function renderRun() {
  const el = $('#runpanel'), items = RUN.items, sel = runIndex();
  el.hidden = !RUN.isOpen;
  if (el.hidden) { el.innerHTML = ''; return; }
  el.innerHTML = `<div class="np-head"><h2>執行中的 session</h2></div>
    <div class="np-list rp-list" role="listbox" aria-label="執行中的 session">${!items.length ? '<p class="msg">沒有執行中的 session</p>'
      : items.map((r, i) => `<div class="np-row ${r.status} ${i === sel ? 'sel' : ''}" role="option" aria-selected="${i === sel}" aria-disabled="${!r.canFocus}" data-run="${i}"
        title="${r.canFocus ? esc(r.path) : '不是在 Windows Terminal 裡執行，無法切換過去'}"><span class="rp-mark">${RUN_STATUS[r.status].mark}</span><span class="cli cli-${r.cli}">${CLI[r.cli].name}</span>
        <b class="rp-name">${esc(runName(r))}</b><span class="np-note">${esc(r.title)}</span><span class="rp-time">${RUN_STATUS[r.status].text} ${elapsed(r.since)}</span></div>`).join('')}</div>
    <div class="np-foot"><div class="np-keys" aria-hidden="true"><span><kbd>Enter</kbd>或點兩下　切換過去</span><span><kbd>↑</kbd><kbd>↓</kbd>選擇</span><span><kbd>Esc</kbd>返回</span></div></div>`;
}

const MISSING = `<div class="title">${I.warn}找不到資料夾</div>`, NO_SESSION = '<div class="title none">還沒有 session</div>';
// 加入時間只寫到日期，窄視窗才放得下
const activeText = p => hasSession(p) ? when(activeTime(p)) : when(activeTime(p)).split(' ')[0] + '加入';

function rowHtml(p) {
  const sel = S.sel === p.id, tab = sel ? 0 : -1, c = CLI[p.cli], main = sel ? 'solid' : 'outline';
  const b = (act, cls, text, extra = '') => `<button class="btn ${cls}" data-act="${act}" data-id="${p.id}" data-k="${p.id}:${act}" tabindex="${tab}" ${extra}>${text}</button>`;

  const name = S.renaming === p.id
    ? `<input class="rename" id="rename" value="${esc(label(p))}" placeholder="${esc(defaultName(p))}" aria-label="顯示名稱，留空會還原成 ${esc(defaultName(p))}" autocomplete="off" spellcheck="false">`
    : `<div class="name" title="${esc(label(p))}">${runDot(p)}<b>${esc(p.alias || p.name)}</b>${p.worktree && !p.alias ? `<span class="wt" title="worktree：${esc(p.worktree)}">${I.branch}<span>${esc(p.worktree)}</span></span>` : ''}</div>`;

  let title, sub = activeText(p), acts = '';
  if (p.isMissing) {
    title = MISSING;
  } else {
    const s = session(p);
    title = !hasSession(p) ? NO_SESSION
      : !s ? `<div class="title">改用 ${c.name}</div>`
      : s.title ? `<div class="title" title="${esc(s.title)}">${esc(s.title)}</div>` : '<div class="title none">無標題</div>';
    if (hasSession(p) && p.cli !== p.lastCli) sub = `上次用 ${CLI[p.lastCli].name}，${sub}`;
    acts = (canResume(p) ? b('resume', 'go ' + main, '接續') + (c.canPick ? b('pick', 'pick', '歷史對話') : '') : '')
      + b('new', 'new ' + (canResume(p) ? '' : main), '新開' + I.down, 'aria-haspopup="menu"')
      + b('open', 'icon', I.folder, `title="開啟目錄" aria-label="開啟 ${esc(label(p))} 的目錄"`);
  }
  acts += b('more', 'icon more', I.dots, `title="更多" aria-label="${esc(label(p))} 的更多動作" aria-haspopup="menu"`);
  return `<div class="row ${sel ? 'sel' : ''} ${p.isMissing ? 'gone' : ''}" role="row" id="row-${p.id}" data-row="${p.id}" aria-selected="${sel}">
    <div class="c-cli" role="gridcell">${cliTab(p, p.id, tab, p.isMissing || S.filter ? 'span' : 'button')}</div>
    <div class="c-id" role="gridcell">${name}<div class="sub">${pathHtml(p.path)}</div></div>
    <div class="c-sess" role="gridcell">${title}<div class="sub" title="${fullTime(activeTime(p))}">${sub}</div></div>
    <div class="c-act" role="gridcell">${acts}</div></div>`;
}

const hiddenRowHtml = p => `<div class="row hidden-row ${p.isMissing ? 'gone' : ''}" role="row">
    <div class="c-cli" role="gridcell">${cliTab(p, p.id, -1, 'span')}</div>
    <div class="c-id" role="gridcell"><div class="name" title="${esc(label(p))}"><b>${esc(label(p))}</b></div><div class="sub">${pathHtml(p.path)}</div></div>
    <div class="c-sess" role="gridcell">${p.isMissing ? MISSING : !hasSession(p) ? NO_SESSION : `<div class="title">${esc(p.sessions[0].title || '無標題')}</div>`}<div class="sub" title="${fullTime(activeTime(p))}">${activeText(p)}</div></div>
    <div class="c-act" role="gridcell"><button class="btn outline" data-act="unhide" data-id="${p.id}" data-k="${p.id}:unhide" aria-label="取消隱藏 ${esc(label(p))}">取消隱藏</button></div></div>`;

// 數字是目前搜尋結果裡各有幾個，不含隱藏的
function renderFilters() {
  const el = $('#filters'), shown = all().filter(p => !p.isHidden && matches(p));
  el.hidden = S.mode === 'compact' || !all().length;
  el.innerHTML = [null, ...Object.keys(CLI)].map(k =>
    `<button class="cli cli-${k ?? 'all'}" data-act="filter" data-id="${k ?? ''}" data-k="filter:${k ?? ''}" aria-pressed="${S.filter === k}">${k ? CLI[k].name : '全部'}<span class="count">${shown.filter(p => hasCli(p, k)).length}</span></button>`).join('')
    + (S.q ? '' : '<div class="keys" aria-hidden="true"><span><kbd>←</kbd><kbd>→</kbd>切換</span></div>');      // 有打字時左右鍵是移動游標
}

function renderList() {
  // 改名途中不重畫清單，否則輸入框會被換掉，正在打的字與輸入法組字都會不見；結束改名時會再畫一次
  if (S.renaming && $('#rename')) return;
  const el = $('#list'), isEmpty = S.projects?.length === 0;
  el.classList.toggle('empty', isEmpty);
  if (!S.projects) {
    el.innerHTML = '<div class="blank"><p>正在讀取 CLI 的記錄…</p></div>';
  } else if (isEmpty) {
    el.innerHTML = `<div class="blank first"><div class="tabs">${Object.keys(CLI).map(k => `<span class="cli cli-${k}">${CLI[k].name}</span>`).join('')}</div>
      <strong>${S.failedClis.length ? '沒有讀到任何專案' : '還沒有任何專案'}</strong>
      <p>在專案資料夾裡用過 Claude、Codex 或 Antigravity 之後，專案會自動出現在這裡。想現在就開始，可以先加入一個資料夾。</p>
      <button class="btn solid" data-act="add" data-k="add-first">加入資料夾</button></div>`;
  } else {
    const g = groups(), none = !g.pinned.length && !g.recent.length;
    const cliName = S.filter && CLI[S.filter].name, showAll = S.filter && all().some(p => !p.isHidden && matches(p)) ? '<button class="btn outline" data-act="filter" data-id="">看全部 CLI</button>' : '';
    let h = '';
    if (g.pinned.length) h += '<h2>釘選</h2>' + g.pinned.map(rowHtml).join('');
    if (g.recent.length) h += '<h2>最近</h2>' + g.recent.map(rowHtml).join('');
    if (none) h += S.q
      ? `<div class="blank"><strong>找不到符合「${esc(S.q)}」的${S.filter ? ` ${cliName} ` : ''}專案</strong><p>名稱和路徑都比對過了，${g.hidden.length ? '只有已隱藏的專案符合，列在下面。' : '換個關鍵字試試。'}</p><button class="btn outline" data-act="clear">清除搜尋</button> ${showAll}</div>`
      : S.filter ? `<div class="blank"><strong>清單上沒有用過 ${cliName} 的專案</strong><p>${g.hidden.length ? '用過的專案都已隱藏，可以從下面找回來。' : `用 ${cliName} 開過的專案會自動出現在這裡。`}</p>${showAll}</div>`
      : '<div class="blank"><strong>清單上沒有專案</strong><p>所有專案都已隱藏，可以從下面找回來。</p></div>';
    if (g.hidden.length) {
      const isForced = S.q && none;      // 只有隱藏的符合時直接列出來，不用再按一次
      h += isForced ? '<h2>已隱藏</h2>'
        : `<button class="btn fold" data-act="fold" data-k="fold" aria-expanded="${S.showHidden}">${I.down}${S.q ? `已隱藏的專案中有 ${g.hidden.length} 個符合` : `已隱藏 ${g.hidden.length} 個專案`}</button>`;
      if (isForced || S.showHidden) h += g.hidden.map(hiddenRowHtml).join('');
    }
    el.innerHTML = h;
  }
}

// 搜尋或篩選中 Enter 應該打開清單裡的結果，不是「接續上次」；沒有結果時也不可以誤開
function defaultSel() {
  const ord = order(), rows = ord.filter(id => id !== 'hero');
  return (S.q || S.filter ? rows.find(id => !find(id).isMissing) ?? rows[0] : ord[0]) ?? null;
}

function render({ scroll = false } = {}) {
  if (S.mode === 'compact') S.filter = null;      // 縮回就回到全部，跟搜尋一樣
  const ord = order();
  if (!ord.includes(S.sel)) S.sel = defaultSel();
  const key = document.activeElement?.dataset?.k;
  document.body.dataset.mode = S.mode;
  renderHero(); renderRunbar(); renderLast(); renderNew(); renderRun(); renderFilters(); renderList();
  $('#open-new').setAttribute('aria-expanded', NP.isOpen);
  const isArkShown = !!S.settings?.isArkShown;
  $('#toggle-ark').setAttribute('aria-pressed', isArkShown);
  $('#toggle-ark').title = isArkShown ? '隱藏方舟' : '顯示方舟：在桌面上看執行中的 session';
  const isExpanded = S.mode !== 'compact', t = $('#toggle');
  t.innerHTML = (isExpanded ? '縮回' : '全部專案') + I.down;
  t.title = isExpanded ? '縮回精簡畫面（Esc）' : '展開全部專案（↓）';
  t.setAttribute('aria-expanded', isExpanded);
  $('#add').hidden = S.mode !== 'full' || !all().length;      // 沒有專案時，按鈕在清單中間
  const hiddenCount = groups().hidden.length;
  $('#jump').hidden = S.mode !== 'full' || !hiddenCount;
  $('#jump').innerHTML = `已隱藏 ${hiddenCount} 個<kbd>End</kbd>`;
  $('#hotkey').innerHTML = S.isRecording ? '請按新的快捷鍵…' : esc(S.settings?.hotkey?.name ?? '未設定');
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
let toastTimer, undoFn = null;
function note(text, isError = false, undo = null) {
  clearTimeout(toastTimer);
  undoFn = undo;
  $('#toasts').innerHTML = `<div class="toast term"${isError ? ' role="alert"' : ''}><span>${esc(text)}</span>${undo
    ? '<button class="btn outline" data-act="undo">復原</button>' : '<button class="btn" data-act="toast-close">關閉</button>'}</div>`;
  if (!isError) toastTimer = setTimeout(closeToast, undo ? 8000 : 4000);      // 錯誤留到使用者關掉或做別的事
  if (S.sel !== 'hero') document.getElementById('row-' + S.sel)?.scrollIntoView({ block: 'nearest' });
}
function closeToast() { clearTimeout(toastTimer); $('#toasts').innerHTML = ''; }

/* ---------- 動作 ---------- */
// 交給外殼開 Windows Terminal；等它回覆 launched 之前不再送，避免連按開出兩個
let isLaunching = false;
function launch(p, action, cli = p.cli) {
  if (p.isMissing) return note(`無法啟動：找不到 ${label(p)} 的資料夾`, true);
  if (isLaunching) return;
  isLaunching = true;
  closeToast();
  chrome.webview.postMessage({ type: 'launch', cli, action, path: p.path, sessionId: action === 'resume' ? session(p).id : null });
}
function primary(id) {
  const p = findShown(id);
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
  const p = findShown(id);
  openMenu(trigger(id, 'new'), '用哪個 CLI 開新的 session', Object.keys(CLI).map(k => ({
    html: `${swatch(k)}${CLI[k].name}<span class="note code">${CLI[k].fresh}</span>`, run: () => launch(p, 'new', k),
  })), p.cli);
}

// 開新 session 的面板。候選路徑由外殼讀剪貼簿後送來（candidates）
// CLI 預設跟著目前的篩選頁籤，全部時用 Claude
function openNew() {
  closeMenu(); closeRun();
  pendingOpen = null;      // 上次加入失敗留下的，不要在之後手動加入同一個資料夾時誤開
  Object.assign(NP, { isOpen: true, items: null, sel: 0, cli: S.filter ?? 'claude', pick: null });
  render();
  $('#newpanel').focus({ preventScroll: true });
  chrome.webview.postMessage({ type: 'getCandidates' });
}
function closeNew(refocus) {
  if (!NP.isOpen) return;
  NP.isOpen = false;
  render();
  if (refocus) $('#q').focus({ preventScroll: true });
}
// 已在清單就進第二步選接續或開新對話（預設接續，不能接續時預設開新）；
// 不在的先走加入資料夾的流程，等外殼回覆 folderAdded 再開新對話
let pendingOpen = null;
function openCandidate() {
  const c = NP.items?.[NP.sel];
  if (!c) return;
  const cli = NP.cli, p = listed(c.path);
  if (p) {
    NP.pick = { p, sel: canResume({ ...p, cli }) ? 0 : 1 };
    return render();
  }
  closeNew(true);
  pendingOpen = { path: c.path, cli };
  chrome.webview.postMessage({ type: 'addPath', path: c.path });
}
function runPick() {
  const p = pickProject(), isResume = NP.pick.sel === 0;
  if (isResume && !canResume(p)) return;
  closeNew(true);
  launch(p, isResume ? 'resume' : 'new');
}
function pickKey(e) {
  if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
    if (canResume(pickProject())) NP.pick.sel = e.key === 'ArrowDown' ? 1 : 0;      // 不能接續時停在開新對話
  } else if (e.key === 'Enter') {
    e.preventDefault();
    if (!e.repeat) runPick();
    return;
  } else if (e.key === 'Escape') {
    NP.pick = null;      // 回到候選清單，原本選的路徑與 CLI 都還在
  } else {
    if (e.key === 'Tab') e.preventDefault();
    return;
  }
  e.preventDefault();
  render();
}
function newPanelKey(e) {
  if (NP.pick) return pickKey(e);
  const n = NP.items?.length ?? 0, ks = Object.keys(CLI);
  if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
    if (n) NP.sel = Math.max(0, Math.min(n - 1, NP.sel + (e.key === 'ArrowDown' ? 1 : -1)));
  } else if (/^[1-9]$/.test(e.key) && !e.ctrlKey && !e.altKey) {
    if (+e.key <= n) NP.sel = +e.key - 1;
  } else if ((e.key === 'ArrowLeft' || e.key === 'ArrowRight') && !e.ctrlKey && !e.altKey && !e.shiftKey) {
    NP.cli = ks[(ks.indexOf(NP.cli) + (e.key === 'ArrowRight' ? 1 : ks.length - 1)) % ks.length];
  } else if (e.key === 'Enter') {
    e.preventDefault();
    if (!e.repeat) openCandidate();
    return;
  } else if (e.key === 'Escape') {
    e.preventDefault();
    return closeNew(true);
  } else {
    if (e.key === 'Tab') e.preventDefault();      // 焦點留在面板，按鍵才不會跑到後面的畫面
    return;
  }
  e.preventDefault();
  render();
}

// 「執行中」畫面，比照開新 session 的面板：開著時按鍵只給它，精簡畫面時取代「接續上次」那一行
function openRun() {
  closeMenu(); closeNew();
  RUN.isOpen = true;
  RUN.selId = RUN.items[0]?.id ?? null;      // 排最前面的就是等最久的
  render();
  $('#runpanel').focus({ preventScroll: true });
}
function closeRun(refocus) {
  if (!RUN.isOpen) return;
  RUN.isOpen = false;
  render();
  if (refocus) $('#q').focus({ preventScroll: true });
}
// 交給外殼切到那個分頁；等它回覆 focused 之前不再送
let isFocusing = false, runClick = {};
function focusRun() {
  const r = RUN.items[runIndex()];
  if (!r) return;
  if (!r.canFocus) return note('這個 session 不是在 Windows Terminal 裡執行，無法切換過去', true);
  if (isFocusing) return;
  isFocusing = true;
  closeToast();
  chrome.webview.postMessage({ type: 'focusSession', id: r.id });
}
function runKey(e) {
  const n = RUN.items.length;
  if (e.key === 'ArrowDown' || e.key === 'ArrowUp') {
    if (n) RUN.selId = RUN.items[Math.max(0, Math.min(n - 1, runIndex() + (e.key === 'ArrowDown' ? 1 : -1)))].id;
  } else if (e.key === 'Enter') {
    e.preventDefault();
    if (!e.repeat) focusRun();
    return;
  } else if (e.key === 'Escape' || (e.altKey && e.code === 'Digit1')) {
    e.preventDefault();
    return closeRun(true);
  } else {
    if (e.key === 'Tab') e.preventDefault();
    return;
  }
  e.preventDefault();
  render();
  $('#runpanel .sel')?.scrollIntoView({ block: 'nearest' });
}

// 畫面先改，再交給外殼存檔；外殼一定會送回最新的清單，沒存成功時畫面會跟著還原
function change(p, values) {
  Object.assign(p, values);
  chrome.webview.postMessage({ type: 'changeProject', path: p.path, ...values });
}
function setPinned(p, isPinned) {
  change(p, { isPinned });
  S.sel = p.id;
  render({ scroll: true });
  note(`${isPinned ? '已釘選' : '已取消釘選'} ${label(p)}`);
}
function setHidden(p, isHidden) {
  change(p, { isHidden });
  if (!isHidden) S.sel = p.id;
  if (!all().some(x => x.isHidden)) S.showHidden = false;
  render({ scroll: !isHidden });
}

function startRename(p) {
  S.sel = S.renaming = p.id;
  render({ scroll: true });
  $('#rename').focus();
  $('#rename').select();
}
function endRename(save) {
  const p = find(S.renaming), input = $('#rename'), name = input.value.trim();
  S.renaming = null;                       // 先清掉，重畫時輸入框消失觸發的失焦才不會再進來一次
  if (save && p) {                         // 改名途中重新掃描，專案可能已經不在了
    const alias = name === defaultName(p) ? '' : name;
    if (alias !== (p.alias ?? '')) change(p, { alias });
  }
  render();
  $('#q').focus({ preventScroll: true });
}

/* ---------- 叫出視窗的快捷鍵 ---------- */
const KEY_NAMES = { Backquote: '`', Minus: '-', Equal: '=', BracketLeft: '[', BracketRight: ']', Backslash: '\\', Semicolon: ';', Quote: "'", Comma: ',', Period: '.', Slash: '/' };
function stopRecording() {
  S.isRecording = false;
  settingsMsg('');
  render();
}
function recordKey(e) {
  e.preventDefault();
  if (['Alt', 'Control', 'Shift', 'Meta'].includes(e.key)) return;      // 還在按組合鍵
  const hasModifier = e.altKey || e.ctrlKey || e.metaKey;
  if (!hasModifier && e.key === 'Escape') {
    chrome.webview.postMessage({ type: 'recordHotkey', value: false });
    return stopRecording();
  }
  let hotkey = null;
  if (hasModifier || !['Delete', 'Backspace'].includes(e.key)) {
    // 全域快捷鍵會讓其他程式收不到那個鍵，所以會打字的鍵一定要搭配 Ctrl、Alt 或 Win
    if (!hasModifier && !/^(F\d+|Pause|ScrollLock)$/.test(e.code)) return settingsMsg('這個鍵要搭配 Ctrl、Alt 或 Win，否則其他程式會打不出來。單獨使用只能選 F1～F12、Pause 或 Scroll Lock。');
    if (e.altKey && e.code === 'F4') return settingsMsg('Alt+F4 是關閉視窗，請換一組。');
    hotkey = {
      modifiers: e.altKey * 1 | e.ctrlKey * 2 | e.shiftKey * 4 | e.metaKey * 8,       // RegisterHotKey 的旗標
      key: e.keyCode,                                                                  // 在 Windows 上就是虛擬鍵碼
      name: [e.ctrlKey && 'Ctrl', e.altKey && 'Alt', e.shiftKey && 'Shift', e.metaKey && 'Win', KEY_NAMES[e.code] ?? e.code.replace(/^(Key|Digit)/, '')].filter(Boolean).join('+'),
    };
  }
  stopRecording();
  chrome.webview.postMessage({ type: 'changeHotkey', hotkey });
}

const actions = {
  settings: () => { closeToast(); if (S.mode === 'compact') setMode('full'); settingsMsg(''); settingsBox.showModal(); },      // 精簡畫面放不下彈窗
  closeSettings: () => settingsBox.close(),
  hotkey: () => {
    S.isRecording = true;
    chrome.webview.postMessage({ type: 'recordHotkey', value: true });
    render();
    $('#hotkey').focus();
    settingsMsg('按下想用的按鍵或組合鍵。Esc 取消，Delete 停用。按了沒反應，表示已經被其他程式占用。');
  },
  resume: (p, id) => primary(id),
  pick: (p, id) => launch(findShown(id), 'pick'),
  open: p => chrome.webview.postMessage({ type: 'openFolder', path: p.path }),
  new: (p, id) => openNewMenu(id),
  cli: (p, id) => openMenu(trigger(id, 'cli'), '這個專案改用', Object.keys(CLI).map(k => ({
    html: `${swatch(k)}${CLI[k].name}${k === p.lastCli ? '<span class="note">上次使用</span>' : ''}`, checked: k === p.cli,
    run: () => { p.cli = k; render(); },
  })), p.cli),
  more: (p, id) => openMenu(trigger(id, 'more'), '', [
    { html: p.isPinned ? '取消釘選' : '釘選', run: () => setPinned(p, !p.isPinned) },
    { html: '更改顯示名稱', run: () => startRename(p) },
    { html: '隱藏', run: () => { setHidden(p, true); note(`已隱藏 ${label(p)}`, false, () => setHidden(p, false)); } },
  ]),
  filter: (p, id) => { S.filter = id || null; S.sel = defaultSel(); render({ scroll: true }); $('#q').focus({ preventScroll: true }); },
  unhide: p => { setHidden(p, false); note(`${label(p)} 已回到清單`); },
  fold: () => { S.showHidden = !S.showHidden; render(); if (S.showHidden) $('.fold').scrollIntoView({ block: 'start' }); },
  // 專案很多時不用一路捲到底才找得到隱藏的
  bottom: () => {
    S.showHidden = all().some(p => p.isHidden);
    render();
    $('#list').scrollTop = $('#list').scrollHeight;
    $('#q').focus({ preventScroll: true });
  },
  add: () => chrome.webview.postMessage({ type: 'addFolder' }),
  undo: () => { const run = undoFn; closeToast(); run(); $('#q').focus({ preventScroll: true }); },
  clear: () => { setQuery(''); $('#q').focus(); },
  toggle: () => {
    if (S.mode === 'compact') setMode('full');
    else { S.q = $('#q').value = ''; setMode('compact'); }
    $('#q').focus();
  },
  'toast-close': closeToast,
  ark: () => { chrome.webview.postMessage({ type: 'toggleArk' }); $('#q').focus({ preventScroll: true }); },
  newSession: () => NP.isOpen ? closeNew(true) : openNew(),
  running: () => RUN.isOpen ? closeRun(true) : openRun(),
  npOpen: () => NP.pick ? runPick() : openCandidate(),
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
  m.innerHTML = (heading && `<p>${heading}</p>`) + items.map((it, i) =>
    `<button role="${it.checked === undefined ? 'menuitem' : 'menuitemradio'}" ${it.checked === undefined ? '' : `aria-checked="${it.checked}"`} data-i="${i}">${it.html}</button>`).join('');
  m.hidden = false;
  const a = anchor.getBoundingClientRect(), r = m.getBoundingClientRect();
  menuTop = a.top;
  m.style.left = Math.max(8, Math.min(a.left, innerWidth - r.width - 8)) + 'px';
  m.style.top = (a.bottom + 4 + r.height > innerHeight - 8 ? Math.max(8, a.top - r.height - 4) : a.bottom + 4) + 'px';
  m.querySelectorAll('button')[focusCli ? Object.keys(CLI).indexOf(focusCli) : 0].focus();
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
  if (S.renaming) {
    if (document.activeElement === $('#rename')) return;      // 在輸入框裡點，或選字時放開在框外
    endRename(true);
  }
  // 開新 session 的面板：點裡面的列就選它，點面板外面就關掉
  if (NP.isOpen) {
    const pk = e.target.closest('[data-pick]');      // 第二步的選項點一下就執行；不能接續的那個不理會
    if (pk) {
      if (pk.getAttribute('aria-disabled') !== 'true') { NP.pick.sel = +pk.dataset.pick; return runPick(); }
      return $('#newpanel').focus({ preventScroll: true });
    }
    const np = e.target.closest('[data-np]');
    if (np) { NP.sel = +np.dataset.np; render(); return $('#newpanel').focus({ preventScroll: true }); }
    if (e.target.closest('#newpanel') && !e.target.closest('[data-act]')) return $('#newpanel').focus({ preventScroll: true });
    if (!e.target.closest('#newpanel, #open-new')) closeNew();
  }
  // 執行中的畫面：點一下選取、點兩下切過去，點外面就關掉。
  // 清單每次輪詢都會重畫，瀏覽器的 dblclick 會因為元素換掉而落空，所以自己用時間判斷雙擊
  if (RUN.isOpen) {
    const rr = e.target.closest('[data-run]');
    if (rr) {
      const id = RUN.items[+rr.dataset.run]?.id, isDouble = id === runClick.id && e.timeStamp - runClick.at < 500;
      runClick = isDouble ? {} : { id, at: e.timeStamp };
      RUN.selId = id ?? RUN.selId; render(); $('#runpanel').focus({ preventScroll: true });
      return isDouble ? focusRun() : undefined;
    }
    if (e.target.closest('#runpanel')) return $('#runpanel').focus({ preventScroll: true });
    closeRun();
  }
  const btn = e.target.closest('[data-act]'), row = e.target.closest('[data-row]');
  if (row && S.sel !== row.dataset.row) { S.sel = row.dataset.row; render(); }
  if (btn) return actions[btn.dataset.act](find(btn.dataset.id), btn.dataset.id);
  if (settingsBox.open) return;
  if (!e.target.closest('input') && !getSelection().toString()) $('#q').focus({ preventScroll: true });
});
// 按下時就重畫會讓 click 落空，所以選取在 click 才處理；雙擊整列等於接續
document.addEventListener('dblclick', e => {
  if (e.target.closest('[data-np]')) return openCandidate();
  const row = e.target.closest('[data-row]');
  if (row && !e.target.closest('button, input')) primary(row.dataset.row);
});

// 改名時失焦就儲存。用滑鼠點別處造成的失焦發生在按下的瞬間，這時重畫會讓 click 落空，所以留給 click 處理
let isPointerDown = false;
document.addEventListener('pointerdown', e => { isPointerDown = !e.target.closest('.rename'); });
for (const type of ['pointerup', 'pointercancel']) document.addEventListener(type, () => setTimeout(() => {
  isPointerDown = false;
  if (S.renaming && document.activeElement !== $('#rename')) endRename(true);      // 沒有產生 click，例如按右鍵或拖曳
}));
// 設定快捷鍵途中點別處或切換視窗，就當作取消
$('#hotkey').addEventListener('focusout', () => {
  if (!S.isRecording) return;
  chrome.webview.postMessage({ type: 'recordHotkey', value: false });
  stopRecording();
});
$('#list').addEventListener('focusout', e => { if (S.renaming && e.target.id === 'rename' && !isPointerDown) endRename(true); });

/* ---------- 鍵盤 ---------- */
// 焦點平常就在搜尋框，所以注音等輸入法直接打字也能從第一個鍵開始組字
// 組字途中不搜尋：注音符號一定找不到東西，也避免視窗在組字時改變大小
$('#q').addEventListener('input', e => { if (!e.isComposing) setQuery(e.target.value); });
$('#q').addEventListener('compositionend', e => setQuery(e.target.value));
document.addEventListener('keydown', e => {
  if (e.isComposing) return;
  if (S.isRecording) return recordKey(e);
  if (settingsBox.open) return;      // Esc 關閉、方向鍵換選項都交給瀏覽器
  if (NP.isOpen) return newPanelKey(e);      // 面板開著時按鍵只給面板，不可以展開、收起或換篩選
  if (RUN.isOpen) return runKey(e);
  if (e.target.id === 'rename') {
    if (e.key !== 'Enter' && e.key !== 'Tab' && e.key !== 'Escape') return;
    e.preventDefault();
    return endRename(e.key !== 'Escape');
  }
  // Alt+1 專案清單、Alt+2 執行中；用 code 判斷，注音輸入法開著也一樣
  if (e.altKey && e.code === 'Digit2' && !e.ctrlKey) {
    e.preventDefault();
    return openRun();
  }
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
  } else if ((e.key === 'End' || e.key === 'Home') && S.mode === 'full' && !q.value) {     // 有打字時留給搜尋框移動游標
    e.preventDefault();
    if (e.key === 'End') actions.bottom(); else $('#list').scrollTop = 0;
  } else if ((e.key === 'ArrowLeft' || e.key === 'ArrowRight') && S.mode === 'full' && !q.value && all().length && !e.ctrlKey && !e.altKey && !e.shiftKey) {
    e.preventDefault();
    const ks = [null, ...Object.keys(CLI)];
    actions.filter(null, ks[(ks.indexOf(S.filter) + (e.key === 'ArrowRight' ? 1 : ks.length - 1)) % ks.length]);
  } else if (e.key === 'Enter') {
    if (e.target.closest?.('button, .options')) return;      // 焦點在按鈕上就按那顆按鈕
    e.preventDefault();
    if (!e.repeat && S.sel) primary(S.sel);
  } else if (e.key === 'Escape') {
    e.preventDefault();
    if (S.q || q.value) actions.clear();
    else if (S.mode === 'compact') { if (!e.repeat) chrome.webview.postMessage({ type: 'hide' }); }      // 按住 Esc 只縮回，不會一路收起來
    else { setMode('compact'); q.focus(); }
  } else if (e.key.length === 1 && e.key !== ' ' && !e.ctrlKey && !e.altKey && !e.metaKey && e.target !== q) {
    q.focus();                                     // 這個字會直接打進搜尋框
  }
});

/* ---------- 設定 ---------- */
const settingsBox = $('#settings');
const settingsMsg = text => { $('#settings-msg').textContent = text; };
// 改了就立即生效，不用按確定；欄位的 name 就是傳給外殼的訊息種類（theme 已經用來回報背景色）
settingsBox.addEventListener('change', e => {
  const { name, type, value, checked } = e.target;
  settingsMsg('');
  chrome.webview.postMessage({ type: name === 'theme' ? 'changeTheme' : name, value: type === 'checkbox' ? checked : name === 'theme' ? value : value === 'true' });
});
settingsBox.addEventListener('click', e => { if (e.target === settingsBox) settingsBox.close(); });      // 點到彈窗外面
settingsBox.addEventListener('close', () => $('#q').focus());
function showSettings(m) {
  S.settings = m;
  for (const e of settingsBox.querySelectorAll('input')) e.checked = e.type === 'checkbox' ? m[e.name] : String(m[e.name]) === e.value;
  render();
}

/* ---------- 與 C# 外殼溝通 ---------- */
// 重新掃描時沿用同一個物件與 id：正在打的字、選取、選好的 CLI 與開著的選單都不受影響
let lastId = 0;
function updateProjects(projects, failedClis) {
  const old = new Map(all().map(p => [p.path.toLowerCase(), p]));
  S.projects = projects.map(n => {
    const o = old.get(n.path.toLowerCase()) ?? { id: 'p' + ++lastId }, lastCli = n.sessions[0]?.cli ?? null;
    return Object.assign(o, n, { lastCli, cli: o.cli && o.cli !== defaultCli(o) ? o.cli : defaultCli({ lastCli }) });
  });
  S.failedClis = failedClis;
  const alert = $('#alert');
  alert.hidden = !failedClis.length;
  alert.innerHTML = `${I.warn}<span>讀不到 ${failedClis.map(k => CLI[k].name).join('、')} 的記錄，只有用它開過的專案不會出現在清單裡。原因記在 %LOCALAPPDATA%\\MCW\\AgentDesk\\Log。</span>`;
  render();
}

const onMessage = {
  projects: m => updateProjects(m.projects, m.failedClis),
  settings: showSettings,
  // 外殼選好資料夾之後的結果；清單已經先送來了
  folderAdded: m => {
    const p = all().find(x => x.path.toLowerCase() === m.path.toLowerCase());
    if (pendingOpen?.path.toLowerCase() === m.path.toLowerCase()) {      // 從開新 session 的面板加入的，加好就開
      const { cli } = pendingOpen;
      pendingOpen = null;
      return launch(p, 'new', cli);
    }
    S.q = $('#q').value = ''; S.filter = null; S.mode = 'full'; S.sel = p.id;
    render({ scroll: true });
    $('#q').focus({ preventScroll: true });
    note({ added: `已加入 ${label(p)}`, listed: `${label(p)} 已經在清單裡`, unhidden: `${label(p)} 已回到清單` }[m.result]);
  },
  // 從系統匣叫出：回到剛開啟的樣子。改到一半的名稱比照失焦，先存起來
  reset: () => { settingsBox.close(); if (S.renaming) endRename(true); closeMenu(); closeNew(); closeRun(); S.showHidden = false; S.q = $('#q').value = ''; $('#list').scrollTop = 0; setMode('compact'); $('#q').focus(); },
  // 使用者直接拉高或最大化視窗
  expand: () => { sentExpanded = true; if (S.mode === 'compact') setMode('full'); },
  launched: m => { isLaunching = false; m.error ? note(m.error, true) : note(`已在 Windows Terminal 開新${S.settings.openInNewWindow ? '視窗' : '分頁'}`); },
  error: m => settingsBox.open ? settingsMsg(m.text) : note(m.text, true),       // 彈窗開著時，底下的提示按不到
  candidates: m => { if (NP.isOpen) { NP.items = m.candidates; NP.sel = 0; render(); } },     // 面板已經關掉就不用了
  running: m => { RUN.items = m.sessions; render(); },
  focused: m => { isFocusing = false; if (m.error) note(m.error, true); },
};
// 「等你 12 分」要跟著時間走；外殼只在狀態變了才送，所以畫面自己定時更新
setInterval(() => { if (RUN.isOpen) renderRun(); }, 30e3);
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
