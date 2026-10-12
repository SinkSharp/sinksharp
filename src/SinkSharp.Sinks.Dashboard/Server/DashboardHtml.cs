namespace SinkSharp.Sinks.Dashboard.Server;

/// <summary>
/// The dashboard SPA — a single self-contained HTML file served by the
/// embedded Kestrel server. No build step, no node_modules, no CDN required
/// for the core UI. SignalR client loaded from CDN.
///
/// Features:
///   • Real-time log stream via SignalR
///   • Filter by level (All / INF / WRN / ERR)
///   • Search by message or service name
///   • Click row → full structured detail + stack trace
///   • Stats bar: total / errors / queue depth / uptime
///   • Pause / resume live stream
///   • Correlation ID click → filter all events from same request
///   • Dark mode auto (follows OS)
/// </summary>
internal static class DashboardHtml
{
    public const string Content = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8"/>
<meta name="viewport" content="width=device-width,initial-scale=1"/>
<title>SinkSharp Dashboard</title>
<script src="https://cdnjs.cloudflare.com/ajax/libs/microsoft-signalr/8.0.0/signalr.min.js"></script>
<style>
  :root {
    --bg:      #0f1117;
    --bg2:     #181c27;
    --bg3:     #1e2333;
    --border:  #2a2f42;
    --text:    #e2e8f0;
    --muted:   #64748b;
    --accent:  #6366f1;
    --inf:     #22c55e;
    --wrn:     #f59e0b;
    --err:     #ef4444;
    --dbg:     #64748b;
    --radius:  6px;
    --mono:    'JetBrains Mono','Fira Code','Cascadia Code',monospace;
    --sans:    -apple-system,BlinkMacSystemFont,'Segoe UI',sans-serif;
  }
  @media (prefers-color-scheme: light) {
    :root {
      --bg:#f8fafc; --bg2:#ffffff; --bg3:#f1f5f9;
      --border:#e2e8f0; --text:#1e293b; --muted:#94a3b8;
    }
  }
  *{box-sizing:border-box;margin:0;padding:0}
  body{background:var(--bg);color:var(--text);font-family:var(--sans);
       font-size:13px;height:100vh;display:flex;flex-direction:column;overflow:hidden}

