using System.Reflection;

namespace SinkSharp.Sinks.Dashboard.Server;

/// <summary>
/// The dashboard SPA — a single self-contained HTML file served by the
/// embedded Kestrel server. No build step, no node_modules, no CDN required
/// for the core UI. SignalR client loaded from CDN.
///
/// Auth mode is injected at serve time by replacing __AUTH_MODE__ with
/// 'none', 'token', or 'bearer' — the JS uses this to decide how to
/// send tokens to the hub and stats endpoints.
///
/// The footer's "SinkSharp vX.Y.Z · Dashboard vX.Y.Z" string is injected the
/// same way, via __CORE_VERSION__ and __DASHBOARD_VERSION__ (see
/// <see cref="CoreVersion"/> and <see cref="DashboardVersion"/>) rather than
/// hardcoded here. Both are read via reflection from the assembly actually
/// loaded at runtime, so neither ever drifts out of date when a package ships
/// a new version.
/// </summary>
internal static class DashboardHtml
{
    /// <summary>
    /// The version of SinkSharp.Core actually loaded at runtime, read from
    /// the referenced Core assembly rather than hardcoded, so this never
    /// drifts out of date when Core ships a new version on its own.
    /// </summary>
    internal static readonly string CoreVersion = GetVersion(typeof(SinkSharp.Core.SinkSharpLogger).Assembly);

    /// <summary>
    /// The version of SinkSharp.Sinks.Dashboard itself, read from this same
    /// assembly rather than hardcoded, so the footer never drifts out of date
    /// when the Dashboard package ships a new version.
    /// </summary>
    internal static readonly string DashboardVersion = GetVersion(typeof(DashboardHtml).Assembly);

    private static string GetVersion(Assembly asm)
    {
        var informational = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        // Strip a SourceLink/deterministic-build commit suffix like "+abcdef1" if present.
        if (!string.IsNullOrEmpty(informational))
        {
            var plusIndex = informational.IndexOf('+');
            return plusIndex >= 0 ? informational[..plusIndex] : informational;
        }

        return asm.GetName().Version?.ToString() ?? "unknown";
    }

