// PitStop action screens: Game mode, Startup, Cleanup, History, Settings.
// The page never changes anything itself: it asks PitStop (C#), always after a confirm box that lists exactly what will happen.
"use strict";

const host = (type, data = {}) => window.chrome?.webview?.postMessage({ type, ...data });
const $ = id => document.getElementById(id);
const h = s => String(s ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" }[c]));
const fmtBytes = b => b < 1024 ? `${b} B` : b < 1048576 ? `${Math.round(b / 1024)} KB` : b < 1073741824 ? `${Math.round(b / 1048576)} MB` : `${(b / 1073741824).toFixed(1)} GB`;
const plural = (n, w) => `${n} ${w}${n === 1 ? "" : "s"}`;

// ---------- navigation ----------
const loaded = {};
const LOADERS = { game: () => host("gm.load"), startup: () => host("st.load"), cleanup: () => renderCleanupStart(), history: () => host("hi.load"), settings: () => host("se.load") };
const RELOAD_EACH_TIME = new Set(["history", "game"]);
document.querySelectorAll(".nav[data-view]").forEach(a => a.addEventListener("click", () => show(a.dataset.view)));
function show(view) {
  document.querySelectorAll(".nav[data-view]").forEach(a => a.classList.toggle("on", a.dataset.view === view));
  document.querySelectorAll(".view").forEach(v => v.classList.toggle("on", v.id === "v-" + view));
  document.querySelector("main").scrollTop = 0;
  if ((!loaded[view] || RELOAD_EACH_TIME.has(view)) && LOADERS[view]) { loaded[view] = true; LOADERS[view](); }
}

// ---------- confirm box + toast ----------
function confirmBox(title, bodyHtml, yes = "Go ahead") {
  return new Promise(resolve => {
    $("mTitle").textContent = title; $("mBody").innerHTML = bodyHtml; $("mYes").textContent = yes;
    $("modal").hidden = false; $("mYes").focus();
    const done = v => { $("modal").hidden = true; $("mYes").onclick = $("mNo").onclick = null; resolve(v); };
    $("mYes").onclick = () => done(true); $("mNo").onclick = () => done(false);
  });
}
let toastTimer;
function toast(text, bad = false) {
  const t = $("toast"); t.textContent = text; t.className = "toast" + (bad ? " bad" : ""); t.hidden = false;
  clearTimeout(toastTimer); toastTimer = setTimeout(() => t.hidden = true, Math.min(12000, 3500 + text.length * 40));
}
const busy = (el, text) => el.innerHTML = `<div class="loading"><span class="spin"></span>${h(text)}</div>`;
const listHtml = (items, max = 12) => `<ul>${items.slice(0, max).map(x => `<li>${h(x)}</li>`).join("")}${items.length > max ? `<li>…and ${items.length - max} more</li>` : ""}</ul>`;

// ================= GAME MODE =================
let gm = { apps: [], active: null, force: false, outcomes: null };
$("gmRefresh").onclick = () => { gm.outcomes = null; busy($("gmBody"), "Looking at what's running…"); host("gm.load"); };

function renderGame() {
  const body = $("gmBody");
  let html = "";
  if (gm.outcomes) {
    html += `<div class="card"><h2>What happened</h2><ul class="outcomes">${gm.outcomes.map(o =>
      `<li><b>${h(o.name)}</b><span class="${o.closed ? "" : "muted"}">${h(o.result)}</span></li>`).join("")}</ul></div>`;
  }
  if (gm.active) {
    const a = gm.active;
    html += `<div class="card active"><div class="card-h"><h2><span class="chip accent">ON</span> Game mode is on</h2><button class="btn" id="gmStop">Back to normal</button></div>
      <p class="muted">Started ${h(a.when)}. ${h(a.note || "")}</p>
      <p class="muted small" style="margin-top:6px">Back to normal reopens: ${h(a.lines.join(", ")) || "nothing (no apps were closed)"}</p></div>`;
    body.innerHTML = html;
    $("gmStop").onclick = async () => {
      if (!await confirmBox("Back to normal?", `<p>PitStop will reopen:</p>${listHtml(a.lines)}<p>Apps that are already open again are skipped.</p>`, "Reopen them")) return;
      busy($("gmBody"), "Reopening your apps…"); host("gm.stop");
    };
    return;
  }
  if (!gm.apps.length) {
    body.innerHTML = html + `<div class="card"><p class="empty">No heavy background apps are running right now. Your PC is ready to play.</p></div>`;
    return;
  }
  const cats = [...new Set(gm.apps.map(a => a.category))];
  html += `<div class="card"><div class="card-h"><h2>Suggested apps to close</h2><span class="muted small">Ticked ones will be closed. PitStop remembers your ticks.</span></div>`;
  for (const c of cats) {
    html += `<div class="group-h">${h(c)}</div><ul class="rows">`;
    for (const a of gm.apps.filter(x => x.category === c)) {
      html += `<li class="row ${a.canClose ? "" : "disabled"}"><input type="checkbox" class="check gm-tick" data-key="${h(a.key)}" ${a.ticked ? "checked" : ""} ${a.canClose ? "" : "disabled"}>
        <div><div class="nm">${h(a.name)}</div>${a.note ? `<div class="meta">${h(a.note)}</div>` : ""}${a.cantReason ? `<div class="warnline">${h(a.cantReason)}</div>` : ""}</div>
        <div class="side-r">${h(a.why)}</div></li>`;
    }
    html += `</ul>`;
  }
  html += `</div><div class="bar-actions"><label class="inline"><input type="checkbox" class="check" id="gmForce" ${gm.force ? "checked" : ""}>If an app won't close, force it (it may lose unsaved work)</label>
    <button class="btn" id="gmStart"></button></div>`;
  body.innerHTML = html;
  const update = () => { const n = body.querySelectorAll(".gm-tick:checked").length; $("gmStart").textContent = n ? `Start game mode: close ${plural(n, "app")}` : "Tick the apps to close"; $("gmStart").disabled = !n; };
  body.querySelectorAll(".gm-tick").forEach(c => c.onchange = update); update();
  $("gmStart").onclick = async () => {
    const picked = [...body.querySelectorAll(".gm-tick:checked")].map(c => c.dataset.key);
    const names = gm.apps.filter(a => picked.includes(a.key)).map(a => a.name);
    const force = $("gmForce").checked;
    if (!await confirmBox("Start game mode?", `<p>PitStop will ask these apps to close, like clicking their X:</p>${listHtml(names)}
      <p>${force ? "Any app that won't close politely will be <b>forced</b> closed, which can lose unsaved work." : "Apps that won't close politely are left open and listed."}</p>
      <p><b>Back to normal</b> reopens them afterwards.</p>`, "Close them")) return;
    busy(body, "Closing apps politely… (this can take up to 10 seconds)");
    host("gm.start", { keys: picked, force });
  };
}

// ================= STARTUP =================
let st = { items: [], pending: {} };
const VERDICT_CLASS = { "Not needed": "good", "Your choice": "choice", "Keep on": "keep", "Not sure": "" };
function renderStartup() {
  const body = $("stBody");
  if (!st.items.length) { body.innerHTML = `<div class="card"><p class="empty">No startup apps found.</p></div>`; return; }
  const on = st.items.filter(i => i.enabled), off = st.items.filter(i => !i.enabled);
  const row = i => {
    const want = st.pending[i.id] ?? i.enabled;
    return `<li class="row norow-check ${want ? "" : "offrow"}">
      <div><div class="nm">${h(i.name)} <span class="chip ${VERDICT_CLASS[i.verdict] ?? ""}">${h(i.verdict)}</span>${i.allUsers ? ` <span class="chip">Everyone on this PC · needs admin</span>` : ""}</div>
        <div class="meta">${h(i.what)}. ${h(i.why)}</div>
        <div class="pathline" title="${h(i.command)}">${h(i.publisher ? i.publisher + " · " : "")}${h(i.command)}</div></div>
      <div class="side-r"><input type="checkbox" class="switch st-sw ${st.pending[i.id] !== undefined ? "changed" : ""}" data-id="${h(i.id)}" ${want ? "checked" : ""} title="${want ? "Starts with Windows" : "Switched off"}"></div></li>`;
  };
  body.innerHTML = `<div class="card"><div class="card-h"><h2>Starts with Windows <span class="muted small">(${on.length})</span></h2></div><ul class="rows">${on.map(row).join("")}</ul></div>
    ${off.length ? `<div class="card"><div class="card-h"><h2>Switched off <span class="muted small">(${off.length})</span></h2></div><ul class="rows">${off.map(row).join("")}</ul></div>` : ""}
    <div class="bar-actions"><span class="what" id="stWhat"></span><button class="btn ghost" id="stReset">Clear</button><button class="btn" id="stApply"></button></div>`;
  body.querySelectorAll(".st-sw").forEach(sw => sw.onchange = () => {
    const item = st.items.find(i => i.id === sw.dataset.id);
    if (sw.checked === item.enabled) delete st.pending[item.id]; else st.pending[item.id] = sw.checked;
    renderStartup();
  });
  const offs = Object.entries(st.pending).filter(([, v]) => !v).map(([k]) => k), ons = Object.entries(st.pending).filter(([, v]) => v).map(([k]) => k);
  const n = offs.length + ons.length;
  $("stWhat").innerHTML = n ? `<b>${[offs.length ? `${offs.length} to switch off` : "", ons.length ? `${ons.length} to switch on` : ""].filter(Boolean).join(", ")}</b>` : "Flip the switches you want to change, then apply.";
  $("stApply").textContent = n ? "Review and apply" : "Nothing changed yet"; $("stApply").disabled = !n; $("stReset").hidden = !n;
  $("stReset").onclick = () => { st.pending = {}; renderStartup(); };
  $("stApply").onclick = async () => {
    const name = id => st.items.find(i => i.id === id)?.name ?? id;
    const admin = [...offs, ...ons].some(id => st.items.find(i => i.id === id)?.allUsers);
    if (!await confirmBox("Change startup apps?", `${offs.length ? `<p>Stop these starting with Windows:</p>${listHtml(offs.map(name))}` : ""}
      ${ons.length ? `<p>Start these with Windows again:</p>${listHtml(ons.map(name))}` : ""}
      <p>Nothing is uninstalled or deleted. It's the same switch Task Manager uses, and you can undo it in History.</p>
      ${admin ? "<p><b>Windows will ask for admin rights</b> for apps that start for everyone on this PC.</p>" : ""}`, "Apply")) return;
    busy(body, "Changing startup apps…");
    st.queue = []; if (offs.length) st.queue.push({ ids: offs, on: false }); if (ons.length) st.queue.push({ ids: ons, on: true });
    st.problems = []; st.pending = {};
    host("st.set", st.queue.shift());
  };
}

// ================= CLEANUP =================
let cl = { items: [], picked: new Set(), folders: [], days: 90, expanded: {}, scanned: false };
const CAT_ORDER = ["Old temporary files", "Leftover installers", "Old downloads", "Duplicate files"];
const CAT_NOTE = {
  "Old temporary files": "Files apps left behind in your temp folder and haven't touched for a week or more. Files that are still in use are skipped.",
  "Leftover installers": "Setup files in your Downloads folder. The apps they installed keep working without them.",
  "Old downloads": "Files you downloaded a while ago. PitStop can't tell if you still use them, so check before ticking.",
  "Duplicate files": "Exact copies of another file (same contents). The oldest copy is always kept and isn't listed.",
};
function renderCleanupStart() {
  const ages = [30, 60, 90, 180, 365];
  $("clBody").innerHTML = `<div class="card"><div class="card-h"><h2>Look for files to clean up</h2><button class="btn" id="clScan">${cl.scanned ? "Look again" : "Scan my PC"}</button></div>
    <p class="muted">PitStop looks in your temp folder and Downloads, and for duplicates in the folders below. Program and game folders are always left alone. Looking changes nothing.</p>
    <div class="setrow" style="padding-bottom:6px"><div>Count downloads as "old" after</div><select id="clDays">${ages.map(d => `<option value="${d}" ${d === cl.days ? "selected" : ""}>${d < 365 ? d + " days" : "1 year"}</option>`).join("")}</select></div>
    <div style="margin-top:10px">Folders to check for duplicates:</div>
    <div class="folders" id="clFolders">${cl.folders.map(f => `<span title="${h(f)}">${h(f)}<button data-f="${h(f)}" title="Remove">×</button></span>`).join("") || `<span class="muted">Downloads and Desktop</span>`}
      <button class="btn ghost small" id="clAdd">Add folder…</button></div></div>`;
  $("clScan").onclick = () => { cl.days = +$("clDays").value; scanRing(0, "Starting…"); host("cl.scan", { days: cl.days }); };
  $("clAdd").onclick = () => host("cl.addFolder");
  $("clFolders").querySelectorAll("button[data-f]").forEach(b => b.onclick = () => host("cl.removeFolder", { folder: b.dataset.f }));
}
function scanRing(pct, text) {
  if (!$("clRing")) $("clBody").innerHTML = `<div class="card"><div class="scanring"><div class="aring"><svg viewBox="0 0 120 120"><circle class="t" cx="60" cy="60" r="52"/><circle class="v" id="clRing" cx="60" cy="60" r="52" pathLength="100"/></svg><div class="apct" id="clPct">0%</div></div><div class="atitle">Analyzing your PC</div><div class="astep" id="clStep"></div></div></div>`;
  $("clRing").style.strokeDashoffset = 100 - pct; $("clPct").textContent = Math.round(pct) + "%"; $("clStep").textContent = text;
}
function renderCleanup() {
  const body = $("clBody");
  const cats = CAT_ORDER.map(c => ({ c, items: cl.items.filter(i => i.category === c).sort((a, b) => b.size - a.size) })).filter(x => x.items.length);
  if (!cats.length) { renderCleanupStart(); body.insertAdjacentHTML("beforeend", `<div class="card"><p class="empty">Nothing to clean up. Nice and tidy.</p></div>`); return; }
  let html = `<div class="card"><div class="card-h"><h2>Found ${plural(cl.items.length, "file")} · ${fmtBytes(cl.items.reduce((s, i) => s + i.size, 0))}</h2><button class="btn ghost small" id="clAgain">Change options / look again</button></div>
    <p class="muted small">Nothing is ticked for you. Tick what you want gone. Space comes back when you empty the Recycle Bin; until then you can put files back from History.</p></div>`;
  for (const { c, items } of cats) {
    const all = items.every(i => cl.picked.has(i.path)), some = items.some(i => cl.picked.has(i.path));
    const showN = cl.expanded[c] ? items.length : 8;
    html += `<div class="card cat"><div class="card-h"><h2><input type="checkbox" class="check cl-all" data-c="${h(c)}" ${all ? "checked" : ""} title="Tick all">${h(c)} <span class="muted small">${plural(items.length, "file")}</span></h2><span class="size">${fmtBytes(items.reduce((s, i) => s + i.size, 0))}</span></div>
      <p class="muted small" style="margin-top:4px">${h(CAT_NOTE[c])}${some && !all ? ` <b>${items.filter(i => cl.picked.has(i.path)).length} ticked.</b>` : ""}</p>
      <ul class="rows">${items.slice(0, showN).map(i => `<li class="row"><input type="checkbox" class="check cl-one" data-p="${h(i.path)}" ${cl.picked.has(i.path) ? "checked" : ""}>
        <div><div class="nm">${h(i.path.split("\\").pop())}</div><div class="meta">${h(i.detail)}</div>${i.cloudNote ? `<div class="warnline">${h(i.cloudNote)}</div>` : ""}
          <div class="pathline" title="${h(i.path)}">${h(i.path)} · <button class="linkish cl-show" data-p="${h(i.path)}">Show in folder</button></div></div>
        <div class="side-r">${fmtBytes(i.size)}</div></li>`).join("")}</ul>
      ${items.length > showN ? `<button class="linkish more cl-more" data-c="${h(c)}">Show all ${items.length}</button>` : ""}</div>`;
  }
  const pickedItems = cl.items.filter(i => cl.picked.has(i.path));
  html += `<div class="bar-actions"><span class="what">${pickedItems.length ? `<b>${plural(pickedItems.length, "file")} ticked · ${fmtBytes(pickedItems.reduce((s, i) => s + i.size, 0))}</b>` : "Tick the files you want to move to the Recycle Bin."}</span>
    <button class="btn" id="clGo" ${pickedItems.length ? "" : "disabled"}>Move to Recycle Bin</button></div>`;
  body.innerHTML = html;
  body.querySelectorAll(".cl-one").forEach(c => c.onchange = () => { c.checked ? cl.picked.add(c.dataset.p) : cl.picked.delete(c.dataset.p); renderCleanup(); });
  body.querySelectorAll(".cl-all").forEach(c => c.onchange = () => { cl.items.filter(i => i.category === c.dataset.c).forEach(i => c.checked ? cl.picked.add(i.path) : cl.picked.delete(i.path)); renderCleanup(); });
  body.querySelectorAll(".cl-more").forEach(b => b.onclick = () => { cl.expanded[b.dataset.c] = true; renderCleanup(); });
  body.querySelectorAll(".cl-show").forEach(b => b.onclick = () => host("cl.show", { path: b.dataset.p }));
  $("clAgain").onclick = renderCleanupStart;
  $("clGo").onclick = async () => {
    const cloud = pickedItems.filter(i => i.cloudNote).length;
    const byCat = CAT_ORDER.map(c => [c, pickedItems.filter(i => i.category === c)]).filter(([, l]) => l.length);
    if (!await confirmBox(`Move ${plural(pickedItems.length, "file")} to the Recycle Bin?`,
      `<ul>${byCat.map(([c, l]) => `<li>${h(c)}: ${plural(l.length, "file")}, ${fmtBytes(l.reduce((s, i) => s + i.size, 0))}</li>`).join("")}</ul>
       ${cloud ? `<p><b>${plural(cloud, "file")} ${cloud === 1 ? "is" : "are"} in a cloud folder</b>: recycling ${cloud === 1 ? "it" : "them"} also removes ${cloud === 1 ? "it" : "them"} from your cloud and other devices.</p>` : ""}
       <p>Nothing is deleted for good. You can put them back from History, or from the Recycle Bin, until you empty it.</p>`, "Move to Recycle Bin")) return;
    busy(body, "Moving files to the Recycle Bin…");
    host("cl.recycle", { paths: pickedItems.map(i => i.path) });
  };
}

// ================= HISTORY =================
const STATE_CHIP = { Done: ["Done", "good"], PartlyDone: ["Partly done", "choice"], Failed: ["Didn't work", "hot"], Undone: ["Put back", "keep"], CannotUndo: ["Can't undo", "hot"], InProgress: ["Interrupted", "choice"] };
function renderHistory(items) {
  const body = $("hiBody");
  $("hiUndoAll").disabled = !items.some(c => c.canUndo);
  if (!items.length) { body.innerHTML = `<div class="card"><p class="empty">PitStop hasn't changed anything yet.</p></div>`; return; }
  body.innerHTML = `<div class="card hist"><ul class="rows">${items.map(c => {
    const [label, cls] = STATE_CHIP[c.state] ?? [c.state, ""];
    return `<li class="row"><div><div class="when">${h(c.when)}${c.undoneAt ? ` · put back ${h(c.undoneAt)}` : ""}</div>
      <div class="nm">${h(c.title)} <span class="chip ${cls}">${label}</span></div>
      ${c.lines?.length ? `<div class="lines">${h(c.lines.slice(0, 8).join(", "))}${c.lines.length > 8 ? "…" : ""}</div>` : ""}
      ${c.note ? `<div class="meta">${h(c.note)}</div>` : ""}</div>
      <div class="side-r">${c.canUndo ? `<button class="btn ghost small hi-undo" data-id="${h(c.id)}">Undo</button>` : ""}</div></li>`;
  }).join("")}</ul></div>`;
  body.querySelectorAll(".hi-undo").forEach(b => b.onclick = async () => {
    const c = items.find(x => x.id === b.dataset.id);
    if (!await confirmBox("Undo this change?", `<p><b>${h(c.title)}</b></p>${c.lines?.length ? listHtml(c.lines) : ""}<p>PitStop will put this back the way it was.</p>`, "Undo")) return;
    busy(body, "Putting it back…"); host("hi.undo", { id: c.id });
  });
}
$("hiUndoAll").onclick = async () => {
  if (!await confirmBox("Undo everything?", "<p>PitStop will put back every change it has made that can still be undone, newest first: reopen apps, switch startup apps back, and restore files from the Recycle Bin.</p>", "Undo everything")) return;
  busy($("hiBody"), "Putting everything back…"); host("hi.undoAll");
};

// ================= SETTINGS =================
let saveTimer;
function renderSettings(s) {
  $("seBody").innerHTML = `<div class="card">
    <div class="setrow"><div><b>Warn me when an app hogs the PC</b><div class="meta">PitStop sits by the clock and pops up a note if one app uses too much for too long.</div></div><input type="checkbox" class="switch" id="seWarn" ${s.warningsOn ? "checked" : ""}></div>
    <div class="setrow"><div>CPU limit<div class="meta">Warn when one app uses more than this share of your whole CPU.</div></div><div><input type="range" id="seCpu" min="20" max="100" step="5" value="${s.cpuLimit}"><output id="oCpu"></output></div></div>
    <div class="setrow"><div>Memory limit<div class="meta">Warn when one app uses more than this share of your memory.</div></div><div><input type="range" id="seMem" min="10" max="90" step="5" value="${s.memoryLimit}"><output id="oMem"></output></div></div>
    <div class="setrow"><div>For how long<div class="meta">Short spikes are normal; this is how long it has to last.</div></div><div><input type="range" id="seMin" min="1" max="15" step="1" value="${s.minutes}"><output id="oMin"></output></div></div>
  </div>
  <div class="card">
    <div class="setrow"><div><b>Start PitStop with Windows</b><div class="meta">Starts quietly by the clock (about 25 MB of memory) so warnings work from the moment you sign in.</div></div><input type="checkbox" class="switch" id="seStart" ${s.startWithWindows ? "checked" : ""}></div>
  </div>
  <div class="card">
    <div class="setrow"><div><b>About PitStop</b> ${h(s.version || "")}<div class="meta">PitStop never sends anything online and never runs virus scans. Your settings and undo history are kept in <span class="pathline" style="display:inline">${h(s.dataFolder)}</span>.</div></div><div></div></div>
  </div>`;
  const out = () => { $("oCpu").textContent = $("seCpu").value + "%"; $("oMem").textContent = $("seMem").value + "%"; $("oMin").textContent = plural(+$("seMin").value, "min"); };
  out();
  const save = (now = false) => {
    clearTimeout(saveTimer);
    saveTimer = setTimeout(() => host("se.save", { warningsOn: $("seWarn").checked, cpuLimit: +$("seCpu").value, memoryLimit: +$("seMem").value, minutes: +$("seMin").value, startWithWindows: $("seStart").checked }), now ? 0 : 400);
  };
  ["seCpu", "seMem", "seMin"].forEach(id => $(id).oninput = () => { out(); save(); });
  $("seWarn").onchange = () => save(true);
  $("seStart").onchange = () => save(true);
}

// ================= messages from PitStop =================
window.PitStopScreens = {
  on(m) {
    switch (m.type) {
      case "gm.state": gm.apps = m.apps; gm.active = m.active; gm.force = m.force; renderGame(); break;
      case "gm.done": gm.outcomes = m.outcomes; gm.active = m.active; gm.apps = []; renderGame(); if (!m.active) host("gm.load"); break;
      case "gm.stopped": toast(m.note, !m.ok); gm.outcomes = null; gm.active = null; host("gm.load"); break;
      case "st.list": st.items = m.items; st.pending = {}; renderStartup(); break;
      case "st.done":
        st.items = m.items; st.problems.push(...m.problems);
        if (st.queue.length) { host("st.set", st.queue.shift()); break; }
        renderStartup(); toast(st.problems.length ? st.problems.join(" ") : "Done. You can undo this in History.", st.problems.length > 0); break;
      case "cl.progress": scanRing(m.pct, m.text); break;
      case "cl.list": cl.items = m.items; cl.folders = m.folders; cl.days = m.days; cl.picked = new Set(); cl.expanded = {}; cl.scanned = true; renderCleanup(); break;
      case "cl.folders": cl.folders = m.folders; renderCleanupStart(); break;
      case "cl.done": {
        const left = m.skipped.length;
        toast(`Moved ${plural(m.moved, "file")} (${m.size}) to the Recycle Bin.` + (left ? ` ${left} left alone: ${m.skipped[0].why}` : ""), m.moved === 0);
        const gone = new Set(cl.items.map(i => i.path).filter(p => !m.skipped.some(s => s.path === p) && cl.picked.has(p)));
        cl.items = cl.items.filter(i => !gone.has(i.path)); cl.picked = new Set(); renderCleanup(); break;
      }
      case "hi.list": renderHistory(m.items); break;
      case "hi.result": toast(m.note, !m.ok); renderHistory(m.items); loaded.startup = false; break;
      case "se.state": renderSettings(m); break;
      case "error": toast(m.text, true); break;
    }
  },
};