  /* ── Top bar ── */
  #topbar{display:flex;align-items:center;gap:12px;padding:0 16px;
          height:48px;background:var(--bg2);border-bottom:1px solid var(--border);
          flex-shrink:0}
  #logo{font-size:15px;font-weight:600;color:var(--text);letter-spacing:-.3px}
  #logo span{color:var(--accent)}
  .stat-pill{display:flex;align-items:center;gap:5px;padding:3px 10px;
             border-radius:20px;font-size:11px;font-weight:500;
             background:var(--bg3);border:1px solid var(--border)}
  .stat-pill.err{border-color:#ef444444;color:var(--err)}
  .stat-pill.wrn{color:var(--wrn)}
  .stat-pill.live{color:var(--inf)}
  .dot{width:7px;height:7px;border-radius:50%;background:currentColor}
  #topbar-right{margin-left:auto;display:flex;align-items:center;gap:8px}
  .chip{padding:4px 12px;border-radius:20px;border:1px solid var(--border);
        cursor:pointer;color:var(--muted);font-size:11px;font-weight:500;
        background:transparent;transition:all .15s}
  .chip.active{border-color:var(--accent);color:var(--accent);background:#6366f115}
  #btn-pause{padding:4px 14px;border-radius:var(--radius);border:1px solid var(--border);
             background:var(--bg3);color:var(--text);cursor:pointer;font-size:12px}
  #btn-pause:hover{border-color:var(--accent)}

  /* ── Layout ── */
  #layout{display:flex;flex:1;overflow:hidden}

  /* ── Sidebar ── */
  #sidebar{width:160px;border-right:1px solid var(--border);
           background:var(--bg2);flex-shrink:0;overflow-y:auto;padding:8px 0}
  .sb-section{padding:10px 14px 4px;font-size:10px;color:var(--muted);
              letter-spacing:.08em;text-transform:uppercase}
  .sb-item{display:flex;align-items:center;justify-content:space-between;
           padding:6px 14px;cursor:pointer;color:var(--muted);font-size:12px;
           border-left:2px solid transparent;transition:all .1s}
  .sb-item:hover{background:var(--bg3);color:var(--text)}
  .sb-item.active{color:var(--text);background:var(--bg3);border-left-color:var(--accent)}
  .sb-count{font-size:10px;padding:1px 6px;border-radius:10px;
            background:var(--bg);color:var(--muted)}
  .sb-count.err{background:#ef444422;color:var(--err)}

  /* ── Main area ── */
  #main{flex:1;display:flex;flex-direction:column;overflow:hidden}

  /* ── Search bar ── */
  #searchbar{display:flex;gap:8px;padding:8px 12px;
             border-bottom:1px solid var(--border);background:var(--bg2);flex-shrink:0}
  #search-input{flex:1;background:var(--bg3);border:1px solid var(--border);
                border-radius:var(--radius);padding:5px 10px;color:var(--text);
                font-size:12px;outline:none;font-family:var(--sans)}
  #search-input:focus{border-color:var(--accent)}
  #search-input::placeholder{color:var(--muted)}
  #btn-clear{padding:5px 10px;border-radius:var(--radius);border:1px solid var(--border);
             background:var(--bg3);color:var(--muted);cursor:pointer;font-size:11px}

  /* ── Log list ── */
  #log-list{flex:1;overflow-y:auto;font-family:var(--mono)}
  .log-row{display:grid;grid-template-columns:80px 38px 100px 1fr;
           gap:0 10px;padding:5px 12px;border-bottom:1px solid var(--border);
           cursor:pointer;align-items:center;transition:background .08s}
  .log-row:hover{background:var(--bg3)}
  .log-row.selected{background:#6366f115;border-left:2px solid var(--accent)}
  .log-row.new-row{animation:flash .4s ease-out}
  @keyframes flash{from{background:#6366f130}to{background:transparent}}
  .log-time{color:var(--muted);font-size:11px}
  .log-level{font-size:10px;font-weight:700;padding:2px 4px;border-radius:3px;
             text-align:center;font-family:var(--sans)}
  .lvl-INF{background:#22c55e20;color:var(--inf)}
  .lvl-DBG{background:#64748b20;color:var(--dbg)}
  .lvl-WRN{background:#f59e0b20;color:var(--wrn)}
  .lvl-ERR,.lvl-CRT{background:#ef444420;color:var(--err)}
  .log-svc{color:var(--muted);font-size:11px;overflow:hidden;
           text-overflow:ellipsis;white-space:nowrap}
  .log-msg{font-size:12px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
  .log-msg.err{color:var(--err)}
  .log-msg.wrn{color:var(--wrn)}

  /* ── Detail pane ── */
  #detail{height:220px;flex-shrink:0;border-top:1px solid var(--border);
          background:var(--bg2);overflow-y:auto;padding:12px 16px}
  #detail-empty{color:var(--muted);font-size:12px;padding:8px 0}
  .detail-grid{display:grid;grid-template-columns:130px 1fr;gap:4px 12px;
               margin-bottom:10px}
  .dk{font-size:11px;color:var(--muted);font-family:var(--sans)}
  .dv{font-size:11px;color:var(--text);font-family:var(--mono)}
  .dv.corr{color:var(--accent);cursor:pointer;text-decoration:underline dotted}
  .stack{background:var(--bg3);border:1px solid #ef444440;border-radius:var(--radius);
         padding:8px 10px;font-size:11px;color:var(--err);line-height:1.6;
         white-space:pre-wrap;word-break:break-all;font-family:var(--mono)}
  .detail-props{margin-bottom:10px}
  .prop-tag{display:inline-block;padding:2px 8px;border-radius:12px;
            background:var(--bg3);border:1px solid var(--border);
            font-size:11px;color:var(--muted);margin:2px;font-family:var(--mono)}

  /* ── Empty state ── */
  #empty-state{display:flex;flex-direction:column;align-items:center;
               justify-content:center;flex:1;color:var(--muted);gap:8px}
  #empty-state svg{opacity:.3}

  /* ── Scrollbar ── */
  ::-webkit-scrollbar{width:5px;height:5px}
  ::-webkit-scrollbar-track{background:transparent}
  ::-webkit-scrollbar-thumb{background:var(--border);border-radius:3px}
</style>
</head>
<body>

<!-- Top bar -->
<div id="topbar">
  <div id="logo">⚡ <span>Sink</span>Sharp</div>
  <div class="stat-pill live"><span class="dot"></span><span id="stat-status">Connecting…</span></div>
  <div class="stat-pill err"><span id="stat-errors">0</span> errors</div>
  <div class="stat-pill wrn"><span id="stat-warns">0</span> warns</div>
  <div class="stat-pill"><span id="stat-queue">0</span> queued</div>
  <div class="stat-pill"><span id="stat-processed">0</span> total</div>
  <div id="topbar-right">
    <div id="stat-uptime" style="color:var(--muted);font-size:11px"></div>
    <button id="btn-pause" onclick="togglePause()">⏸ Pause</button>
  </div>
</div>

<!-- Layout -->
<div id="layout">

  <!-- Sidebar -->
  <div id="sidebar">
    <div class="sb-section">Level</div>
    <div class="sb-item active" onclick="setLevel(this,'')">All <span class="sb-count" id="cnt-all">0</span></div>
    <div class="sb-item" onclick="setLevel(this,'INF')">Info <span class="sb-count" id="cnt-inf">0</span></div>
    <div class="sb-item" onclick="setLevel(this,'WRN')">Warn <span class="sb-count" id="cnt-wrn">0</span></div>
    <div class="sb-item" onclick="setLevel(this,'ERR')">Error <span class="sb-count err" id="cnt-err">0</span></div>
    <div class="sb-item" onclick="setLevel(this,'DBG')">Debug <span class="sb-count" id="cnt-dbg">0</span></div>
    <div class="sb-section" style="margin-top:8px">Services</div>
    <div id="service-list"></div>
  </div>

  <!-- Main -->
  <div id="main">

    <!-- Search bar -->
    <div id="searchbar">
      <input id="search-input" placeholder="Search message or service… (Enter to apply)"
             onkeydown="if(event.key==='Enter') applySearch()"/>
      <button id="btn-clear" onclick="clearSearch()">Clear</button>
    </div>

    <!-- Log list -->
    <div id="log-list">
      <div id="empty-state">
        <svg width="40" height="40" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.5">
          <path d="M9 12h6m-6 4h6m2 5H7a2 2 0 01-2-2V5a2 2 0 012-2h5.586a1 1 0 01.707.293l5.414 5.414a1 1 0 01.293.707V19a2 2 0 01-2 2z"/>
        </svg>
        <span>Waiting for log events…</span>
      </div>
    </div>

    <!-- Detail pane -->
    <div id="detail">
      <div id="detail-empty">Select a log entry to inspect</div>
    </div>

  </div>
</div>

<script>
// ── State ───────────────────────────────────────────────────────────────────
let allEvents   = [];      // full buffer (max 2000)
let filtered    = [];      // currently displayed
let paused      = false;
let pendingFlush = [];     // events received while paused
let activeLevel = '';
let activeSearch = '';
let activeCorr  = '';
let selectedId  = null;
let services    = new Map(); // service → count

const MAX_DISPLAY = 500;

// ── SignalR ─────────────────────────────────────────────────────────────────
// Derive hub and stats URLs from the current page URL.
// This works correctly with UsePathBase(), reverse proxies, and
// any path prefix — no server-side injection needed.
const dashPath = window.location.pathname.replace(/\/+$/, '');
const hubUrl   = dashPath + '/hub';
const statsUrl = dashPath + '/stats';

const conn = new signalR.HubConnectionBuilder()
    .withUrl(hubUrl)
    .withAutomaticReconnect()
    .build();

conn.on('log', e => {
    if (paused) { pendingFlush.push(e); return; }
    addEvent(e);
    if (matchesFilter(e)) prependRow(e, true);
});

// History replayed as individual 'log' events on connect

conn.onreconnecting(() => setStatus('Reconnecting…', false));
conn.onreconnected(() => setStatus('Live', true));
conn.onclose(() => setStatus('Disconnected', false));

conn.start()
    .then(() => setStatus('Live', true))
    .catch(() => setStatus('Disconnected', false));

// ── Stats polling ────────────────────────────────────────────────────────────
setInterval(async () => {
    try {
        const r = await fetch(statsUrl);
        const s = await r.json();
        document.getElementById('stat-errors').textContent    = fmt(s.errorCount);
        document.getElementById('stat-warns').textContent     = fmt(s.warnCount);
        document.getElementById('stat-queue').textContent     = fmt(s.pendingInQueue);
        document.getElementById('stat-processed').textContent = fmt(s.totalProcessed);
        document.getElementById('stat-uptime').textContent    = fmtUptime(s.uptimeSeconds);

        // Sidebar counters
        document.getElementById('cnt-err').textContent = fmt(s.errorCount);
        document.getElementById('cnt-wrn').textContent = fmt(s.warnCount);
    } catch {}
}, 1500);

// ── Rendering ────────────────────────────────────────────────────────────────
function addEvent(e) {
    allEvents.unshift(e);
    if (allEvents.length > 2000) allEvents.pop();

    // Service tracking
    const count = (services.get(e.categoryShort) || 0) + 1;
    services.set(e.categoryShort, count);
    rebuildServiceList();

    // Level counters
    const key = `cnt-${e.levelShort.toLowerCase()}`;
    const el = document.getElementById(key);
    if (el) el.textContent = parseInt(el.textContent || '0') + 1;
    const allEl = document.getElementById('cnt-all');
    if (allEl) allEl.textContent = allEvents.length;
}

function matchesFilter(e) {
    if (activeLevel && e.levelShort !== activeLevel) return false;
    if (activeCorr  && e.correlationId !== activeCorr) return false;
    if (activeSearch) {
        const t = activeSearch.toLowerCase();
        if (!e.message.toLowerCase().includes(t) &&
            !e.categoryShort.toLowerCase().includes(t)) return false;
    }
    return true;
}

function renderAll() {
    const list = document.getElementById('log-list');
    filtered = allEvents.filter(matchesFilter).slice(0, MAX_DISPLAY);

    if (filtered.length === 0) {
        list.innerHTML = `<div id="empty-state" style="display:flex;flex-direction:column;
            align-items:center;justify-content:center;height:200px;color:var(--muted);gap:8px">
            <span>No matching events</span></div>`;
        return;
    }

    list.innerHTML = filtered.map(rowHtml).join('');
}

function prependRow(e, animate) {
    const list = document.getElementById('log-list');
    const empty = document.getElementById('empty-state');
    if (empty) empty.remove();

    const div = document.createElement('div');
    div.innerHTML = rowHtml(e, animate);
    list.insertAdjacentHTML('afterbegin', rowHtml(e, animate));

    // Trim to MAX_DISPLAY
    const rows = list.querySelectorAll('.log-row');
    if (rows.length > MAX_DISPLAY) rows[rows.length - 1].remove();
}

function rowHtml(e, animate) {
    const lvlClass = `lvl-${e.levelShort}`;
    const msgClass = e.levelShort === 'ERR' || e.levelShort === 'CRT' ? 'err'
                   : e.levelShort === 'WRN' ? 'wrn' : '';
    const time = new Date(e.timestamp).toLocaleTimeString('en-GB',
        {hour:'2-digit',minute:'2-digit',second:'2-digit',fractionalSecondDigits:3});
    const sel  = e.id === selectedId ? 'selected' : '';
    const anim = animate ? 'new-row' : '';
    return `<div class="log-row ${sel} ${anim}" onclick="selectRow('${e.id}')" data-id="${e.id}">
      <span class="log-time">${time}</span>
      <span class="log-level ${lvlClass}">${e.levelShort}</span>
      <span class="log-svc">${esc(e.categoryShort)}</span>
      <span class="log-msg ${msgClass}">${esc(e.message)}</span>
    </div>`;
}

// ── Detail pane ──────────────────────────────────────────────────────────────
function selectRow(id) {
    selectedId = id;
    document.querySelectorAll('.log-row').forEach(r =>
        r.classList.toggle('selected', r.dataset.id === id));

    const e = allEvents.find(x => x.id === id);
    if (!e) return;

    const corrHtml = e.correlationId
        ? `<span class="dv corr" onclick="filterByCorr('${e.correlationId}')"
             title="Click to filter by this correlation ID">${esc(e.correlationId)}</span>`
        : '<span class="dv">—</span>';

    const time = new Date(e.timestamp).toISOString().replace('T',' ').replace('Z',' UTC');

    const propsHtml = Object.entries(e.properties || {})
        .filter(([k]) => !['CorrelationId','Environment','MachineName','AppName'].includes(k))
        .map(([k,v]) => `<span class="prop-tag">${esc(k)}: ${esc(v)}</span>`)
        .join('') || '<span style="color:var(--muted);font-size:11px">None</span>';

    document.getElementById('detail').innerHTML = `
        <div class="detail-grid">
          <span class="dk">Timestamp</span><span class="dv">${time}</span>
          <span class="dk">Level</span><span class="dv">${e.level}</span>
          <span class="dk">Service</span><span class="dv">${esc(e.category)}</span>
          <span class="dk">Correlation ID</span>${corrHtml}
          <span class="dk">Environment</span><span class="dv">${esc(e.environment||'—')}</span>
          <span class="dk">Message</span><span class="dv">${esc(e.message)}</span>
        </div>
        <div class="detail-props">${propsHtml}</div>
        ${e.exception ? `<div class="stack">${esc(e.exception)}</div>` : ''}
    `;
}

// ── Filters ──────────────────────────────────────────────────────────────────
function setLevel(el, level) {
    activeLevel = level;
    document.querySelectorAll('.sb-item').forEach(e => e.classList.remove('active'));
    el.classList.add('active');
    applyFilters();
}

function applySearch() {
    activeSearch = document.getElementById('search-input').value.trim();
    applyFilters();
}

function clearSearch() {
    activeSearch = '';
    activeCorr   = '';
    document.getElementById('search-input').value = '';
    applyFilters();
}

function filterByCorr(id) {
    activeCorr = id;
    document.getElementById('search-input').value = `corr:${id}`;
    applyFilters();
}

function applyFilters() {
    if (conn.state === signalR.HubConnectionState.Connected) {
        conn.invoke('Filter', activeLevel || null, activeSearch || null, activeCorr || null)
            .catch(() => renderAll());
    } else {
        renderAll();
    }
}

// ── Pause / Resume ───────────────────────────────────────────────────────────
function togglePause() {
    paused = !paused;
    const btn = document.getElementById('btn-pause');
    if (paused) {
        btn.textContent = '▶ Resume';
        btn.style.borderColor = 'var(--wrn)';
        btn.style.color = 'var(--wrn)';
    } else {
        btn.textContent = '⏸ Pause';
        btn.style.borderColor = '';
        btn.style.color = '';
        // Flush buffered events
        pendingFlush.forEach(e => { addEvent(e); if (matchesFilter(e)) prependRow(e, false); });
        pendingFlush = [];
    }
}

// ── Service sidebar ───────────────────────────────────────────────────────────
function rebuildServiceList() {
    const el = document.getElementById('service-list');
    const sorted = [...services.entries()].sort((a,b) => b[1] - a[1]).slice(0,10);
    el.innerHTML = sorted.map(([svc, cnt]) =>
        `<div class="sb-item" onclick="filterBySvc('${svc}')">${esc(svc)}
         <span class="sb-count">${cnt}</span></div>`
    ).join('');
}

function filterBySvc(svc) {
    document.getElementById('search-input').value = svc;
    activeSearch = svc;
    applyFilters();
}

// ── Helpers ──────────────────────────────────────────────────────────────────
function setStatus(text, live) {
    const el = document.getElementById('stat-status');
    el.textContent = text;
    el.parentElement.style.color = live ? 'var(--inf)' : 'var(--err)';
}

function esc(s) {
    if (!s) return '';
    return String(s).replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;');
}

function fmt(n) {
    if (n >= 1_000_000) return (n/1_000_000).toFixed(1)+'M';
    if (n >= 1_000)     return (n/1_000).toFixed(1)+'k';
    return String(n);
}

function fmtUptime(s) {
    const h = Math.floor(s/3600), m = Math.floor((s%3600)/60), sec = s%60;
    return `${h}h ${m}m ${sec}s`;
}
</script>
</body>
</html>
""";
}