    public static string Content = """
<!DOCTYPE html>
<html lang="en">
<head>
<meta charset="UTF-8"/>
<meta name="viewport" content="width=device-width,initial-scale=1"/>
<title>SinkSharp Dashboard</title>
<script src="https://cdnjs.cloudflare.com/ajax/libs/microsoft-signalr/8.0.0/signalr.min.js"></script>
<style>
:root{
  --bg:#0d1117;--bg2:#161b24;--bg3:#1c2333;--bg4:#212840;
  --border:#2a3347;--border2:#374460;
  --text:#e2e8f2;--text2:#a0aec0;--muted:#64748b;
  --accent:#6366f1;--accent2:#818cf8;--accent3:#c7d2fe;
  --inf:#22c55e;--inf2:#86efac;
  --wrn:#f59e0b;--wrn2:#fcd34d;
  --err:#ef4444;--err2:#fca5a5;
  --dbg:#64748b;--dbg2:#94a3b8;
  --crt:#f97316;--crt2:#fdba74;
  --radius:5px;
  --mono:'JetBrains Mono','Fira Code','Cascadia Code',monospace;
  --sans:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,sans-serif;
}
[data-theme="light"]{
  --bg:#f1f5f9;--bg2:#ffffff;--bg3:#e8edf5;--bg4:#dde3ee;
  --border:#cbd5e1;--border2:#94a3b8;
  --text:#0f172a;--text2:#334155;--muted:#64748b;
  --accent:#4f46e5;--accent2:#6366f1;--accent3:#4338ca;
  --inf:#16a34a;--inf2:#15803d;
  --wrn:#b45309;--wrn2:#92400e;
  --err:#dc2626;--err2:#b91c1c;
  --dbg:#475569;--dbg2:#334155;
  --crt:#c2410c;--crt2:#9a3412;
}
*{box-sizing:border-box;margin:0;padding:0}
body{background:var(--bg);color:var(--text);font-family:var(--sans);font-size:12px;height:100vh;display:flex;flex-direction:column;overflow:hidden}

/* ── TOP BAR ── */
#topbar{display:grid;grid-template-columns:auto 1fr auto;align-items:center;height:42px;padding:0 14px;background:var(--bg2);border-bottom:1px solid var(--border);flex-shrink:0;gap:0}
#topbar-left{display:flex;align-items:center;gap:8px}
#topbar-center{display:flex;align-items:center;gap:6px;padding:0 8px}
#topbar-right{display:flex;align-items:center;gap:5px;justify-content:flex-end}
#logo{display:flex;align-items:center;gap:7px;cursor:default;margin-right:2px}
.logo-img{width:24px;height:24px;border-radius:5px;flex-shrink:0;object-fit:contain}
#logo-text{font-size:13px;font-weight:700;letter-spacing:-.3px;color:var(--text)}
#logo .spark{color:var(--accent2)}
.tb-sep{width:1px;height:18px;background:var(--border2);margin:0 4px;flex-shrink:0}
.tb-pill{display:flex;align-items:center;gap:5px;padding:3px 9px;border-radius:20px;font-size:11px;font-weight:500;border:1px solid var(--border2);background:var(--bg3);white-space:nowrap}
.tb-pill .dot{width:6px;height:6px;border-radius:50%;background:currentColor;flex-shrink:0}
.tb-pill.live{color:var(--inf);border-color:rgba(34,197,94,.19)}
.tb-pill.live .dot{animation:blink 2s infinite}
@keyframes blink{0%,100%{opacity:1}50%{opacity:.3}}
.tb-pill.warn{color:var(--wrn);border-color:rgba(245,158,11,.19)}
.tb-pill.warn .dot{animation:blink 1.2s infinite}
.tb-pill.err-pill{color:var(--err);border-color:rgba(239,68,68,.19)}
.tb-pill.dim{color:var(--text2)}
#topbar-right{margin-left:auto;display:flex;align-items:center;gap:6px}
.tb-btn{display:flex;align-items:center;gap:4px;padding:4px 9px;border:1px solid var(--border2);border-radius:var(--radius);background:transparent;color:var(--text2);font-size:11px;cursor:pointer;font-family:var(--sans);white-space:nowrap;transition:all .12s}
.tb-btn:hover{background:var(--bg3);color:var(--text);border-color:var(--border2)}
.tb-btn.on{background:var(--bg4);color:var(--accent2);border-color:rgba(99,102,241,.38)}
.tb-btn.pause-on{background:rgba(245,158,11,.09);color:var(--wrn);border-color:rgba(245,158,11,.31)}
.tb-btn svg{width:13px;height:13px;stroke:currentColor;fill:none;stroke-width:1.8;stroke-linecap:round;stroke-linejoin:round;flex-shrink:0}

/* ── TOKEN BAR ── */
#token-bar{display:none;align-items:center;gap:8px;padding:5px 14px;background:var(--bg2);border-bottom:1px solid var(--border);flex-shrink:0}
#token-bar-msg{font-size:11px;color:var(--text2);white-space:nowrap}
#token-input{flex:1;max-width:360px;padding:4px 8px;border:1px solid var(--border2);border-radius:var(--radius);background:var(--bg3);color:var(--text);font-size:11px;font-family:var(--mono);outline:none}
#token-input:focus{border-color:var(--accent)}
.token-apply{padding:4px 12px;background:var(--accent);color:#fff;border:none;border-radius:var(--radius);cursor:pointer;font-size:11px;font-family:var(--sans);white-space:nowrap}
.token-apply:hover{background:var(--accent2)}

/* ── STATS BAR ── */
#statsbar{display:flex;align-items:stretch;height:30px;background:var(--bg2);border-bottom:1px solid var(--border);flex-shrink:0;padding:0 2px}
.st{display:flex;align-items:center;gap:7px;padding:0 14px;border-right:1px solid var(--border);cursor:default}
.st:last-child{border-right:none;margin-left:auto}
.st-lbl{font-size:10px;color:var(--muted);letter-spacing:.3px;text-transform:uppercase}
.st-val{font-size:11px;font-weight:600;font-family:var(--mono)}
.st-val.c-err{color:var(--err)}
.st-val.c-wrn{color:var(--wrn)}
.st-val.c-ok{color:var(--inf)}
.st-val.c-dim{color:var(--text2)}
.st-val.c-acc{color:var(--accent2)}

/* ── LAYOUT ── */
#layout{display:flex;flex:1;overflow:hidden}

/* ── SIDEBAR ── */
#sidebar{width:168px;flex-shrink:0;background:var(--bg2);border-right:1px solid var(--border);display:flex;flex-direction:column;overflow:hidden}
.sb-hd{padding:8px 12px 3px;font-size:9.5px;color:var(--muted);text-transform:uppercase;letter-spacing:.5px;font-weight:600}
.sb-lf{display:flex;align-items:center;justify-content:space-between;padding:5px 10px 5px 12px;cursor:pointer;border-left:2px solid transparent;transition:all .1s}
.sb-lf:hover{background:var(--bg3)}
.sb-lf.active{background:var(--bg3);border-left-color:var(--accent)}
.sb-lf-l{display:flex;align-items:center;gap:7px}
.lf-pip{width:6px;height:6px;border-radius:50%;flex-shrink:0}
.lf-nm{font-size:11px;font-weight:500;color:var(--text2)}
.sb-lf.active .lf-nm{color:var(--text)}
.lf-ct{font-size:10px;color:var(--muted);font-family:var(--mono);padding:1px 5px;border-radius:10px;background:var(--bg)}
.lf-ct.has-err{background:rgba(239,68,68,.1);color:var(--err)}
.lf-ct.has-wrn{background:rgba(245,158,11,.1);color:var(--wrn)}
.sb-sep{height:1px;background:var(--border);margin:6px 0}
.svc-wrap{flex:1;overflow-y:auto;padding:0 0 6px}
.svc-row{display:flex;align-items:center;justify-content:space-between;padding:5px 10px 5px 12px;cursor:pointer;border-left:2px solid transparent;transition:all .1s}
.svc-row:hover{background:var(--bg3)}
.svc-row.active{background:var(--bg3);border-left-color:var(--accent2)}
.svc-nm{font-size:11px;color:var(--text2);overflow:hidden;text-overflow:ellipsis;white-space:nowrap;flex:1}
.svc-row.active .svc-nm{color:var(--accent2)}
.svc-ct{font-size:10px;color:var(--muted);font-family:var(--mono)}
.sb-foot{padding:6px 10px;border-top:1px solid var(--border)}
.sb-ver{font-size:9px;color:var(--muted);text-align:center}

/* ── MAIN ── */
#main{flex:1;display:flex;flex-direction:column;overflow:hidden;position:relative}

/* ── SEARCH BAR ── */
#searchbar{display:flex;align-items:center;gap:6px;padding:5px 10px;background:var(--bg2);border-bottom:1px solid var(--border);flex-shrink:0}
.srch-box{display:flex;align-items:center;gap:6px;flex:1;background:var(--bg3);border:1px solid var(--border2);border-radius:var(--radius);padding:4px 8px;transition:border-color .12s}
.srch-box:focus-within{border-color:rgba(99,102,241,.5)}
.srch-icon{color:var(--muted);flex-shrink:0}
.srch-icon svg{width:13px;height:13px;stroke:currentColor;fill:none;stroke-width:1.8;stroke-linecap:round;stroke-linejoin:round}
#search-input{background:none;border:none;outline:none;color:var(--text);font-size:11.5px;flex:1;font-family:var(--sans)}
.regex-btn{background:none;border:1px solid var(--border);border-radius:3px;padding:0 5px;font-size:10px;font-family:var(--mono);cursor:pointer;color:var(--text2);line-height:1.6;margin-right:4px}
.regex-btn.active{background:var(--accent2);border-color:var(--accent2);color:#fff}
.regex-btn.invalid{border-color:var(--err);color:var(--err)}
#search-input::placeholder{color:var(--muted)}
.srch-tags{display:flex;gap:4px;align-items:center;flex-wrap:nowrap}
.srch-tag{display:flex;align-items:center;gap:3px;padding:2px 6px;background:rgba(99,102,241,.13);border:1px solid rgba(99,102,241,.25);border-radius:3px;font-size:10px;color:var(--accent2);white-space:nowrap;cursor:default}
.srch-tag .xt{cursor:pointer;color:var(--text2);font-size:11px;line-height:1;margin-left:2px}
.srch-tag .xt:hover{color:var(--err)}
.sb-acts{display:flex;gap:4px;flex-shrink:0}
.sa{display:flex;align-items:center;gap:4px;padding:4px 8px;border:1px solid var(--border2);border-radius:var(--radius);background:transparent;color:var(--text2);font-size:11px;cursor:pointer;font-family:var(--sans);white-space:nowrap;transition:all .12s}
#time-filter{display:flex;gap:2px;flex-shrink:0}
.tf{padding:3px 8px;border:1px solid var(--border);border-radius:var(--radius);background:transparent;color:var(--text2);font-size:11px;cursor:pointer;font-family:var(--sans);white-space:nowrap;transition:all .12s}
.tf:hover{background:var(--bg3);color:var(--text)}
.tf.on{background:var(--bg4);color:var(--accent2);border-color:rgba(99,102,241,.4)}
.sa:hover{background:var(--bg3);color:var(--text)}
.sa.pause-on{background:rgba(245,158,11,.09);border-color:rgba(245,158,11,.31);color:var(--wrn)}
.sa.clr:hover{border-color:rgba(239,68,68,.31);color:var(--err)}

/* Property filter panel */
#prop-filter-wrap{position:relative;display:inline-block}
#prop-filter-panel{display:none;position:absolute;top:calc(100% + 4px);right:0;z-index:200;background:var(--bg2);border:1px solid var(--border2);border-radius:var(--radius);padding:10px;min-width:260px;box-shadow:0 4px 16px rgba(0,0,0,.2)}
#prop-filter-panel.open{display:block}
#prop-filter-panel h5{font-size:11px;font-weight:600;color:var(--text2);margin-bottom:8px;text-transform:uppercase;letter-spacing:.05em}
.pf-row{display:flex;gap:6px;align-items:center;margin-bottom:6px}
.pf-sel,.pf-inp{font-size:12px;background:var(--bg3);border:1px solid var(--border2);border-radius:4px;color:var(--text);padding:3px 7px;outline:none}
.pf-sel{flex:0 0 110px}.pf-inp{flex:1;min-width:0}
.pf-add{padding:3px 8px;font-size:11px;background:var(--accent);border:none;border-radius:4px;color:#fff;cursor:pointer}
#active-prop-filters{display:flex;flex-direction:column;gap:4px;margin-top:6px}
.pf-badge{display:flex;align-items:center;gap:4px;font-size:11px;background:var(--bg4);border:1px solid var(--border2);border-radius:4px;padding:2px 7px;color:var(--accent2)}
.pf-badge button{background:none;border:none;cursor:pointer;color:var(--text3);font-size:12px;padding:0;line-height:1}

/* Bookmarks */
#pinned-section{display:none;border-bottom:1px solid var(--border);background:var(--bg2)}
#pinned-header{display:flex;align-items:center;gap:8px;padding:5px 10px;font-size:11px;font-weight:600;color:var(--text2);cursor:pointer;user-select:none}
#pinned-header:hover{color:var(--text)}
#pinned-count{background:var(--accent);color:#fff;border-radius:10px;padding:1px 6px;font-size:10px}
#pinned-list{padding:0 6px 6px}
.pinned-row{display:flex;align-items:center;gap:6px;padding:4px 6px;border-radius:4px;cursor:pointer;font-size:12px;background:var(--bg3);margin-bottom:3px;border:1px solid var(--border2)}
.pinned-row:hover{border-color:var(--accent)}
.pinned-row-msg{flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:var(--text2)}
.pinned-row-lvl{font-size:10px;font-weight:700;opacity:.8}
.pinned-unpin{background:none;border:none;cursor:pointer;color:var(--text3);font-size:13px;padding:0;line-height:1;flex-shrink:0}
.pinned-unpin:hover{color:var(--err)}
.log-row .bookmark-btn{display:none;background:none;border:none;cursor:pointer;color:var(--text3);font-size:12px;padding:0 3px;line-height:1;flex-shrink:0}
/* Pinned-only mode */
/* Pinned toolbar buttons — enabled/highlighted when pins exist */
#btn-pinned-only.on,#btn-pinned-view.on{background:rgba(245,158,11,.12);color:var(--wrn);border-color:rgba(245,158,11,.45)}
#btn-pinned-only:not([disabled]):hover,#btn-pinned-view:not([disabled]):hover{background:var(--bg3);color:var(--text)}
#pinned-view{display:none;flex:1;overflow-y:auto;font-family:var(--mono)}
#pinned-view .pv-empty{padding:32px;text-align:center;color:var(--text3);font-size:13px}
#pinned-view .pv-row{display:flex;align-items:flex-start;gap:8px;padding:8px 10px;border-bottom:1px solid var(--border);cursor:pointer;transition:background .1s}
#pinned-view .pv-row:hover{background:var(--bg2)}
#pinned-view .pv-row.selected{background:var(--bg4)}
#pinned-view .pv-meta{display:flex;align-items:center;gap:6px;flex-shrink:0;min-width:130px}
#pinned-view .pv-time{font-size:10px;color:var(--text3)}
#pinned-view .pv-msg{flex:1;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;font-size:12px;color:var(--text2)}
#pinned-view .pv-cat{font-size:10px;color:var(--text3);flex-shrink:0;max-width:120px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}
#pinned-view .pv-unpin{background:none;border:none;cursor:pointer;color:var(--text3);font-size:12px;padding:0 4px;flex-shrink:0}
#pinned-view .pv-unpin:hover{color:var(--err)}
/* Visual indicator that pinned-only filter is active in main log list */
#log-list.pinned-only-mode .log-row:not(.bookmarked){opacity:0.18;pointer-events:none}
.log-row:hover .bookmark-btn{display:inline}
.log-row.bookmarked .bookmark-btn{display:inline;color:#f59e0b}
.sa svg{width:12px;height:12px;stroke:currentColor;fill:none;stroke-width:1.8;stroke-linecap:round;stroke-linejoin:round;flex-shrink:0}

/* ── LOG LIST HEADER ── */
#log-header{display:grid;grid-template-columns:64px 34px minmax(0,1fr) 128px 22px;gap:0;padding:3px 12px;background:var(--bg3);border-bottom:1px solid var(--border);flex-shrink:0}
.lh{font-size:9.5px;color:var(--muted);text-transform:uppercase;letter-spacing:.4px;font-weight:600}
.lh.right{text-align:right}

/* ── LOG LIST ── */
#log-list{flex:1;overflow-y:auto;font-family:var(--mono)}
.log-row{display:grid;grid-template-columns:64px 34px minmax(0,1fr) 128px 22px;gap:0 8px;padding:3px 12px;border-bottom:1px solid rgba(37,45,63,.2);cursor:pointer;align-items:center;min-height:24px;transition:background .08s}
.log-row:hover{background:var(--bg3)}
.log-row.selected{background:rgba(99,102,241,.07);border-left:2px solid var(--accent)}
.log-row.selected .log-time{padding-left:0}
.log-row.row-new{animation:rowflash .5s ease-out}
@keyframes rowflash{from{background:rgba(99,102,241,.16)}to{background:transparent}}
.log-time{color:var(--muted);font-size:10.5px;white-space:nowrap}
.log-lvl{font-size:10px;font-weight:700;letter-spacing:.2px;text-align:center;padding:1px 3px;border-radius:3px}
.lvl-INF{color:var(--inf);background:rgba(34,197,94,.08)}
.lvl-WRN{color:var(--wrn);background:rgba(245,158,11,.08)}
.lvl-ERR{color:var(--err);background:rgba(239,68,68,.08)}
.lvl-CRT{color:var(--crt);background:rgba(249,115,22,.08)}
.lvl-DBG{color:var(--dbg2);background:rgba(74,85,104,.08)}
.log-msg{font-size:11.5px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:var(--text)}
.log-msg.c-err{color:var(--err2)}
.log-msg.c-wrn{color:var(--wrn2)}
.log-msg.c-crt{color:var(--crt2)}
.log-svc{color:var(--text2);font-size:10px;text-align:right;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}

/* ── NEW EVENTS BANNER ── */
#new-banner{display:none;position:absolute;bottom:10px;left:50%;transform:translateX(-50%);background:var(--accent);color:#fff;font-size:11px;font-weight:600;padding:5px 16px;border-radius:20px;cursor:pointer;z-index:20;white-space:nowrap;box-shadow:0 4px 16px rgba(99,102,241,.33)}
#new-banner:hover{background:var(--accent2)}
#hist-bar{display:none;align-items:center;justify-content:center;gap:10px;height:26px;flex-shrink:0;background:var(--bg2);border-top:1px solid var(--border);font-size:11px;color:var(--muted)}
#hist-bar button{background:var(--bg3);border:1px solid var(--border);color:var(--text2);font-size:11px;padding:2px 10px;border-radius:4px;cursor:pointer}
#hist-bar button:hover{border-color:var(--accent)}
#hist-bar button:disabled{opacity:.5;cursor:default}

/* ── EMPTY STATE ── */
#empty-state{display:flex;flex-direction:column;align-items:center;justify-content:center;flex:1;color:var(--muted);gap:8px}
#empty-state svg{opacity:.25;width:36px;height:36px;stroke:currentColor;fill:none;stroke-width:1.5}

/* ── DETAIL PANEL ── */
#detail-panel{height:260px;flex-shrink:0;border-top:1px solid var(--border);background:var(--bg2);display:flex;flex-direction:column;overflow:hidden}
#detail-tabs{display:flex;border-bottom:1px solid var(--border);flex-shrink:0;height:30px}
.dtab{flex:1;display:flex;align-items:center;justify-content:center;font-size:11px;color:var(--text2);cursor:pointer;border-bottom:2px solid transparent;transition:all .12s}
.dtab:hover{color:var(--text)}
.dtab.active{color:var(--accent2);border-bottom-color:var(--accent)}
#detail-body{flex:1;overflow-y:auto;padding:10px 14px}
.d-empty{color:var(--muted);font-size:11.5px}
.d-hdr{display:flex;align-items:center;justify-content:space-between;margin-bottom:10px}
.d-badge{display:inline-flex;align-items:center;padding:2px 8px;border-radius:3px;font-size:11px;font-weight:700;font-family:var(--mono)}
.d-badge.INF{background:rgba(34,197,94,.1);color:var(--inf);border:1px solid rgba(34,197,94,.22)}
.d-badge.WRN{background:rgba(245,158,11,.1);color:var(--wrn);border:1px solid rgba(245,158,11,.22)}
.d-badge.ERR{background:rgba(239,68,68,.1);color:var(--err);border:1px solid rgba(239,68,68,.22)}
.d-badge.CRT{background:rgba(249,115,22,.1);color:var(--crt);border:1px solid rgba(249,115,22,.22)}
.d-badge.DBG{background:rgba(74,85,104,.1);color:var(--dbg2);border:1px solid rgba(74,85,104,.22)}
.d-actions{display:flex;gap:4px}
.d-act{padding:3px 8px;border:1px solid var(--border2);border-radius:var(--radius);background:transparent;color:var(--text2);font-size:10.5px;cursor:pointer;font-family:var(--sans);transition:all .1s}
.d-act:hover{background:var(--bg3);color:var(--text)}
.d-msg{font-size:12px;font-family:var(--sans);margin-bottom:10px;line-height:1.5;color:var(--text)}
.d-grid{display:grid;grid-template-columns:110px 1fr;gap:3px 10px;margin-bottom:10px}
.d-k{font-size:10.5px;color:var(--text2);align-self:start;padding-top:1px}
.d-v{font-size:10.5px;color:var(--text);font-family:var(--mono);word-break:break-all;min-width:0}
.d-v.corr-wrap{display:flex;align-items:center;gap:4px}
.d-v.corr{color:var(--accent2);cursor:pointer;text-decoration:underline dotted}
.d-v.corr:hover{color:var(--accent3)}
.corr-copy{background:none;border:1px solid var(--border);border-radius:3px;padding:0 4px;font-size:11px;cursor:pointer;color:var(--text2);line-height:1.4}
.corr-copy:hover{background:var(--hover-bg);color:var(--text)}
.corr-copied{color:var(--ok)!important}
.d-sect{font-size:9.5px;color:var(--muted);text-transform:uppercase;letter-spacing:.4px;font-weight:600;margin:8px 0 4px}
.prop-tbl{display:grid;grid-template-columns:130px 1fr;gap:0;width:100%}
.prop-row{display:contents}
.p-key{font-size:10.5px;color:var(--text2);font-family:var(--mono);padding:3px 8px 3px 0;border-bottom:1px solid rgba(37,45,63,.2);overflow:hidden;text-overflow:ellipsis;white-space:nowrap;min-width:0}
.p-val{font-size:10.5px;color:var(--text);font-family:var(--mono);padding:3px 0;border-bottom:1px solid rgba(37,45,63,.2);word-break:break-all;min-width:0}
.prop-row:last-child .p-key,.prop-row:last-child .p-val{border-bottom:none}
.stack-box{background:var(--bg3);border:1px solid rgba(239,68,68,.19);border-radius:var(--radius);padding:7px 9px;font-size:10px;font-family:var(--mono);color:var(--err2);overflow-x:auto;white-space:pre;margin-top:4px;line-height:1.6;max-height:100px}

/* ── FOOTER ── */
#footer{height:22px;background:var(--bg2);border-top:1px solid var(--border);display:flex;align-items:center;padding:0 12px;gap:14px;flex-shrink:0}
.ft-item{font-size:10px;color:var(--muted)}
.ft-item b{color:var(--text2);font-weight:500}
.ft-item.right{margin-left:auto}

/* ── ANALYTICS PANEL (v1.2) ── */
#analytics-panel{display:none;gap:14px;padding:10px 14px;background:var(--bg2);border-bottom:1px solid var(--border);flex-shrink:0}
#analytics-panel.open{display:flex}
.an-card{flex:1;min-width:0;background:var(--bg3);border:1px solid var(--border);border-radius:var(--radius);padding:8px 10px}
.an-hd{font-size:9.5px;color:var(--muted);text-transform:uppercase;letter-spacing:.4px;font-weight:600;margin-bottom:6px}
.an-body{display:flex;align-items:center;gap:12px}
.an-legend{display:flex;flex-direction:column;gap:3px;font-size:11px;flex:1}
.an-leg-item{display:flex;align-items:center;gap:5px;cursor:pointer;padding:1px 4px;border-radius:3px;transition:background .1s}
.an-leg-item:hover{background:var(--bg4)}
.an-leg-dot{width:8px;height:8px;border-radius:50%;flex-shrink:0}
.an-leg-ct{margin-left:auto;font-family:var(--mono);color:var(--text2)}
.svc-breakdown{flex-direction:column;align-items:stretch;gap:5px;width:100%}
.svc-bar-row{display:flex;align-items:center;gap:7px;cursor:pointer;font-size:11px;padding:1px 2px;border-radius:3px}
.svc-bar-row:hover{background:var(--bg4)}
.svc-bar-name{width:92px;flex-shrink:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;color:var(--text2)}
.svc-bar-track{flex:1;height:7px;background:var(--bg);border-radius:4px;overflow:hidden}
.svc-bar-fill{height:100%;background:var(--accent2);border-radius:4px}
.svc-bar-fill.has-err{background:var(--err)}
.svc-bar-ct{width:34px;text-align:right;flex-shrink:0;font-family:var(--mono);color:var(--muted)}

/* ── SAVED VIEWS / RANGE / ALERTS POPUPS (v1.2) — share prop-filter-panel's look ── */
#views-panel,#alerts-panel{display:none;position:absolute;top:calc(100% + 4px);right:0;z-index:200;background:var(--bg2);border:1px solid var(--border2);border-radius:var(--radius);padding:10px;min-width:240px;box-shadow:0 4px 16px rgba(0,0,0,.2)}
#range-panel{display:none;position:absolute;top:calc(100% + 4px);right:0;z-index:200;background:var(--bg2);border:1px solid var(--border2);border-radius:var(--radius);padding:10px;min-width:220px;box-shadow:0 4px 16px rgba(0,0,0,.2)}
#views-panel.open,#range-panel.open,#alerts-panel.open{display:block}
#views-panel h5,#range-panel h5,#alerts-panel h5{font-size:11px;font-weight:600;color:var(--text2);margin-bottom:8px;text-transform:uppercase;letter-spacing:.05em}
.view-row{display:flex;align-items:center;justify-content:space-between;gap:4px;font-size:11px;background:var(--bg4);border:1px solid var(--border2);border-radius:4px;padding:3px 7px;color:var(--accent2);cursor:pointer;margin-bottom:4px}
.view-row:hover{border-color:var(--accent)}
.view-row button{background:none;border:none;cursor:pointer;color:var(--text3);font-size:12px;padding:0;line-height:1}
.alert-note{margin-top:8px;font-size:10px;color:var(--muted);line-height:1.5}
.alert-note code{font-family:var(--mono);color:var(--text2)}
#alerts-badge{display:none;color:var(--err);margin-right:2px}

/* scrollbar */
::-webkit-scrollbar{width:4px;height:4px}
::-webkit-scrollbar-track{background:transparent}
::-webkit-scrollbar-thumb{background:var(--border2);border-radius:4px}
::-webkit-scrollbar-thumb:hover{background:var(--muted)}
</style>
</head>
<body>

<!-- TOP BAR -->
<div id="topbar">
  <div id="topbar-left">
    <div id="logo">
      <img class="logo-img" src="data:image/png;base64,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" alt="SinkSharp"/>
      <span id="logo-text">Sink<span class="spark">Sharp</span></span>
    </div>
    <div class="tb-sep"></div>
    <div class="tb-pill live"><span class="dot"></span><span id="stat-status">Connecting…</span></div>
    <div class="tb-pill err-pill" id="pill-err" style="display:none"><span id="stat-errors">0</span> errors</div>
    <div class="tb-pill warn" id="pill-wrn" style="display:none"><span id="stat-warns">0</span> warns</div>
    <div class="tb-pill dim"><span id="stat-queue">0</span> queued</div>
  </div>
  <div id="topbar-center">
    <div class="tb-pill dim" id="pill-auth" style="display:none"></div>
    <div class="tb-pill warn" id="pill-expiry" style="display:none"></div>
  </div>
  <div id="topbar-right">
    <div id="stat-uptime" style="font-size:10px;color:var(--muted)"></div>
    <button class="tb-btn on" id="btn-autoscroll" onclick="toggleAutoScroll()" title="Auto-scroll">
      <svg viewBox="0 0 24 24"><polyline points="17 11 12 6 7 11"/><polyline points="17 18 12 13 7 18"/></svg>
      Scroll
    </button>
    <button class="tb-btn" id="btn-pause" onclick="togglePause()" title="Pause stream">
      <svg id="pause-icon" viewBox="0 0 24 24"><rect x="6" y="4" width="4" height="16"/><rect x="14" y="4" width="4" height="16"/></svg>
      <svg id="play-icon" viewBox="0 0 24 24" style="display:none"><polygon points="5 3 19 12 5 21 5 3"/></svg>
      <span id="pause-label">Pause</span>
    </button>
    <button class="tb-btn" onclick="exportLogs()" title="Export visible logs as JSON" style="color:var(--accent2);border-color:rgba(99,102,241,.35)">
      <svg viewBox="0 0 24 24"><path d="M21 15v4a2 2 0 01-2 2H5a2 2 0 01-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" y1="15" x2="12" y2="3"/></svg>
      JSON
    </button>
    <button class="tb-btn" onclick="exportCsv()" title="Export visible logs as CSV" style="color:var(--accent2);border-color:rgba(99,102,241,.35)">
      <svg viewBox="0 0 24 24"><path d="M21 15v4a2 2 0 01-2 2H5a2 2 0 01-2-2v-4"/><polyline points="7 10 12 15 17 10"/><line x1="12" y1="15" x2="12" y2="3"/></svg>
      CSV
    </button>
    <button class="tb-btn" id="btn-token-clear" onclick="clearToken()" style="display:none" title="Clear token">
      🔑 Token ✕
    </button>
    <div id="prop-filter-wrap">
      <button class="tb-btn" id="btn-prop-filter" onclick="togglePropFilterPanel()" title="Filter by property">
        <svg viewBox="0 0 24 24"><line x1="4" y1="6" x2="20" y2="6"/><line x1="8" y1="12" x2="16" y2="12"/><line x1="12" y1="18" x2="12" y2="18"/></svg>
        Props
      </button>
      <div id="prop-filter-panel">
        <h5>Filter by property</h5>
        <div class="pf-row">
          <select id="pf-key" class="pf-sel"><option value="">— key —</option></select>
          <input  id="pf-val" class="pf-inp" placeholder="value…" onkeydown="if(event.key==='Enter')addPropFilter()"/>
          <button class="pf-add" onclick="addPropFilter()">+</button>
        </div>
        <div id="active-prop-filters"></div>
      </div>
    </div>
    <button class="tb-btn" id="btn-pinned-only" onclick="togglePinnedOnly()" title="Show only pinned events" disabled style="opacity:.4;cursor:default">★ Only</button>
    <button class="tb-btn" id="btn-pinned-view" onclick="togglePinnedView()" title="Toggle pinned view" disabled style="opacity:.4;cursor:default">⊞ Pinned</button>
    <button class="tb-btn" id="btn-analytics" onclick="toggleAnalytics()" title="Toggle analytics panel">📊 Insights</button>
    <div id="views-wrap" style="position:relative;display:inline-block">
      <button class="tb-btn" id="btn-views" onclick="toggleViewsPanel()" title="Saved views">👁 Views</button>
      <div id="views-panel">
        <h5>Saved views</h5>
        <div id="views-list"></div>
        <button class="pf-add" style="width:100%;margin-top:6px" onclick="saveCurrentView()">+ Save current filters</button>
      </div>
    </div>
    <div id="alerts-wrap" style="position:relative;display:inline-block">
      <button class="tb-btn" id="btn-alerts" onclick="toggleAlertsPanel()" title="Alert rules">🔔<span id="alerts-badge">●</span> Alerts</button>
      <div id="alerts-panel">
        <h5>Browser alert rule</h5>
        <div class="pf-row">
          <span style="font-size:11px;color:var(--text2);flex:0 0 72px">Notify on</span>
          <select id="al-level" class="pf-sel" style="flex:1">
            <option value="ERR">Errors (+ Critical)</option>
            <option value="WRN">Warnings (+ Errors, Critical)</option>
          </select>
        </div>
        <div class="pf-row">
          <span style="font-size:11px;color:var(--text2);flex:0 0 72px">Threshold</span>
          <input id="al-count" type="number" min="1" value="5" class="pf-inp" style="max-width:56px"/>
          <span style="font-size:11px;color:var(--text2)">in</span>
          <input id="al-window" type="number" min="1" value="5" class="pf-inp" style="max-width:48px"/>
          <span style="font-size:11px;color:var(--text2)">min</span>
        </div>
        <button class="pf-add" style="width:100%" onclick="saveAlertRule()">Enable</button>
        <button class="pf-add" style="width:100%;margin-top:4px;background:transparent;color:var(--text2);border:1px solid var(--border2)" onclick="disableAlertRule()">Disable</button>
        <div id="alert-status" style="margin-top:8px;font-size:11px;color:var(--text2)"></div>
        <div class="alert-note">Fires a browser notification while this tab is open. For Slack/Teams delivery, wire <code>SinkSharp.Alerting</code>'s <code>AlertRule</code> + <code>AlertingSink</code> in code — this panel doesn't require that package and won't do anything if it isn't installed.</div>
      </div>
    </div>
    <button class="tb-btn" id="btn-theme" onclick="toggleTheme()" title="Toggle dark/light mode" style="padding:3px 8px;font-size:13px">🌙</button>
  </div>
</div>

<!-- TOKEN BAR -->
<div id="token-bar">
  <span id="token-bar-msg">🔒 Enter access token to view logs</span>
  <input id="token-input" type="password" placeholder="Paste token here…"
         onkeydown="if(event.key==='Enter'){applyToken(this.value);}"/>
  <button class="token-apply" onclick="applyToken(document.getElementById('token-input').value)">Apply</button>
</div>

<!-- STATS BAR -->
<div id="statsbar">
  <div class="st">
    <span class="st-lbl">Errors</span>
    <span class="st-val c-err" id="st-err">0</span>
  </div>
  <div class="st">
    <span class="st-lbl">Warnings</span>
    <span class="st-val c-wrn" id="st-wrn">0</span>
  </div>
  <div class="st">
    <span class="st-lbl">Info</span>
    <span class="st-val c-ok" id="st-inf">0</span>
  </div>
  <div class="st">
    <span class="st-lbl">Processed</span>
    <span class="st-val c-dim" id="st-proc">0</span>
  </div>
  <div class="st">
    <span class="st-lbl">Queued</span>
    <span class="st-val c-dim" id="st-q">0</span>
  </div>
  <div class="st">
    <span class="st-lbl">Dropped</span>
    <span class="st-val c-dim" id="st-drop">0</span>
  </div>
  <div class="st">
    <span class="st-lbl">Buffer</span>
    <span class="st-val c-acc" id="st-buf">0 / 500</span>
  </div>
</div>

<!-- ANALYTICS PANEL (v1.2) -->
<div id="analytics-panel">
  <div class="an-card">
    <div class="an-hd">Events by level</div>
    <div class="an-body">
      <svg id="donut-svg" viewBox="0 0 120 120" width="92" height="92"></svg>
      <div id="donut-legend" class="an-legend"></div>
    </div>
  </div>
  <div class="an-card">
    <div class="an-hd">Events by service</div>
    <div id="svc-breakdown" class="an-body svc-breakdown"></div>
  </div>
</div>

<!-- LAYOUT -->
<div id="layout">

  <!-- SIDEBAR -->
  <div id="sidebar">
    <div class="sb-hd" style="padding-top:10px">Level</div>
    <div class="sb-lf active" onclick="setLevel(this,'')">
      <div class="sb-lf-l"><div class="lf-pip" style="background:var(--text2)"></div><span class="lf-nm">All</span></div>
      <span class="lf-ct" id="cnt-all">0</span>
    </div>
    <div class="sb-lf" onclick="setLevel(this,'ERR')">
      <div class="sb-lf-l"><div class="lf-pip" style="background:var(--err)"></div><span class="lf-nm" style="color:var(--err2)">Error</span></div>
      <span class="lf-ct has-err" id="cnt-err">0</span>
    </div>
    <div class="sb-lf" onclick="setLevel(this,'CRT')">
      <div class="sb-lf-l"><div class="lf-pip" style="background:var(--crt)"></div><span class="lf-nm" style="color:var(--crt2)">Critical</span></div>
      <span class="lf-ct" id="cnt-crt">0</span>
    </div>
    <div class="sb-lf" onclick="setLevel(this,'WRN')">
      <div class="sb-lf-l"><div class="lf-pip" style="background:var(--wrn)"></div><span class="lf-nm" style="color:var(--wrn2)">Warning</span></div>
      <span class="lf-ct has-wrn" id="cnt-wrn">0</span>
    </div>
    <div class="sb-lf" onclick="setLevel(this,'INF')">
      <div class="sb-lf-l"><div class="lf-pip" style="background:var(--inf)"></div><span class="lf-nm" style="color:var(--inf2)">Info</span></div>
      <span class="lf-ct" id="cnt-inf">0</span>
    </div>
    <div class="sb-lf" onclick="setLevel(this,'DBG')">
      <div class="sb-lf-l"><div class="lf-pip" style="background:var(--dbg)"></div><span class="lf-nm" style="color:var(--dbg2)">Debug</span></div>
      <span class="lf-ct" id="cnt-dbg">0</span>
    </div>

    <div class="sb-sep"></div>
    <div class="sb-hd">Services</div>
    <div class="svc-wrap">
      <div class="svc-row active" onclick="filterBySvc(this,'')">
        <span class="svc-nm">All services</span>
        <span class="svc-ct" id="svc-all-ct">0</span>
      </div>
      <div id="service-list"></div>
    </div>

    <div class="sb-foot">
      <div class="sb-ver" id="sb-ver">v1.1.0</div>
    </div>
  </div>

  <!-- MAIN -->
  <div id="main">

    <!-- SEARCH BAR -->
    <div id="searchbar">
      <div class="srch-box">
        <div class="srch-icon"><svg viewBox="0 0 24 24"><circle cx="11" cy="11" r="8"/><path d="M21 21l-4.35-4.35"/></svg></div>
        <input id="search-input" placeholder="Search message, service, correlation ID…"
               oninput="applySearch()"/>
        <button id="regex-toggle" class="regex-btn" onclick="toggleRegex()" title="Toggle regex search (.*)" aria-label="Toggle regex">.*</button>
        <div class="srch-tags" id="srch-tags"></div>
      </div>
      <div id="time-filter">
        <button class="tf on" onclick="setTimeFilter(this,0)">All</button>
        <button class="tf" onclick="setTimeFilter(this,5)">5m</button>
        <button class="tf" onclick="setTimeFilter(this,30)">30m</button>
        <button class="tf" onclick="setTimeFilter(this,60)">1h</button>
        <div id="range-wrap" style="position:relative;display:inline-block">
          <button class="tf" id="btn-range" onclick="toggleRangePanel()" title="Custom time range">Range…</button>
          <div id="range-panel">
            <h5>Custom time range</h5>
            <div class="pf-row"><span style="font-size:11px;color:var(--text2);width:32px">From</span><input type="datetime-local" id="range-from" class="pf-inp"/></div>
            <div class="pf-row"><span style="font-size:11px;color:var(--text2);width:32px">To</span><input type="datetime-local" id="range-to" class="pf-inp"/></div>
            <button class="pf-add" style="width:100%" onclick="applyCustomRange()">Apply</button>
          </div>
        </div>
      </div>
      <div class="sb-acts">
        <button class="sa" id="btn-pause2" onclick="togglePause()" title="Pause/resume stream">
          <svg id="pause2-icon" viewBox="0 0 24 24"><rect x="6" y="4" width="4" height="16"/><rect x="14" y="4" width="4" height="16"/></svg>
          <span id="pause2-label">Pause</span>
        </button>
        <button class="sa clr" onclick="clearAll()" title="Clear all events">
          <svg viewBox="0 0 24 24"><polyline points="3 6 5 6 21 6"/><path d="M19 6l-1 14H6L5 6"/><path d="M10 11v6M14 11v6M9 6V4h6v2"/></svg>
          Clear
        </button>
      </div>
    </div>

    <!-- LOG LIST HEADER -->
    <div id="log-header">
      <span class="lh">Time</span>
      <span class="lh">Lvl</span>
      <span class="lh">Message</span>
      <span class="lh right">Service</span>
      <span class="lh"></span>
    </div>

    <!-- PINNED / BOOKMARKED EVENTS -->
    <div id="pinned-section">
      <div id="pinned-header" onclick="togglePinnedSection()">
        ★ Pinned <span id="pinned-count">0</span>
        <span id="pinned-chevron" style="margin-left:auto;font-size:10px">▼</span>
      </div>
      <div id="pinned-list"></div>
    </div>

    <!-- PINNED VIEW — full-screen pinned-only panel -->
    <div id="pinned-view">
      <div class="pv-empty" id="pv-empty">No pinned events yet. Click ☆ on any log row to pin it.</div>
    </div>

    <!-- LOG LIST -->
    <div id="log-list">
      <div id="empty-state">
        <svg viewBox="0 0 24 24"><path d="M9 12h6m-6 4h6m2 5H7a2 2 0 01-2-2V5a2 2 0 012-2h5.586a1 1 0 01.707.293l5.414 5.414a1 1 0 01.293.707V19a2 2 0 01-2 2z"/></svg>
        <span>Waiting for log events…</span>
      </div>
    </div>

    <!-- HISTORY BAR (v1.1) — pages older events in from the history store -->
    <div id="hist-bar">
      <span id="hist-info"></span>
      <button id="hist-btn" onclick="loadOlder()">Load older</button>
    </div>

    <!-- NEW EVENTS BANNER -->
    <div id="new-banner" onclick="resumeAndScroll()">▼ <span id="new-count">0</span> new events — click to resume</div>

    <!-- DETAIL PANEL -->
    <div id="detail-panel">
      <div id="detail-tabs">
        <div class="dtab active" onclick="switchTab(this,'tab-details')">Details</div>
        <div class="dtab" onclick="switchTab(this,'tab-props')">Properties</div>
        <div class="dtab" onclick="switchTab(this,'tab-stack')">Stack trace</div>
      </div>
      <div id="detail-body">
        <div class="d-empty" id="detail-empty">Select a log entry to inspect</div>
        <div id="tab-details" style="display:none"></div>
        <div id="tab-props" style="display:none"></div>
        <div id="tab-stack" style="display:none"></div>
      </div>
    </div>

  </div>
</div>

<!-- FOOTER -->
<div id="footer">
  <span class="ft-item">Buffer: <b id="ft-buf">0 / 500</b></span>
  <span class="ft-item">Showing: <b id="ft-show">0</b></span>
  <span class="ft-item">History: <b id="ft-hist">memory</b></span>
  <span class="ft-item" id="ft-corr" style="display:none">Corr: <b id="ft-corr-val"></b></span>
  <span class="ft-item" id="ft-svc" style="display:none">Service: <b id="ft-svc-val"></b></span>
  <span class="ft-item right">SinkSharp v__CORE_VERSION__ · Dashboard v__DASHBOARD_VERSION__</span>
</div>

<script>
// ══════════════════════════════════════════════════════════════════════
// AUTH MODE — injected by server at serve time
const AUTH_MODE = '__AUTH_MODE__';
const TOKEN_KEY = 'sinksharp_access_token';

function getToken() {
    if (AUTH_MODE === 'none') return '';
    const urlToken = new URLSearchParams(window.location.search).get('token');
    if (urlToken) {
        sessionStorage.setItem(TOKEN_KEY, urlToken);
        window.history.replaceState({}, '', window.location.pathname);
        return urlToken;
    }
    return sessionStorage.getItem(TOKEN_KEY) || '';
}

function clearToken() {
    sessionStorage.removeItem(TOKEN_KEY);
    window.location.reload();
}

function applyToken(val) {
    if (!val || !val.trim()) return;
    sessionStorage.setItem(TOKEN_KEY, val.trim());
    window.location.reload();
}

function getJwtExpiry(jwt) {
    try {
        const payload = JSON.parse(atob(jwt.split('.')[1].replace(/-/g,'+').replace(/_/g,'/')));
        return payload.exp ? payload.exp * 1000 : null;
    } catch { return null; }
}

function isTokenExpired(token) {
    if (AUTH_MODE !== 'bearer') return false;
    const exp = getJwtExpiry(token);
    return exp ? Date.now() > exp : false;
}

function scheduleExpiryWarning(token) {
    if (AUTH_MODE !== 'bearer') return;
    const exp = getJwtExpiry(token);
    if (!exp) return;
    const remaining = exp - Date.now();
    if (remaining <= 0) return;
    const pill = document.getElementById('pill-expiry');
    const mins = Math.round(remaining / 60000);
    if (pill && remaining < 3600000) {
        pill.style.display = 'flex';
        pill.textContent = `⚠️ token expires ${mins}m`;
    }
    if (remaining > 60000)
        setTimeout(() => showTokenBar('⚠️ Token expires in 60s — paste a new one to stay connected'), remaining - 60000);
    setTimeout(() => { sessionStorage.removeItem(TOKEN_KEY); showTokenBar('🔒 Session expired — paste a new token to continue'); }, remaining);
}

function showTokenBar(message) {
    const bar = document.getElementById('token-bar');
    const msg = document.getElementById('token-bar-msg');
    const clr = document.getElementById('btn-token-clear');
    if (bar) bar.style.display = 'flex';
    if (msg && message) msg.textContent = message;
    if (clr) clr.style.display = 'none';
}

function renderTokenUI() {
    if (AUTH_MODE === 'none') return;
    const token  = getToken();
    const pill   = document.getElementById('pill-auth');
    if (pill) { pill.style.display = 'flex'; pill.textContent = `🔑 auth: ${AUTH_MODE}`; }
    const bar    = document.getElementById('token-bar');
    const clrBtn = document.getElementById('btn-token-clear');
    const msg    = document.getElementById('token-bar-msg');
    if (!token) {
        if (bar) bar.style.display = 'flex';
        if (msg) msg.textContent = AUTH_MODE === 'bearer'
            ? '🔒 Paste your JWT Bearer token to view logs'
            : '🔒 Enter access token to view logs';
        if (clrBtn) clrBtn.style.display = 'none';
    } else if (isTokenExpired(token)) {
        sessionStorage.removeItem(TOKEN_KEY);
        if (bar) bar.style.display = 'flex';
        if (msg) msg.textContent = '🔒 Token expired — paste a new one';
        if (clrBtn) clrBtn.style.display = 'none';
    } else {
        if (bar) bar.style.display = 'none';
        if (clrBtn) clrBtn.style.display = 'inline-block';
        scheduleExpiryWarning(token);
    }
}

// Reconnect policy (v1.1).
//
// SignalR's default schedule (0 s, 2 s, 10 s, 30 s, then give up) restarts from zero after
// every successful reconnect. With a Redis backplane and Redis down, the server accepts
// the socket and then drops it — so each "successful" reconnect is retried immediately,
// about once a second, for as long as the page is open, and every attempt logs an error
// on the server. This policy backs off when connections die young, and never gives up,
// so the page recovers by itself once the backplane is back.
let _connUpAt = 0;      // when the current connection was established
let _flaps    = 0;      // consecutive connections that lasted under 30 s
const RECONNECT_POLICY = {
    nextRetryDelayInMilliseconds(ctx) {
        if (ctx.previousRetryCount === 0) {
            // A connection has just dropped: was it a short-lived one?
            // 30 s, not less: a backplane that is down can take 10 s or more to drop the socket.
            _flaps = (_connUpAt && Date.now() - _connUpAt < 30000) ? _flaps + 1 : 0;
        }
        const schedule = [0, 2000, 10000, 30000];
        const base  = schedule[Math.min(ctx.previousRetryCount, schedule.length - 1)];
        const flap  = _flaps ? Math.min(30000, 1000 * Math.pow(2, _flaps)) : 0;   // 2 s, 4 s, 8 s, 16 s, 30 s
        return Math.max(base, flap);
    }
};

function buildConnection() {
    const token = getToken();
    const base  = window.location.pathname.replace(/\/$/, '');
    const hubUrl = base + '/hub';
    if (!token || AUTH_MODE === 'none') {
        return new signalR.HubConnectionBuilder()
            .withUrl(hubUrl).withAutomaticReconnect(RECONNECT_POLICY).build();
    }
    if (AUTH_MODE === 'bearer') {
        return new signalR.HubConnectionBuilder()
            // accessTokenFactory is called on EVERY connect/reconnect attempt.
            // Must read from sessionStorage each time so a refreshed token
            // is picked up automatically on reconnect after expiry.
            .withUrl(hubUrl, { accessTokenFactory: () => getToken() })
            .withAutomaticReconnect(RECONNECT_POLICY).build();
    }
    return new signalR.HubConnectionBuilder()
        .withUrl(hubUrl + '?access_token=' + encodeURIComponent(token))
        .withAutomaticReconnect(RECONNECT_POLICY).build();
}

// ══════════════════════════════════════════════════════════════════════
// STATE
// ══════════════════════════════════════════════════════════════════════
let allEvents    = [];
let filtered     = [];
let pinnedIds    = new Set();   // v1.1 bookmarking — set of pinned event IDs
let propFilters  = [];          // v1.1 property filter — [{key, value}]
let pinnedOpen      = true;   // pinned section collapse state
let pinnedOnlyMode  = false;  // filter main list to pinned events only
let pinnedViewOpen  = false;  // full-screen pinned view replaces log list
let paused       = false;
let autoScroll   = true;
let pendingFlush = [];
let selectedId   = null;
let activeLevel  = '';
let activeSvc    = '';
let corrFilter   = '';
let searchTerm   = '';
let regexMode    = false;
let compiledRegex = null;
let pendingCount = 0;
let activeDetailTab = 'tab-details';
let bufCap = 500;
const statsUrl = window.location.pathname.replace(/\/$/, '') + '/stats';

// v1.1 history — older events paged in from the server-side history store
// (in-memory buffer by default, Redis Streams when configured).
const historyUrl      = window.location.pathname.replace(/\/$/, '') + '/history';
const HIST_PAGE       = 500;     // events requested per "Load older"
const HIST_MAX_EVENTS = 10000;   // most events the page will hold once history is loaded
const eventIds        = new Set();   // ids in allEvents — drops duplicates (reconnect replay, history overlap)
let maxEvents      = 2000;       // grows as history is loaded, up to HIST_MAX_EVENTS
let histCursor     = null;       // opaque position of the oldest event loaded so far
let histHasMore    = false;
let histStore      = 'memory';
let histLoading    = false;
let histPaged      = false;      // true once the user has paged — a reconnect must not rewind the cursor
let histStateSeen  = false;      // true once the hub has replayed and reported where history stands
let histFromFallback = false;    // true while what is on screen came from the HTTP fallback, not the hub
let histNote       = '';

// v1.1.0 — tracks whether the configured history store and the live broadcast group are
// actually reachable right now, as opposed to `histStore` (just the configured store's
// *name*, which /stats reports unconditionally and never changes once Redis goes down).
// The footer and the status pill read these, not the raw store name, to show the truth.
let liveAvailable    = true;
let historyAvailable = true;
let _catchUpTimer    = 0;
// Injected at serve time from DashboardOptions.ConfigureCatchUpPolling() / DashboardServer —
// Number(...) falls back to the same defaults if the placeholder was ever left unreplaced.
const CATCHUP_INTERVAL_MS = Number('__CATCHUP_INTERVAL_MS__') || 4000;
const CATCHUP_COUNT       = Number('__CATCHUP_COUNT__') || 200;

// While either signal is down, new events cannot reach this page over SignalR at all
// (a Redis-backed SignalR group send fails the same whether the viewer is on the same
// pod or a different one), so poll the plain-HTTP history endpoint instead.
function syncCatchUpPolling() {
    const degraded = !liveAvailable || !historyAvailable;
    if (degraded && !_catchUpTimer) {
        _catchUpTimer = setInterval(catchUpNewEvents, CATCHUP_INTERVAL_MS);
    } else if (!degraded && _catchUpTimer) {
        clearInterval(_catchUpTimer);
        _catchUpTimer = 0;
    }
}

// Pulls the newest page straight from the history store over plain HTTP (no SignalR
// involved) and merges in whatever is not already on screen. Runs only while degraded —
// this is what makes new events show up automatically instead of needing a manual refresh.
// Carries the active level/search/correlation filters, same as "Load older" — otherwise
// every tick would pull the unfiltered top of the store even while viewing a narrow filter.
async function catchUpNewEvents() {
    if (histLoading) return;
    try {
        const p = new URLSearchParams({ count: String(CATCHUP_COUNT) });
        if (activeLevel) p.set('level', activeLevel);
        if (corrFilter)  p.set('corr', corrFilter);
        if (searchTerm && !regexMode) p.set('q', searchTerm);

        const r = await fetch(historyUrl + '?' + p.toString(), { headers: authHeaders() });
        if (!r.ok) return;
        const d = await r.json();
        let gotNew = false;
        for (const e of (d.events || [])) {
            if (!e.id || eventIds.has(e.id)) continue;
            if (addEvent(e)) gotNew = true;
        }
        if (gotNew) renderAll();
    } catch { /* offline for now — the next tick tries again */ }
}

// ══════════════════════════════════════════════════════════════════════
// CONNECTION
// ══════════════════════════════════════════════════════════════════════
let conn = buildConnection();

conn.on('log', e => {
    if (paused) {
        pendingFlush.push(e);
        pendingCount++;
        document.getElementById('new-banner').style.display = 'flex';
        document.getElementById('new-count').textContent = pendingCount;
        syncPauseBtn();
        return;
    }
    const where = addEvent(e);
    if (!where) return;         // already shown (replayed again after a reconnect)
    evaluateAlertRule(e);
    if (where === 'mid') { scheduleRender(); return; }
    if (matchesFilter(e)) {
        prependRow(e, true);
        if (autoScroll) scrollToTop();
    }
});

// Sent once by the hub after the connect-time replay: where history stands.
conn.on('history', s => {
    // A replay that lands on a page which already had events (after an outage or a
    // reconnect) arrives on top of them, whatever its age. Put the list back in time order.
    const resync = histStateSeen || histFromFallback;
    histStateSeen = true;
    histStore = s.store || 'memory';
    historyAvailable = s.available !== false;
    if (!histPaged || histFromFallback) {
        // First answer from the hub (or the first after an outage): take its position.
        histCursor  = s.cursor || null;
        histHasMore = !!s.hasMore;
        histPaged   = false;
        histFromFallback = false;
    }
    histNote = historyAvailable ? '' : 'History store unreachable — showing this instance only';
    if (resync) {
        allEvents.sort(newestFirst);   // stable
        updateCounts();
        renderAll();
    }
    renderHistoryBar();
    syncCatchUpPolling();
});

// The hub could not join the live group (backplane unreachable) — no new event can reach
// this page over SignalR until the next successful reconnect, so fall back to polling.
conn.on('live', s => {
    liveAvailable = !(s && s.available === false);
    if (!liveAvailable) {
        histNote = 'Live stream unavailable — showing stored events (auto-updating)';
        setStatus('Degraded (no live stream)', 'var(--wrn)');
        renderHistoryBar();
    }
    syncCatchUpPolling();
});

// If the hub has not replayed anything shortly after connecting (with a Redis backplane
// and Redis down, the server-side connect can hang before our hub code runs), load the
// first page over plain HTTP instead. That path does not depend on SignalR at all.
function initialHistoryFallback() {
    if (histStateSeen || allEvents.length) return;
    histCursor = null; histHasMore = true; histFromFallback = true;
    loadOlder().then(() => {
        if (histStateSeen) return;
        liveAvailable = false;
        historyAvailable = false;
        // Nothing came back either (empty buffer, or not authorised): say nothing.
        histNote = allEvents.length ? 'Live stream unavailable — showing stored events (auto-updating)' : '';
        renderHistoryBar();
        syncCatchUpPolling();
    });
}

let _reconnectCount = 0;
conn.onreconnecting(err => {
    _reconnectCount++;
    liveAvailable = false;   // no live delivery while the transport itself is down
    setStatus('Reconnecting (attempt ' + _reconnectCount + ')…', 'var(--wrn)');
    syncCatchUpPolling();
});
conn.onreconnected(() => {
    _reconnectCount = 0;
    _connUpAt = Date.now();
    // Optimistic: this connection's OnConnectedAsync will send a 'live' message correcting
    // this to false, very shortly, if its own group-join actually failed.
    liveAvailable = true;
    setStatus('Reconnected', 'var(--ok)');
    // Only claim "Live" if the connection is still up — and still actually live — two
    // seconds later. Transport can reconnect fine while the Redis group-join still fails.
    setTimeout(() => { if (conn.state === 'Connected' && liveAvailable) setStatus('Live', 'var(--inf)'); }, 2000);
});
conn.onclose(err => {
    liveAvailable = false;
    setStatus('Disconnected', 'var(--err)');
    syncCatchUpPolling();
    if (err && (err.message?.includes('401') || err.message?.includes('Unauthorized'))) {
        sessionStorage.removeItem(TOKEN_KEY);
        showTokenBar('🔒 Session expired — paste a new token to continue');
    }
});

conn.start()
    .then(() => { _connUpAt = Date.now(); liveAvailable = true; setStatus('Live', 'var(--inf)'); setTimeout(initialHistoryFallback, 2000); })
    .catch(() => { liveAvailable = false; setStatus('Failed to connect', 'var(--err)'); initialHistoryFallback(); });

// ══════════════════════════════════════════════════════════════════════
// EVENT HANDLING
// ══════════════════════════════════════════════════════════════════════
// Is event a newer than event b? Timestamps are UTC ISO strings with 100 ns precision,
// so string order is time order; ties within one process fall back to its sequence number.
function isNewer(a, b) {
    const ta = a.timestamp || '', tb = b.timestamp || '';
    if (ta !== tb) return ta > tb;
    const ia = String(a.id), ib = String(b.id), da = ia.lastIndexOf('-'), db = ib.lastIndexOf('-');
    if (da > 0 && db > 0 && ia.slice(0, da) === ib.slice(0, db))
        return Number(ia.slice(da + 1)) > Number(ib.slice(db + 1));
    return false;
}
const newestFirst = (a, b) => isNewer(a, b) ? -1 : isNewer(b, a) ? 1 : 0;

// Returns false (duplicate), 'top' (newest so far — the usual case) or 'mid' (it belongs
// lower down). Events do not always arrive in the order they were logged: the pipeline
// sends errors down a separate fast lane, and with several pods the streams interleave.
function addEvent(e) {
    if (!e.id) e.id = Math.random().toString(36).slice(2);
    if (eventIds.has(e.id)) return false;
    eventIds.add(e.id);
    let pos = 0;
    while (pos < allEvents.length && pos < 500 && isNewer(allEvents[pos], e)) pos++;
    if (pos === 0) allEvents.unshift(e); else allEvents.splice(pos, 0, e);
    if (allEvents.length > maxEvents) { const old = allEvents.pop(); if (old) eventIds.delete(old.id); }
    updateCounts();
    rebuildServiceList();
    updateFooter();
    return pos === 0 ? 'top' : 'mid';
}

// A row that belongs lower down cannot simply be prepended: redraw, at most ~8 times a second.
let _renderTimer = 0;
function scheduleRender() {
    if (_renderTimer) return;
    _renderTimer = setTimeout(() => { _renderTimer = 0; renderAll(); }, 120);
}

// ══════════════════════════════════════════════════════════════════════
// v1.1 — HISTORY ("Load older")
// ══════════════════════════════════════════════════════════════════════
function authHeaders() {
    const token = getToken();
    if (token && AUTH_MODE === 'bearer') return { 'Authorization': 'Bearer ' + token };
    if (token && AUTH_MODE === 'token')  return { 'X-SinkSharp-Token': token };
    return {};
}

function historyFilterActive() {
    return !!(activeLevel || corrFilter || (searchTerm && !regexMode));
}

function renderHistoryBar() {
    const bar = document.getElementById('hist-bar');
    if (!bar) return;
    const ft = document.getElementById('ft-hist');
    if (ft) {
        const label = histStore === 'redis-streams' ? 'Redis Streams' : histStore;
        ft.textContent = historyAvailable ? label : label + ' (unreachable)';
        ft.style.color = historyAvailable ? '' : 'var(--wrn)';
    }
    bar.style.display = ((histHasMore || histNote) && !pinnedViewOpen) ? 'flex' : 'none';
    const btn = document.getElementById('hist-btn');
    btn.style.display = histHasMore ? '' : 'none';
    btn.disabled      = histLoading;
    btn.textContent   = histLoading ? 'Loading…'
                      : historyFilterActive() ? 'Load older (matching filter)' : 'Load older';
    document.getElementById('hist-info').textContent = histNote;
}

// Fetches the next page of older events. The active level / search / correlation
// filters are applied on the server, so a filtered load pulls in older *matching*
// events rather than paging through everything.
async function loadOlder() {
    if (histLoading || !histHasMore) return;
    histLoading = true;
    renderHistoryBar();
    try {
        const p = new URLSearchParams({ count: String(HIST_PAGE) });
        if (histCursor)  p.set('cursor', histCursor);
        if (activeLevel) p.set('level', activeLevel);
        if (corrFilter)  p.set('corr', corrFilter);
        if (searchTerm && !regexMode) p.set('q', searchTerm);

        const r = await fetch(historyUrl + '?' + p.toString(), { headers: authHeaders() });
        if (r.status === 401) {
            sessionStorage.removeItem(TOKEN_KEY);
            showTokenBar('🔒 Session expired — paste a new token to continue');
            return;
        }
        if (!r.ok) { histNote = 'History unavailable (HTTP ' + r.status + ')'; return; }

        const d   = await r.json();
        const evs = (d.events || []).slice().sort(newestFirst);   // all older than what is loaded
        maxEvents = Math.min(HIST_MAX_EVENTS, Math.max(maxEvents, allEvents.length + evs.length));
        let added = 0;
        for (const e of evs) {
            if (!e.id || eventIds.has(e.id) || allEvents.length >= maxEvents) continue;
            eventIds.add(e.id);
            allEvents.push(e);
            added++;
        }
        histPaged   = true;
        histCursor  = d.cursor || histCursor;
        histHasMore = !!d.hasMore;
        if (d.store) histStore = d.store;
        historyAvailable = d.available !== false;
        syncCatchUpPolling();
        if (allEvents.length >= HIST_MAX_EVENTS) {
            histHasMore = false;
            histNote = HIST_MAX_EVENTS.toLocaleString() + ' events loaded — Clear, then filter, to look further back';
        } else if (!historyAvailable) {
            histNote = 'History store unreachable — showing this instance only';
        } else if (added) {
            histNote = 'Loaded ' + added.toLocaleString() + ' older';
        } else if (d.hasMore) {
            histNote = 'No matches in the last ' + (d.scanned || 0).toLocaleString() + ' events scanned — load again to keep looking';
        } else {
            histNote = 'No older events';
        }
        updateCounts();
        rebuildServiceList();
        renderAll();
    } catch {
        histNote = 'History request failed';
    } finally {
        histLoading = false;
        renderHistoryBar();
    }
}

function updateCounts() {
    const visible = filtered.length || allEvents.length;
    document.getElementById('cnt-all').textContent = allEvents.length;
    document.getElementById('cnt-err').textContent = allEvents.filter(e => e.levelShort === 'ERR').length;
    document.getElementById('cnt-crt').textContent = allEvents.filter(e => e.levelShort === 'CRT').length;
    document.getElementById('cnt-wrn').textContent = allEvents.filter(e => e.levelShort === 'WRN').length;
    document.getElementById('cnt-inf').textContent = allEvents.filter(e => e.levelShort === 'INF').length;
    document.getElementById('cnt-dbg').textContent = allEvents.filter(e => e.levelShort === 'DBG').length;
    document.getElementById('svc-all-ct').textContent = allEvents.length;
    const errCt = allEvents.filter(e => e.levelShort === 'ERR' || e.levelShort === 'CRT').length;
    const wrnCt = allEvents.filter(e => e.levelShort === 'WRN').length;
    const pe = document.getElementById('pill-err');
    const pw = document.getElementById('pill-wrn');
    if (pe) { pe.style.display = errCt ? 'flex' : 'none'; document.getElementById('stat-errors').textContent = errCt; }
    if (pw) { pw.style.display = wrnCt ? 'flex' : 'none'; document.getElementById('stat-warns').textContent = wrnCt; }
    // Keep stats bar in sync with live buffer counts
    document.getElementById('st-err').textContent = errCt;
    document.getElementById('st-wrn').textContent = wrnCt;
    document.getElementById('st-inf').textContent = allEvents.filter(e => e.levelShort === 'INF').length;
    renderAnalytics();
}

function matchesFilter(e) {
    // "★ Only" mode — show only pinned events
    if (pinnedOnlyMode && !pinnedIds.has(e.id)) return false;
    if (activeLevel) {
        if (activeLevel === 'ERR' && e.levelShort !== 'ERR' && e.levelShort !== 'CRT') return false;
        else if (activeLevel !== 'ERR' && e.levelShort !== activeLevel) return false;
    }
    if (activeSvc) { const svc = (e.category||'').split('.').pop(); if (svc !== activeSvc) return false; }
    if (corrFilter && e.correlationId !== corrFilter) return false;
    if (customFrom || customTo) {
        const ts = new Date(e.timestamp).getTime();
        if (customFrom && ts < customFrom) return false;
        if (customTo   && ts > customTo)   return false;
    } else if (timeFilterMins > 0) {
        const cutoff = Date.now() - timeFilterMins * 60 * 1000;
        const ts = new Date(e.timestamp).getTime();
        if (ts < cutoff) return false;
    }
    if (searchTerm) {
        if (compiledRegex) {
            const haystack = (e.message||'') + ' ' + (e.service||'') + ' ' + (e.correlationId||'');
            if (!compiledRegex.test(haystack)) return false;
        } else {
            const q = searchTerm.toLowerCase();
            const msg = (e.message || e.renderedMessage || e.messageTemplate || '').toLowerCase();
            const cat = (e.category || '').toLowerCase();
            if (!msg.includes(q) && !cat.includes(q) && !(e.correlationId||'').toLowerCase().includes(q)) return false;
        }
    }
    // v1.1 property filter
    if (propFilters.length > 0) {
        for (const pf of propFilters) {
            const props = e.properties || {};
            const val   = props[pf.key];
            const strVal = val !== undefined && val !== null ? String(val) : '';
            if (!strVal.toLowerCase().includes(pf.value.toLowerCase())) return false;
        }
    }
    return true;
}

const EMPTY_HTML = `<div id="empty-state" style="display:flex;flex-direction:column;align-items:center;justify-content:center;height:100%;color:var(--muted);gap:8px"><svg style="width:36px;height:36px;stroke:currentColor;fill:none;stroke-width:1.5;opacity:.25" viewBox="0 0 24 24"><path d="M9 12h6m-6 4h6m2 5H7a2 2 0 01-2-2V5a2 2 0 012-2h5.586a1 1 0 01.707.293l5.414 5.414a1 1 0 01.293.707V19a2 2 0 01-2 2z"/></svg><span>Waiting for log events…</span></div>`;

function renderAll() {
    filtered = allEvents.filter(matchesFilter);
    const list = document.getElementById('log-list');
    if (!filtered.length) {
        list.innerHTML = EMPTY_HTML;
        updateFooter();
        return;
    }
    list.innerHTML = filtered.map(e => rowHtml(e, false)).join('');
    list.querySelectorAll('.log-row').forEach(r =>
        r.addEventListener('click', () => selectRow(r.dataset.id)));
    updateFooter();
}

function prependRow(e, animate) {
    const es = document.getElementById('empty-state');
    if (es) es.remove();
    filtered.unshift(e);
    if (filtered.length > maxEvents) filtered.pop();
    const list = document.getElementById('log-list');
    const div  = document.createElement('div');
    div.innerHTML = rowHtml(e, animate);
    const row = div.firstElementChild;
    row.addEventListener('click', () => selectRow(row.dataset.id));
    list.insertBefore(row, list.firstChild);
    while (list.children.length > maxEvents + 1) list.removeChild(list.lastChild);
    updateFooter();
}

function scrollToTop() {
    document.getElementById('log-list').scrollTop = 0;
}

function rowHtml(e, animate) {
    const lvlClass = `lvl-${e.levelShort || 'INF'}`;
    const msgClass = e.levelShort === 'ERR' || e.levelShort === 'CRT' ? 'c-err'
                   : e.levelShort === 'WRN' ? 'c-wrn'
                   : e.levelShort === 'CRT' ? 'c-crt' : '';
    const time = new Date(e.timestamp).toLocaleTimeString('en-GB',
        {hour:'2-digit',minute:'2-digit',second:'2-digit',fractionalSecondDigits:3});
    const sel  = e.id === selectedId ? ' selected' : '';
    const anim = animate ? ' row-new' : '';
    const svc  = (e.category || '').split('.').pop() || '';
    const isPinned = pinnedIds.has(e.id);
    const pinnedCls = isPinned ? ' bookmarked' : '';
    return `<div class="log-row${sel}${anim}${pinnedCls}" data-id="${e.id}">
      <span class="log-time">${esc(time)}</span>
      <span class="log-lvl ${lvlClass}">${esc(e.levelShort||'INF')}</span>
      <span class="log-msg ${msgClass}">${esc(e.message || e.renderedMessage || e.messageTemplate || '')}</span>
      <span class="log-svc" title="${esc(e.category||'')}">${esc(svc)}</span>
      <button class="bookmark-btn" onclick="event.stopPropagation();togglePin('${e.id}')" title="${isPinned?'Unpin':'Pin'}">${isPinned?'★':'☆'}</button>
    </div>`;
}
// ══════════════════════════════════════════════════════════════════════
// DETAIL PANEL
// ══════════════════════════════════════════════════════════════════════
function selectRow(id) {
    selectedId = id;
    document.querySelectorAll('.log-row').forEach(r =>
        r.classList.toggle('selected', r.dataset.id === id));

    const e = allEvents.find(x => x.id === id);
    if (!e) return;

    document.getElementById('detail-empty').style.display = 'none';
    document.getElementById('tab-details').style.display  = activeDetailTab === 'tab-details' ? '' : 'none';
    document.getElementById('tab-props').style.display    = activeDetailTab === 'tab-props'   ? '' : 'none';
    document.getElementById('tab-stack').style.display    = activeDetailTab === 'tab-stack'   ? '' : 'none';

    const time  = new Date(e.timestamp).toISOString().replace('T',' ').slice(0,-1) + ' UTC';
    const svc   = (e.category || '').split('.').pop() || e.category || '—';
    const corr  = e.correlationId
        ? `<span class="d-v corr-wrap"><span class="corr" onclick="filterByCorr('${esc(e.correlationId)}')" title="Click to filter by this correlation ID">${esc(e.correlationId)}</span><button class="corr-copy" onclick="copyCorrelationId(event,'${esc(e.correlationId)}')" title="Copy to clipboard">⧉</button></span>`
        : '<span class="d-v">—</span>';

    // ── Details tab ──
    document.getElementById('tab-details').innerHTML = `
    <div class="d-hdr">
      <span class="d-badge ${e.levelShort||'INF'}">${esc(e.levelShort||'INF')}</span>
      <div class="d-actions">
        <button class="d-act" onclick="copyEvent()">Copy JSON</button>
        <button class="d-act" onclick="showSurrounding('${esc(e.id)}')">Show context</button>
      </div>
    </div>
    <div class="d-msg">${esc(e.message || e.renderedMessage || e.messageTemplate || '')}</div>
    <div class="d-grid">
      <span class="d-k">Timestamp</span><span class="d-v">${esc(time)}</span>
      <span class="d-k">Service</span><span class="d-v">${esc(svc)}</span>
      <span class="d-k">Category</span><span class="d-v" style="font-size:10px">${esc(e.category||'—')}</span>
      <span class="d-k">Correlation ID</span>${corr}
      ${e.properties?.ElapsedMs != null ? `<span class="d-k">Elapsed</span><span class="d-v">${esc(String(e.properties.ElapsedMs))} ms</span>` : ''}
      <span class="d-k">Event ID</span><span class="d-v">#${esc(e.id||'—')}</span>
    </div>`;

    // ── Properties tab ──
    const props    = e.properties || {};
    const propKeys = Object.keys(props);
    const propRows = propKeys.map(k => {
        const v = props[k];
        let disp;
        if (v === null || v === undefined) disp = '—';
        else if (typeof v === 'object') {
            if (v.Value !== undefined)      disp = String(v.Value);
            else if (v.value !== undefined) disp = String(v.value);
            else {
                const keys = Object.keys(v).filter(k2 => !k2.startsWith('$'));
                disp = keys.length === 1 ? String(v[keys[0]]) : JSON.stringify(v);
            }
        } else { disp = String(v); }
        return `<div class="prop-row"><span class="p-key" title="${esc(k)}">${esc(k)}</span><span class="p-val">${esc(disp)}</span></div>`;
    });
    document.getElementById('tab-props').innerHTML = propRows.length
        ? '<div class="prop-tbl">' + propRows.join('') + '</div>'
        : '<span class="d-empty">No properties on this event</span>';

    // ── Stack trace tab ──
    document.getElementById('tab-stack').innerHTML = e.exception
        ? `<div class="stack-box">${esc(e.exception)}</div>`
        : '<span class="d-empty">No exception on this event</span>';
}

function switchTab(el, tabId) {
    document.querySelectorAll('.dtab').forEach(t => t.classList.remove('active'));
    el.classList.add('active');
    activeDetailTab = tabId;
    ['tab-details','tab-props','tab-stack'].forEach(t => {
        document.getElementById(t).style.display = t === tabId ? '' : 'none';
    });
    document.getElementById('detail-empty').style.display = selectedId ? 'none' : '';
}

function fallbackCopy(text) {
    const ta = document.createElement('textarea');
    ta.value = text; ta.style.position = 'fixed'; ta.style.opacity = '0';
    document.body.appendChild(ta); ta.select();
    document.execCommand('copy');
    document.body.removeChild(ta);
}

function copyEvent() {
    const e = allEvents.find(x => x.id === selectedId);
    if (!e) return;
    const text = JSON.stringify(e, null, 2);
    if (navigator.clipboard) {
        navigator.clipboard.writeText(text).catch(() => fallbackCopy(text));
    } else { fallbackCopy(text); }
}

// ══════════════════════════════════════════════════════════════════════
// FILTERS
// ══════════════════════════════════════════════════════════════════════
function setLevel(el, level) {
    activeLevel = level;
    document.querySelectorAll('.sb-lf').forEach(i => i.classList.remove('active'));
    el.classList.add('active');
    renderAll();
    updateSearchTags();
    pushFilterState();
}

function applySearch() {
    searchTerm = document.getElementById('search-input').value.trim();
    if (regexMode && searchTerm) {
        try {
            compiledRegex = new RegExp(searchTerm, 'i');
            document.getElementById('search-input').style.borderColor = '';
            document.getElementById('regex-toggle').classList.remove('invalid');
        } catch (err) {
            compiledRegex = null;
            document.getElementById('regex-toggle').classList.add('invalid');
        }
    } else { compiledRegex = null; }
    renderAll();
    updateSearchTags();
    pushFilterState();
}

function toggleRegex() {
    regexMode = !regexMode;
    const btn = document.getElementById('regex-toggle');
    btn.classList.toggle('active', regexMode);
    btn.classList.remove('invalid');
    compiledRegex = null;
    applySearch();
}

function filterByCorr(corrId) {
    corrFilter = corrId;
    renderAll();
    updateSearchTags();
    updateFooter();
    pushFilterState();
}

function copyCorrelationId(evt, corrId) {
    evt.stopPropagation(); // don't trigger row selection
    const btn = evt.currentTarget;
    const text = corrId;
    const doIt = () => {
        btn.textContent = '✓';
        btn.classList.add('corr-copied');
        setTimeout(() => { btn.textContent = '⧉'; btn.classList.remove('corr-copied'); }, 1500);
    };
    if (navigator.clipboard) {
        navigator.clipboard.writeText(text).then(doIt).catch(() => { fallbackCopy(text); doIt(); });
    } else { fallbackCopy(text); doIt(); }
}

function filterBySvc(el, svc) {
    activeSvc = svc;
    // Remove active from all svc rows (static + dynamic)
    document.querySelectorAll('.svc-row').forEach(r => r.classList.remove('active'));
    if (el) el.classList.add('active');
    renderAll();
    rebuildServiceList(); // re-render dynamic list with updated active state
    updateFooter();
    pushFilterState();
}

function updateSearchTags() {
    const tags = document.getElementById('srch-tags');
    let html = '';
    if (corrFilter) html += `<div class="srch-tag">corr: ${esc(corrFilter.slice(0,8))} <span class="xt" onclick="corrFilter='';renderAll();updateSearchTags();updateFooter()">✕</span></div>`;
    tags.innerHTML = html;
}

function updateFooter() {
    document.getElementById('ft-buf').textContent  = Math.min(allEvents.length, bufCap ?? 500) + ' / ' + (bufCap ?? 500);
    document.getElementById('ft-show').textContent = filtered.length || allEvents.length;
    const fc = document.getElementById('ft-corr');
    const fs = document.getElementById('ft-svc');
    fc.style.display = corrFilter ? '' : 'none';
    if (corrFilter) document.getElementById('ft-corr-val').textContent = corrFilter.slice(0,12);
    fs.style.display = activeSvc ? '' : 'none';
    if (activeSvc) document.getElementById('ft-svc-val').textContent = activeSvc;
    renderHistoryBar();
}

function rebuildServiceList() {
    const counts = {};
    allEvents.forEach(e => {
        const svc = (e.category || 'Unknown').split('.').pop();
        counts[svc] = (counts[svc] || 0) + 1;
    });
    const list = document.getElementById('service-list');
    list.innerHTML = Object.entries(counts)
        .sort((a,b) => b[1] - a[1])
        .map(([svc, ct]) => `<div class="svc-row${activeSvc===svc?' active':''}" onclick="filterBySvc(this,'${esc(svc)}')">
          <span class="svc-nm">${esc(svc)}</span>
          <span class="svc-ct">${ct}</span>
        </div>`).join('');
}

function clearAll() {
    pinnedIds.clear();
    propFilters = [];
    if (pinnedOnlyMode) togglePinnedOnly();
    if (pinnedViewOpen) closePinnedView();
    renderPinnedSection();
    renderPropFilterBadges();
    updatePropFilterBtn();
    allEvents = []; filtered = [];
    eventIds.clear(); maxEvents = 2000;
    histCursor = null; histHasMore = true; histPaged = true; histNote = '';
    document.getElementById('log-list').innerHTML = EMPTY_HTML;
    selectedId = null;
    corrFilter = ''; searchTerm = ''; activeLevel = ''; activeSvc = '';
    customFrom = 0; customTo = 0;
    document.getElementById('btn-range')?.classList.remove('on');
    document.getElementById('search-input').value = '';
    document.getElementById('srch-tags').innerHTML = '';
    document.querySelectorAll('.sb-lf').forEach((el,i) => el.classList.toggle('active', i===0));
    document.querySelectorAll('.svc-row').forEach(el => el.classList.remove('active'));
    const allSvcRow = document.querySelector('.svc-row');
    if (allSvcRow) allSvcRow.classList.add('active');
    updateCounts(); rebuildServiceList(); updateFooter();
    history.replaceState(null, '', location.pathname + location.search);
}

// ══════════════════════════════════════════════════════════════════════
// v1.1 — PROPERTY FILTER
// ══════════════════════════════════════════════════════════════════════

function togglePropFilterPanel() {
    const panel = document.getElementById('prop-filter-panel');
    const isOpen = panel.classList.toggle('open');
    document.getElementById('btn-prop-filter').classList.toggle('on', isOpen);
    if (isOpen) rebuildPropKeyDropdown();
    // Close on outside click
    if (isOpen) {
        setTimeout(() => {
            document.addEventListener('click', closePropPanelOutside, {once:true});
        }, 0);
    }
}

function closePropPanelOutside(e) {
    const wrap = document.getElementById('prop-filter-wrap');
    if (wrap && !wrap.contains(e.target)) {
        document.getElementById('prop-filter-panel').classList.remove('open');
        document.getElementById('btn-prop-filter').classList.remove('on');
    }
}

function rebuildPropKeyDropdown() {
    const keys = new Set();
    allEvents.forEach(e => {
        if (e.properties) Object.keys(e.properties).forEach(k => keys.add(k));
    });
    const sel = document.getElementById('pf-key');
    const prev = sel.value;
    sel.innerHTML = '<option value="">— key —</option>' +
        [...keys].sort().map(k => `<option value="${esc(k)}"${k===prev?' selected':''}>${esc(k)}</option>`).join('');
}

function addPropFilter() {
    const key = document.getElementById('pf-key').value.trim();
    const val = document.getElementById('pf-val').value.trim();
    if (!key || !val) return;
    // Avoid duplicates
    if (propFilters.some(f => f.key === key && f.value === val)) return;
    propFilters.push({key, value: val});
    document.getElementById('pf-val').value = '';
    renderPropFilterBadges();
    renderAll();
    updatePropFilterBtn();
}

function removePropFilter(idx) {
    propFilters.splice(idx, 1);
    renderPropFilterBadges();
    renderAll();
    updatePropFilterBtn();
}

function renderPropFilterBadges() {
    const container = document.getElementById('active-prop-filters');
    if (!propFilters.length) { container.innerHTML = ''; return; }
    container.innerHTML = propFilters.map((f, i) =>
        `<div class="pf-badge">
            <span>${esc(f.key)}</span>
            <span style="color:var(--text3)">=</span>
            <span>${esc(f.value)}</span>
            <button onclick="removePropFilter(${i})" title="Remove filter">✕</button>
         </div>`
    ).join('');
}

function updatePropFilterBtn() {
    document.getElementById('btn-prop-filter')
        .classList.toggle('on', propFilters.length > 0);
}

// ══════════════════════════════════════════════════════════════════════
// v1.1 — BOOKMARKING / PIN
// ══════════════════════════════════════════════════════════════════════

const MAX_PINS = 10;

function togglePin(id) {
    if (pinnedIds.has(id)) {
        pinnedIds.delete(id);
    } else {
        if (pinnedIds.size >= MAX_PINS) {
            // Drop the oldest pin
            pinnedIds.delete(pinnedIds.values().next().value);
        }
        pinnedIds.add(id);
    }
    renderPinnedSection();
    // Auto-close pinned view when last pin is removed
    if (pinnedViewOpen) {
        if (pinnedIds.size === 0) closePinnedView();
        else renderPinnedView();
    }
    if (pinnedOnlyMode) {
        if (pinnedIds.size === 0) togglePinnedOnly();
        else renderAll();
    }
    // Re-render the row in list to update bookmark icon and class
    document.querySelectorAll('.log-row').forEach(r => {
        if (r.dataset.id === id) {
            const e = allEvents.find(x => x.id === id);
            if (e) {
                const newHtml = rowHtml(e, false);
                const tmp = document.createElement('div');
                tmp.innerHTML = newHtml;
                const newRow = tmp.firstChild;
                newRow.addEventListener('click', () => selectRow(id));
                r.replaceWith(newRow);
            }
        }
    });
}

function renderPinnedSection() {
    const section  = document.getElementById('pinned-section');
    const list     = document.getElementById('pinned-list');
    const countEl  = document.getElementById('pinned-count');
    const count    = pinnedIds.size;
    countEl.textContent = count;
    section.style.display = count > 0 ? '' : 'none';
    // Enable / disable toolbar buttons based on whether anything is pinned
    const hasPin = count > 0;
    const btnOnly = document.getElementById('btn-pinned-only');
    const btnView = document.getElementById('btn-pinned-view');
    if (btnOnly) { btnOnly.disabled = !hasPin; btnOnly.style.opacity = hasPin ? '' : '.4'; btnOnly.style.cursor = hasPin ? '' : 'default'; }
    if (btnView) { btnView.disabled = !hasPin; btnView.style.opacity = hasPin ? '' : '.4'; btnView.style.cursor = hasPin ? '' : 'default'; }

    if (!pinnedOpen) { list.style.display = 'none'; return; }
    list.style.display = '';

    if (!count) { list.innerHTML = ''; return; }
    const rows = [...pinnedIds].map(id => {
        const e = allEvents.find(x => x.id === id);
        if (!e) return '';
        const msg = (e.message || e.renderedMessage || e.messageTemplate || '').slice(0, 80);
        const time = new Date(e.timestamp).toLocaleTimeString('en-GB',
            {hour:'2-digit',minute:'2-digit',second:'2-digit'});
        return `<div class="pinned-row" onclick="selectRow('${id}')">
            <span class="pinned-row-lvl lvl-${e.levelShort||'INF'}">${esc(e.levelShort||'INF')}</span>
            <span class="pinned-row-msg" title="${esc(msg)}">${esc(msg)}</span>
            <span style="font-size:10px;color:var(--text3);flex-shrink:0">${time}</span>
            <button class="pinned-unpin" onclick="event.stopPropagation();togglePin('${id}')" title="Unpin">✕</button>
         </div>`;
    });
    list.innerHTML = rows.join('');
}

function togglePinnedSection() {
    pinnedOpen = !pinnedOpen;
    document.getElementById('pinned-chevron').textContent = pinnedOpen ? '▼' : '▶';
    renderPinnedSection();
}

// ── "★ Only" — filter main log list to show only pinned events ────────────
function togglePinnedOnly() {
    if (pinnedViewOpen) closePinnedView();
    pinnedOnlyMode = !pinnedOnlyMode;
    const btn  = document.getElementById('btn-pinned-only');
    const list = document.getElementById('log-list');
    btn.classList.toggle('on', pinnedOnlyMode);
    list.classList.toggle('pinned-only-mode', pinnedOnlyMode);
    renderAll();
}

// ── "⊞ View all" — full-screen pinned-only panel ──────────────────────────
function togglePinnedView() {
    if (pinnedViewOpen) closePinnedView(); else openPinnedView();
}

function openPinnedView() {
    if (pinnedOnlyMode) togglePinnedOnly();
    pinnedViewOpen = true;
    document.getElementById('log-list').style.display    = 'none';
    document.getElementById('pinned-view').style.display = 'flex';
    document.getElementById('pinned-view').style.flexDirection = 'column';
    document.getElementById('btn-pinned-view')?.classList.add('on');
    renderPinnedView();
}

function closePinnedView() {
    pinnedViewOpen = false;
    document.getElementById('pinned-view').style.display = 'none';
    document.getElementById('log-list').style.display    = '';
    document.getElementById('btn-pinned-view')?.classList.remove('on');
}

function renderPinnedView() {
    const pv = document.getElementById('pinned-view');
    if (!pinnedViewOpen) return;

    if (!pinnedIds.size) {
        pv.innerHTML = `<div class="pv-empty" style="display:flex;flex-direction:column;align-items:center;gap:16px;padding:48px 24px">
            <div style="font-size:32px;color:#f59e0b">★</div>
            <div style="font-size:14px;color:var(--text2)">No pinned events</div>
            <div style="font-size:12px;color:var(--text3)">Click ☆ on any log row to pin it here.</div>
            <button onclick="closePinnedView()" style="margin-top:8px;padding:7px 20px;font-size:13px;font-weight:600;border-radius:6px;border:1px solid var(--border2);background:var(--bg3);color:var(--text);cursor:pointer">
                ← Back to logs
            </button>
        </div>`;
        return;
    }

    const rows = [...pinnedIds].map(id => {
        const e = allEvents.find(x => x.id === id);
        if (!e) return '';
        const msg  = (e.message || e.renderedMessage || e.messageTemplate || '');
        const time = new Date(e.timestamp).toLocaleTimeString('en-GB',
            {hour:'2-digit', minute:'2-digit', second:'2-digit'});
        const cat  = (e.category || '').split('.').pop() || '';
        const isSelected = e.id === (window._selectedId || '');
        return `<div class="pv-row${isSelected?' selected':''}" data-id="${e.id}" onclick="selectRow('${e.id}');document.querySelectorAll('.pv-row').forEach(r=>r.classList.toggle('selected',r.dataset.id==='${e.id}'))">
            <div class="pv-meta">
                <span class="log-lvl lvl-${e.levelShort||'INF'}" style="font-size:10px">${esc(e.levelShort||'INF')}</span>
                <span class="pv-time">${time}</span>
            </div>
            <span class="pv-msg" title="${esc(msg)}">${esc(msg)}</span>
            <span class="pv-cat" title="${esc(e.category||'')}">${esc(cat)}</span>
            <button class="pv-unpin" onclick="event.stopPropagation();togglePin('${e.id}')" title="Unpin">✕</button>
        </div>`;
    });

    // Header bar with count + close button
    const header = `<div style="display:flex;align-items:center;gap:8px;padding:7px 10px;border-bottom:1px solid var(--border);font-size:11px;font-weight:600;color:var(--text2);background:var(--bg2);position:sticky;top:0;z-index:2">
        ★ Pinned events — <span style="color:var(--accent)">${pinnedIds.size}</span>
        <button onclick="clearPinnedView()" style="margin-left:auto;font-size:10px;padding:2px 8px;border-radius:4px;border:1px solid var(--border2);background:transparent;color:var(--err);cursor:pointer" title="Unpin all">Unpin all</button>
        <button onclick="closePinnedView()" style="font-size:11px;padding:3px 10px;border-radius:4px;border:1px solid var(--border2);background:var(--bg3);color:var(--text);cursor:pointer;font-weight:500" title="Back to log list">← Back to logs</button>
    </div>`;

    pv.innerHTML = header + rows.join('');
}

function clearPinnedView() {
    pinnedIds.clear();
    renderPinnedSection();
    // Refresh bookmark icons in log list
    document.querySelectorAll('.log-row.bookmarked').forEach(r => r.classList.remove('bookmarked'));
    // Return to log list immediately — no point staying in empty pinned view
    closePinnedView();
}


// ══════════════════════════════════════════════════════════════════════
// PAUSE / AUTOSCROLL / EXPORT
// ══════════════════════════════════════════════════════════════════════
function togglePause() {
    paused = !paused;
    syncPauseBtn();
    if (!paused) {
        pendingFlush.forEach(e => {
            const where = addEvent(e);
            if (where) evaluateAlertRule(e);
            if (where === 'mid') scheduleRender();
            else if (where && matchesFilter(e)) prependRow(e, false);
        });
        pendingFlush = []; pendingCount = 0;
        document.getElementById('new-banner').style.display = 'none';
        if (autoScroll) scrollToTop();
    }
}

function syncPauseBtn() {
    const pi = document.getElementById('pause-icon');
    const ri = document.getElementById('play-icon');
    const pl = document.getElementById('pause-label');
    const b1 = document.getElementById('btn-pause');
    const b2 = document.getElementById('btn-pause2');
    const l2 = document.getElementById('pause2-label');
    const pi2 = document.getElementById('pause2-icon');
    if (paused) {
        if (pi) pi.style.display = 'none';
        if (ri) ri.style.display = '';
        if (pl) pl.textContent = `Resume ${pendingCount ? '('+pendingCount+')' : ''}`;
        if (b1) b1.classList.add('pause-on');
        if (b2) b2.classList.add('pause-on');
        if (l2) l2.textContent = `Resume ${pendingCount ? '('+pendingCount+')' : ''}`;
        if (pi2) pi2.innerHTML = '<polygon points="5 3 19 12 5 21 5 3"/>';
    } else {
        if (pi) pi.style.display = '';
        if (ri) ri.style.display = 'none';
        if (pl) pl.textContent = 'Pause';
        if (b1) b1.classList.remove('pause-on');
        if (b2) b2.classList.remove('pause-on');
        if (l2) l2.textContent = 'Pause';
        if (pi2) pi2.innerHTML = '<rect x="6" y="4" width="4" height="16"/><rect x="14" y="4" width="4" height="16"/>';
    }
}

function resumeAndScroll() {
    if (paused) togglePause();
    document.getElementById('new-banner').style.display = 'none';
}

function toggleAutoScroll() {
    autoScroll = !autoScroll;
    const btn = document.getElementById('btn-autoscroll');
    if (btn) btn.classList.toggle('on', autoScroll);
}

function exportLogs() {
    const data = (filtered.length ? filtered : allEvents);
    const blob = new Blob([JSON.stringify(data, null, 2)], {type:'application/json'});
    const a    = document.createElement('a');
    const url  = URL.createObjectURL(blob);
    a.href     = url;
    a.download = `sinksharp-logs-${new Date().toISOString().slice(0,19).replace(/:/g,'-')}.json`;
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}

function exportCsv() {
    const data = (filtered.length ? filtered : allEvents);
    const esc  = v => '"' + String(v ?? '').replace(/"/g, '""') + '"';

    // Fixed base columns always present
    const BASE_COLS = ['Timestamp','Level','Category','CorrelationId','Message'];
    // BASE_COLS → event field names
    const BASE_FIELDS = {
        Timestamp:     e => e.timestamp,
        Level:         e => e.level,
        Category:      e => e.category || e.service,
        CorrelationId: e => e.correlationId,
        Message:       e => e.message || e.renderedMessage || e.messageTemplate,
    };

    // Collect all extra property keys across visible events (e.g. RequestId, ElapsedMs, UserId)
    // Skip keys already covered by base columns, internal event fields, or Kestrel noise
    const SKIP = new Set([
        // internal event object fields
        'timestamp','level','service','category','correlationId','message',
        'renderedMessage','messageTemplate','levelShort','levelNum',
        'exception','stackTrace','id','properties',
        // property names that map to base columns — avoids duplicate columns
        'CorrelationId','Message','Level',
        // Kestrel / ASP.NET Core internal connection properties — noise, not user data
        'TransportConnectionId','ConnectionId',
    ]);
    const extraKeys = new Set();
    for (const e of data)
        if (e.properties)
            for (const k of Object.keys(e.properties))
                if (!SKIP.has(k)) extraKeys.add(k);

    const allCols   = [...BASE_COLS, ...extraKeys];
    const headerRow = allCols.map(esc).join(',');

    const rows = [headerRow];
    for (const e of data) {
        const cells = BASE_COLS.map(col => esc(BASE_FIELDS[col](e)));
        for (const k of extraKeys)
            cells.push(esc(e.properties?.[k]));
        rows.push(cells.join(','));
    }

    // Prepend UTF-8 BOM (\uFEFF) so Excel and Windows CSV viewers detect UTF-8
    // automatically instead of defaulting to Windows-1252 (which mangles em dashes,
    // smart quotes, and any non-ASCII characters in log messages).
    const blob = new Blob(['\uFEFF' + rows.join('\r\n')], {type:'text/csv;charset=utf-8'});
    const a    = document.createElement('a');
    const url  = URL.createObjectURL(blob);
    a.href     = url;
    a.download = `sinksharp-logs-${new Date().toISOString().slice(0,19).replace(/:/g,'-')}.csv`;
    document.body.appendChild(a);
    a.click();
    document.body.removeChild(a);
    setTimeout(() => URL.revokeObjectURL(url), 1000);
}

// ══════════════════════════════════════════════════════════════════════
// STATS POLLING
// ══════════════════════════════════════════════════════════════════════
async function pollStats() {
    try {
        const token = getToken();
        let headers = {};
        if (token && AUTH_MODE === 'bearer') headers = { 'Authorization': 'Bearer ' + token };
        else if (token && AUTH_MODE === 'token') headers = { 'X-SinkSharp-Token': token };
        const r = await fetch(statsUrl, { headers });
        if (r.status === 401) {
            sessionStorage.removeItem(TOKEN_KEY);
            showTokenBar('🔒 Session expired — paste a new token to continue');
            return;
        }
        if (!r.ok) return;
        const d = await r.json();
        document.getElementById('stat-queue').textContent  = d.pendingInQueue  ?? 0;
        // Use live buffer counts (from sidebar) for accuracy
        // Server errorCount/warnCount/infoCount reflect current buffer after LogBuffer fix
        document.getElementById('st-err').textContent = d.errorCount ?? 0;
        document.getElementById('st-wrn').textContent = d.warnCount  ?? 0;
        document.getElementById('st-inf').textContent = d.infoCount  ?? 0;
        document.getElementById('st-proc').textContent     = (d.totalProcessed ?? 0).toLocaleString();
        document.getElementById('st-q').textContent        = d.pendingInQueue  ?? 0;
        document.getElementById('st-drop').textContent     = d.totalDropped    ?? 0;
        bufCap = d.bufferCapacity ?? 500;
        // Keep the footer's history label right even when the hub has not answered
        // (e.g. backplane unreachable): the stats endpoint always knows the store.
        if (d.historyStore && d.historyStore !== histStore) { histStore = d.historyStore; renderHistoryBar(); }
        document.getElementById('st-buf').textContent      = Math.min(allEvents.length, bufCap) + ' / ' + bufCap;
        document.getElementById('ft-buf').textContent      = Math.min(allEvents.length, bufCap) + ' / ' + bufCap;
        const up = d.uptimeSeconds || 0;
        document.getElementById('stat-uptime').textContent = fmtUptime(up);
    } catch {}
}

setInterval(pollStats, 2000);
pollStats();

// ══════════════════════════════════════════════════════════════════════
// HELPERS
// ══════════════════════════════════════════════════════════════════════
function setStatus(msg, color) {
    const el = document.getElementById('stat-status');
    if (el) { el.textContent = msg; el.style.color = color; }
    const dot = document.querySelector('.tb-pill.live .dot');
    if (dot) dot.style.background = color;
}

function esc(s) {
    return String(s).replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;');
}

function fmt(n) {
    return n >= 1000 ? (n/1000).toFixed(1)+'k' : String(n);
}

function fmtUptime(s) {
    if (s < 60) return s + 's';
    if (s < 3600) return Math.floor(s/60) + 'm ' + (s%60) + 's';
    return Math.floor(s/3600) + 'h ' + Math.floor((s%3600)/60) + 'm';
}

// ══════════════════════════════════════════════════════════════════════
// TIME FILTER + THEME
// ══════════════════════════════════════════════════════════════════════
let timeFilterMins = 0;
let customFrom = 0, customTo = 0;   // v1.2 explicit From/To range (0 = unset)

// v1.2 — client-side browser alert rule (independent of the SinkSharp.Alerting package;
// see the Alerts panel's own note). Persisted so the rule survives a page reload.
let alertRule          = null;
let alertHits          = [];   // timestamps of matches within the rule's current window
let alertCooldownUntil = 0;
try { alertRule = JSON.parse(localStorage.getItem('sinksharp_alert_rule') || 'null'); } catch { alertRule = null; }


function setTimeFilter(el, mins) {
    timeFilterMins = mins;
    customFrom = 0; customTo = 0;
    document.querySelectorAll('.tf').forEach(t => t.classList.remove('on'));
    if (el) el.classList.add('on');
    renderAll();
    updateFooter();
    pushFilterState();
}

// ══════════════════════════════════════════════════════════════════════
// v1.2 — CUSTOM TIME RANGE (From/To)
// ══════════════════════════════════════════════════════════════════════
function toggleRangePanel() {
    const panel = document.getElementById('range-panel');
    const open = panel.classList.toggle('open');
    if (open) {
        setTimeout(() => document.addEventListener('click', closeRangePanelOutside, {once:true}), 0);
    }
}

function closeRangePanelOutside(e) {
    const wrap = document.getElementById('range-wrap');
    if (wrap && !wrap.contains(e.target)) document.getElementById('range-panel').classList.remove('open');
}

function applyCustomRange() {
    const f = document.getElementById('range-from').value;
    const t = document.getElementById('range-to').value;
    customFrom = f ? new Date(f).getTime() : 0;
    customTo   = t ? new Date(t).getTime() : 0;
    document.querySelectorAll('.tf').forEach(b => b.classList.remove('on'));
    const rangeBtn = document.getElementById('btn-range');
    if (customFrom || customTo) { timeFilterMins = 0; rangeBtn.classList.add('on'); }
    else rangeBtn.classList.remove('on');
    renderAll();
    updateFooter();
    pushFilterState();
    document.getElementById('range-panel').classList.remove('open');
}

// ══════════════════════════════════════════════════════════════════════
// v1.2 — ANALYTICS PANEL (events-by-level donut + events-by-service breakdown)
// ══════════════════════════════════════════════════════════════════════
function toggleAnalytics() {
    const panel = document.getElementById('analytics-panel');
    const btn   = document.getElementById('btn-analytics');
    const open  = panel.classList.toggle('open');
    btn.classList.toggle('on', open);
    if (open) renderAnalytics();
}

// Resolves a CSS custom property (e.g. "var(--err)") to its current computed color so it can
// be used as an inline SVG stroke color that still follows the active dark/light theme.
function cssVar(name) {
    return getComputedStyle(document.documentElement).getPropertyValue(name).trim();
}

function renderAnalytics() {
    const panel = document.getElementById('analytics-panel');
    if (!panel || !panel.classList.contains('open')) return;

    const counts = {ERR:0, WRN:0, INF:0, DBG:0};
    allEvents.forEach(e => {
        const l = e.levelShort;
        if (l === 'ERR' || l === 'CRT') counts.ERR++;
        else if (l === 'WRN') counts.WRN++;
        else if (l === 'INF') counts.INF++;
        else counts.DBG++;
    });
    const total = counts.ERR + counts.WRN + counts.INF + counts.DBG || 1;
    const segs = [
        {k:'ERR', label:'Error (+ Critical)', color: cssVar('--err'), n: counts.ERR},
        {k:'WRN', label:'Warning',            color: cssVar('--wrn'), n: counts.WRN},
        {k:'INF', label:'Info',               color: cssVar('--inf'), n: counts.INF},
        {k:'DBG', label:'Debug',              color: cssVar('--dbg2'),n: counts.DBG},
    ];
    const r = 50, c = 2 * Math.PI * r;
    let offset = 0;
    let circles = `<circle cx="60" cy="60" r="${r}" fill="none" stroke="${cssVar('--bg')}" stroke-width="16"/>`;
    segs.forEach(s => {
        if (!s.n) return;
        const frac = s.n / total;
        const len  = frac * c;
        circles += `<circle cx="60" cy="60" r="${r}" fill="none" stroke="${s.color}" stroke-width="16" ` +
            `stroke-dasharray="${len} ${c - len}" stroke-dashoffset="${-offset}" transform="rotate(-90 60 60)" ` +
            `style="cursor:pointer" onclick="setLevelFromAnalytics('${s.k}')"/>`;
        offset += len;
    });
    const svg = document.getElementById('donut-svg');
    if (svg) svg.innerHTML = circles;
    const legend = document.getElementById('donut-legend');
    if (legend) legend.innerHTML = segs.map(s =>
        `<div class="an-leg-item" onclick="setLevelFromAnalytics('${s.k}')">
           <span class="an-leg-dot" style="background:${s.color}"></span>${esc(s.label)}
           <span class="an-leg-ct">${s.n}</span>
         </div>`).join('');

    // Per-service breakdown — top 8 by volume, bar length relative to the busiest service,
    // red fill + a warning marker when that service has any Error/Critical events.
    const svcCounts = {}, svcErr = {};
    allEvents.forEach(e => {
        const svc = (e.category || 'Unknown').split('.').pop() || 'Unknown';
        svcCounts[svc] = (svcCounts[svc] || 0) + 1;
        if (e.levelShort === 'ERR' || e.levelShort === 'CRT') svcErr[svc] = (svcErr[svc] || 0) + 1;
    });
    const entries = Object.entries(svcCounts).sort((a, b) => b[1] - a[1]).slice(0, 8);
    const max = entries.length ? entries[0][1] : 1;
    const breakdown = document.getElementById('svc-breakdown');
    if (breakdown) {
        breakdown.innerHTML = entries.length ? entries.map(([svc, n]) => {
            const pct    = Math.max(4, Math.round(n / max * 100));
            const hasErr = (svcErr[svc] || 0) > 0;
            return `<div class="svc-bar-row" onclick="filterBySvc(null,'${esc(svc)}')">
              <span class="svc-bar-name" title="${esc(svc)}">${esc(svc)}</span>
              <span class="svc-bar-track"><span class="svc-bar-fill${hasErr ? ' has-err' : ''}" style="width:${pct}%"></span></span>
              <span class="svc-bar-ct">${n}${hasErr ? ' ⚠' : ''}</span>
            </div>`;
        }).join('') : '<span class="d-empty">No events yet</span>';
    }
}

// Clicking a donut slice/legend row re-uses the existing sidebar level filter so active-state
// highlighting and the rest of the filter pipeline (search tags, footer, URL hash) stay in sync.
function setLevelFromAnalytics(level) {
    const target = Array.from(document.querySelectorAll('.sb-lf'))
        .find(el => (el.getAttribute('onclick') || '').includes(`'${level}'`));
    if (target) setLevel(target, level);
    else { activeLevel = level; renderAll(); updateSearchTags(); pushFilterState(); }
}

// ══════════════════════════════════════════════════════════════════════
// v1.2 — SAVED VIEWS
// ══════════════════════════════════════════════════════════════════════
const BUILTIN_VIEWS = [
    {name: 'Errors only',      level: 'ERR'},
    {name: 'Critical only',    level: 'CRT'},
    {name: 'Last 5 minutes',   time: 5},
];

function getCustomViews() {
    try { return JSON.parse(localStorage.getItem('sinksharp_saved_views') || '[]'); }
    catch { return []; }
}

function allViews() {
    return [...BUILTIN_VIEWS.map(v => ({...v, builtin: true})), ...getCustomViews()];
}

function toggleViewsPanel() {
    const panel = document.getElementById('views-panel');
    const open  = panel.classList.toggle('open');
    if (open) {
        renderViewsList();
        setTimeout(() => document.addEventListener('click', closeViewsPanelOutside, {once:true}), 0);
    }
}

function closeViewsPanelOutside(e) {
    const wrap = document.getElementById('views-wrap');
    if (wrap && !wrap.contains(e.target)) document.getElementById('views-panel').classList.remove('open');
}

function renderViewsList() {
    const list = document.getElementById('views-list');
    if (!list) return;
    const rows = allViews();
    list.innerHTML = rows.length ? rows.map((v, i) =>
        `<div class="view-row" onclick="applyView(${i})">
           <span>${esc(v.name)}</span>
           ${v.builtin ? '' : `<button onclick="event.stopPropagation();deleteView(${i})" title="Delete">✕</button>`}
         </div>`).join('') : '<span class="d-empty">No saved views yet</span>';
}

function applyView(i) {
    const v = allViews()[i];
    if (!v) return;
    activeLevel    = v.level || '';
    activeSvc      = v.svc   || '';
    searchTerm     = v.q     || '';
    timeFilterMins = v.time  || 0;
    customFrom = 0; customTo = 0;
    document.getElementById('search-input').value = searchTerm;
    document.querySelectorAll('.sb-lf').forEach(el =>
        el.classList.toggle('active', (el.getAttribute('onclick') || '').includes(`'${activeLevel}'`)));
    document.getElementById('btn-range')?.classList.remove('on');
    document.querySelectorAll('.tf').forEach(btn => {
        const m = parseInt((btn.getAttribute('onclick') || '').match(/\d+/)?.[0] || '0', 10);
        btn.classList.toggle('on', m === timeFilterMins);
    });
    renderAll();
    rebuildServiceList();
    updateSearchTags();
    updateFooter();
    pushFilterState();
    document.getElementById('views-panel').classList.remove('open');
}

function saveCurrentView() {
    const name = prompt('Name this view:');
    if (!name) return;
    const custom = getCustomViews();
    custom.push({name, level: activeLevel, svc: activeSvc, q: searchTerm, time: timeFilterMins});
    localStorage.setItem('sinksharp_saved_views', JSON.stringify(custom));
    renderViewsList();
}

function deleteView(i) {
    const customIdx = i - BUILTIN_VIEWS.length;
    if (customIdx < 0) return;   // built-ins can't be deleted
    const custom = getCustomViews();
    custom.splice(customIdx, 1);
    localStorage.setItem('sinksharp_saved_views', JSON.stringify(custom));
    renderViewsList();
}

// ══════════════════════════════════════════════════════════════════════
// v1.2 — BROWSER ALERT RULE (client-side only — see the panel's own note
// about SinkSharp.Alerting for real Slack/Teams delivery)
// ══════════════════════════════════════════════════════════════════════
function toggleAlertsPanel() {
    const panel = document.getElementById('alerts-panel');
    const open  = panel.classList.toggle('open');
    if (open) {
        if (alertRule) {
            document.getElementById('al-level').value  = alertRule.level;
            document.getElementById('al-count').value  = alertRule.count;
            document.getElementById('al-window').value = alertRule.mins;
        }
        renderAlertStatus();
        setTimeout(() => document.addEventListener('click', closeAlertsPanelOutside, {once:true}), 0);
    }
}

function closeAlertsPanelOutside(e) {
    const wrap = document.getElementById('alerts-wrap');
    if (wrap && !wrap.contains(e.target)) document.getElementById('alerts-panel').classList.remove('open');
}

function saveAlertRule() {
    const level  = document.getElementById('al-level').value;
    const count  = Math.max(1, parseInt(document.getElementById('al-count').value, 10) || 5);
    const mins   = Math.max(1, parseInt(document.getElementById('al-window').value, 10) || 5);
    alertRule = {level, count, mins};
    localStorage.setItem('sinksharp_alert_rule', JSON.stringify(alertRule));
    alertHits = [];
    alertCooldownUntil = 0;
    if ('Notification' in window && Notification.permission === 'default') Notification.requestPermission();
    renderAlertStatus();
}

function disableAlertRule() {
    alertRule = null;
    alertHits = [];
    localStorage.removeItem('sinksharp_alert_rule');
    const badge = document.getElementById('alerts-badge');
    if (badge) badge.style.display = 'none';
    renderAlertStatus();
}

// Called once per genuinely new live event (not history replay / "Load older" backfill —
// those would otherwise flood the window with events the user already knew about).
function evaluateAlertRule(e) {
    if (!alertRule) return;
    const lvl = e.levelShort;
    const matches = alertRule.level === 'ERR'
        ? (lvl === 'ERR' || lvl === 'CRT')
        : (lvl === 'WRN' || lvl === 'ERR' || lvl === 'CRT');
    if (!matches) return;

    const now = Date.now();
    alertHits.push(now);
    const cutoff = now - alertRule.mins * 60000;
    alertHits = alertHits.filter(t => t >= cutoff);

    if (alertHits.length >= alertRule.count && now >= alertCooldownUntil) {
        fireAlert(e);
        alertCooldownUntil = now + 5 * 60000;   // 5 min cooldown — mirrors AlertRule's default
        alertHits = [];
    }
    renderAlertStatus();
}

function fireAlert(e) {
    const what = alertRule.level === 'ERR' ? 'errors' : 'warnings+';
    const msg  = `${alertRule.count} ${what} in ${alertRule.mins}m — latest: ` +
        (e.message || e.renderedMessage || e.messageTemplate || '').slice(0, 100);
    const badge = document.getElementById('alerts-badge');
    if (badge) badge.style.display = 'inline';
    if ('Notification' in window && Notification.permission === 'granted') {
        try { new Notification('SinkSharp alert', {body: msg}); } catch {}
    }
    const status = document.getElementById('alert-status');
    if (status) status.dataset.lastFired = new Date().toLocaleTimeString();
}

function renderAlertStatus() {
    const el = document.getElementById('alert-status');
    if (!el) return;
    if (!alertRule) { el.textContent = 'No alert rule set.'; return; }
    const what = alertRule.level === 'ERR' ? 'errors (+ critical)' : 'warnings or worse';
    const last = el.dataset.lastFired ? ` · last fired ${el.dataset.lastFired}` : '';
    el.innerHTML = `Watching: <b>${alertRule.count} ${esc(what)} / ${alertRule.mins}m</b> — ` +
        `${alertHits.length}/${alertRule.count} now${last}`;
}

// ══════════════════════════════════════════════════════════════════════
// v1.2 — SHOW SURROUNDING LOGS (chronological neighbors, filters ignored)
// ══════════════════════════════════════════════════════════════════════
function showSurrounding(id) {
    const idx = allEvents.findIndex(x => x.id === id);
    if (idx < 0) return;
    const start = Math.max(0, idx - 5), end = Math.min(allEvents.length, idx + 6);
    const slice = allEvents.slice(start, end);
    const rows = slice.map(e => {
        const time = new Date(e.timestamp).toLocaleTimeString('en-GB',
            {hour:'2-digit', minute:'2-digit', second:'2-digit'});
        const msg  = (e.message || e.renderedMessage || e.messageTemplate || '');
        const cur  = e.id === id ? ' style="background:var(--bg4);border-left:2px solid var(--accent)"' : '';
        return `<div${cur} style="display:flex;gap:8px;padding:3px 6px;font-size:11px;cursor:pointer" onclick="selectRow('${e.id}')">
          <span style="color:var(--muted);flex-shrink:0">${esc(time)}</span>
          <span class="log-lvl lvl-${e.levelShort||'INF'}" style="flex-shrink:0">${esc(e.levelShort||'INF')}</span>
          <span style="overflow:hidden;text-overflow:ellipsis;white-space:nowrap">${esc(msg)}</span>
        </div>`;
    });
    document.getElementById('tab-details')?.insertAdjacentHTML('beforeend',
        `<div class="d-sect" style="margin-top:12px">Surrounding events (chronological, filters ignored)</div>` +
        `<div style="border:1px solid var(--border);border-radius:var(--radius)">${rows.join('')}</div>`);
}


// ── Shareable URL with active filters (#2) ─────────────────────────────────
// Format: #level=ERR&service=OrderApi&corr=abc123&q=payment&time=60
function pushFilterState() {
    const params = new URLSearchParams();
    if (activeLevel)      params.set('level',   activeLevel);
    if (activeSvc)        params.set('service',  activeSvc);
    if (corrFilter)       params.set('corr',     corrFilter);
    if (searchTerm)       params.set('q',        searchTerm);
    if (timeFilterMins)   params.set('time',     String(timeFilterMins));
    const hash = params.toString() ? '#' + params.toString() : location.pathname + location.search;
    history.replaceState(null, '', params.toString() ? '#' + params.toString() : location.pathname + location.search);
}

function applyFiltersFromHash() {
    const hash = location.hash.startsWith('#') ? location.hash.slice(1) : '';
    if (!hash) return;
    const params = new URLSearchParams(hash);

    if (params.has('level')) {
        const lv = params.get('level');
        activeLevel = lv;
        document.querySelectorAll('.sb-lf').forEach(el => {
            el.classList.toggle('active', el.getAttribute('onclick').includes("'" + lv + "'") || (lv === '' && el.getAttribute('onclick').includes("''")));
        });
    }
    if (params.has('service')) {
        activeSvc = params.get('service');
    }
    if (params.has('corr')) {
        corrFilter = params.get('corr');
    }
    if (params.has('q')) {
        searchTerm = params.get('q');
        const inp = document.getElementById('search-input');
        if (inp) inp.value = searchTerm;
    }
    if (params.has('time')) {
        const mins = parseInt(params.get('time'), 10);
        timeFilterMins = isNaN(mins) ? 0 : mins;
        document.querySelectorAll('.tf').forEach(btn => {
            const m = parseInt(btn.getAttribute('onclick').match(/\d+/) || ['0'], 10);
            btn.classList.toggle('on', m === timeFilterMins);
        });
    }
    if (params.toString()) {
        renderAll();
        updateSearchTags();
        updateFooter();
    }
}

let isDark = true;

function toggleTheme() {
    isDark = !isDark;
    document.documentElement.setAttribute('data-theme', isDark ? '' : 'light');
    const btn = document.getElementById('btn-theme');
    if (btn) btn.textContent = isDark ? '🌙' : '☀️';
}

// ══════════════════════════════════════════════════════════════════════
// INIT
// ══════════════════════════════════════════════════════════════════════
applyFiltersFromHash();
renderTokenUI();
renderAlertStatus();
document.getElementById('log-list').addEventListener('scroll', function() {
    if (this.scrollTop === 0) {
        autoScroll = true;
        const btn = document.getElementById('btn-autoscroll');
        if (btn) btn.classList.add('on');
    } else if (autoScroll && this.scrollTop > 60) {
        autoScroll = false;
        const btn = document.getElementById('btn-autoscroll');
        if (btn) btn.classList.remove('on');
    }
});
</script>
</body>
</html>
""";
}
