// PitStop action screens: Checkup, Game mode, Startup, Cleanup, History, Settings.
// The page never changes anything itself: it asks PitStop (C#), always after a confirm box that lists exactly what will happen.
"use strict";

const host = (type, data = {}) => window.chrome?.webview?.postMessage({ type, ...data });
const $ = id => document.getElementById(id);
// h(), attr(), plain() and num() are in app.js: every name on every screen goes through them.
const fmtBytes = b => b < 1024 ? `${b} B` : b < 1048576 ? `${Math.round(b / 1024)} KB` : b < 1073741824 ? `${Math.round(b / 1048576)} MB` : `${(b / 1073741824).toFixed(1)} GB`;
const plural = (n, w) => `${n} ${w}${n === 1 ? "" : "s"}`;

// ---------- navigation ----------
const loaded = {};
const LOADERS = { checkup: () => ckRun(), storage: () => sxStart(), game: () => { host("gm.load"); host("gr.list"); }, startup: () => host("st.load"), cleanup: () => openCleanup(), history: () => { lf.id = null; host("hi.load"); }, settings: () => host("se.load") };
const RELOAD_EACH_TIME = new Set(["history", "game", "checkup"]);
document.querySelectorAll(".nav[data-view]").forEach(a => {
  a.addEventListener("click", () => show(a.dataset.view));
  a.addEventListener("keydown", e => { if (e.key === "Enter" || e.key === " ") { e.preventDefault(); show(a.dataset.view); } });
});
function show(view) {
  document.querySelectorAll(".nav[data-view]").forEach(a => a.classList.toggle("on", a.dataset.view === view));
  document.querySelectorAll(".view").forEach(v => v.classList.toggle("on", v.id === "v-" + view));
  document.querySelector("main").scrollTop = 0;
  if ((!loaded[view] || RELOAD_EACH_TIME.has(view)) && LOADERS[view]) { loaded[view] = true; LOADERS[view](); }
}

// ---------- boxes (confirm, test report) + toast ----------
// One box at a time, and nothing behind it can be reached. Escape cancels. Closing gives the keyboard back to where it was.
let boxOpen = null;
function openBox(id, focusId, closed) {
  if (boxOpen) boxOpen(false);   // a second box replaces the first one, which counts as cancelled
  const cameFrom = document.activeElement, behind = [...document.body.children].filter(e => e.id !== id && e.id !== "toast");
  const onKey = e => { if (e.key === "Escape") { e.preventDefault(); done(false); } };
  const done = v => {
    if (boxOpen !== done) return;
    boxOpen = null;
    $(id).hidden = true;
    document.removeEventListener("keydown", onKey, true);
    behind.forEach(e => e.inert = false);
    if (cameFrom?.isConnected) cameFrom.focus();
    closed(v);
  };
  boxOpen = done;
  behind.forEach(e => e.inert = true);
  $(id).hidden = false; $(focusId).focus();
  document.addEventListener("keydown", onKey, true);
  return done;
}
// For a step that can't be undone, Cancel has the focus, so a stray Enter never confirms it.
function confirmBox(title, bodyHtml, yes = "Go ahead", danger = false) {
  return new Promise(resolve => {
    const done = openBox("modal", danger ? "mNo" : "mYes", v => { $("mYes").onclick = $("mNo").onclick = null; resolve(v); });
    $("mTitle").textContent = plain(title); $("mBody").innerHTML = bodyHtml; $("mYes").textContent = yes; $("mYes").className = "btn" + (danger ? " danger" : "");
    $("mYes").onclick = () => done(true); $("mNo").onclick = () => done(false);
  });
}
let toastTimer;
function toast(text, bad = false) {
  text = plain(text);
  const t = $("toast"); t.textContent = text; t.className = "toast" + (bad ? " bad" : ""); t.hidden = false;
  clearTimeout(toastTimer); toastTimer = setTimeout(() => t.hidden = true, Math.min(12000, 3500 + text.length * 40));
}
const busy = (el, text) => el.innerHTML = `<div class="loading"><span class="spin"></span>${h(text)}</div>`;
// a long list is folded, but every name can still be opened and read before saying yes
const listHtml = (items, max = 12) => `<ul>${items.slice(0, max).map(x => `<li>${h(x)}</li>`).join("")}${items.length > max
  ? `<li><details><summary>…and ${items.length - max} more</summary><ul>${items.slice(max).map(x => `<li>${h(x)}</li>`).join("")}</ul></details></li>` : ""}</ul>`;

// ================= GAME MODE =================
let gm = { apps: [], active: null, force: false, outcomes: null, reports: null, reportsOn: true, open: null };
$("gmRefresh").onclick = () => { gm.outcomes = null; busy($("gmBody"), "Looking at what's running…"); host("gm.load"); };

// the after-game reports have their own place under Game mode, so their list never redraws (or undoes) Game mode itself
function renderReports() {
  const body = $("grBody");
  body.replaceChildren();
  if (!gm.reports) return;
  const card = document.createElement("div");
  card.className = "card"; card.id = "grCard";
  card.innerHTML = `<div class="card-h"><h2>After-game reports</h2>${gm.reports.length ? `<button class="btn ghost small" id="grAll">Delete all</button>` : ""}</div>` +
    (gm.reports.length
      ? `<ul class="rows grlist">${gm.reports.map(r => `<li class="row"><div></div><div><div class="nm">${h(r.game)}</div><div class="meta">${h(r.when)} · played ${num(r.minutes)} min</div><div class="meta">${h(r.headline)}</div></div>
          <div class="side-r"><button class="btn ghost small gr-open" data-id="${attr(r.id)}">Open</button></div></li>`).join("")}</ul>`
      : `<p class="empty">${gm.reportsOn ? "After you play a game for 10 minutes or more, PitStop notes here what probably held it back. Nothing yet." : "After-game reports are off. You can turn them on in Settings."}</p>`) +
    `<p class="muted small" style="margin-top:8px">The last 10 are kept, only on this PC.${gm.reports.length && !gm.reportsOn ? " New ones are off in Settings." : ""}</p>`;
  body.appendChild(card);
  card.querySelectorAll(".gr-open").forEach(b => b.onclick = () => openGameReport(b.dataset.id));
  if ($("grAll")) $("grAll").onclick = async () => {
    if (!await confirmBox("Delete all after-game reports?", `<p>${h(plural(gm.reports.length, "report"))} will be deleted from this PC. This can't be undone, and it doesn't change anything else.</p>`, "Delete them", true)) return;
    host("gr.delete", { all: true });
  };
}

// one report, shown as plain text. Opened from the list or from the note by the clock.
function openGameReport(id) {
  const r = (gm.reports || []).find(x => x.id === id);
  if (!r) { toast("That after-game report was deleted."); return; }
  $("grTitle").textContent = plain(r.game);
  $("grWhen").textContent = plain(`${r.when} · played ${num(r.minutes)} minutes`);
  $("grHead").textContent = plain(r.headline);
  $("grWhy").textContent = plain(r.explain);
  const list = (ul, items) => { ul.replaceChildren(...(Array.isArray(items) ? items : []).map(t => { const li = document.createElement("li"); li.textContent = plain(t); return li; })); };
  list($("grNumbers"), r.numbers);
  list($("grUnsure"), r.unsure);
  $("grUnsureBox").hidden = !(Array.isArray(r.unsure) && r.unsure.length);
  const done = openBox("gameReport", "grClose", () => { $("grClose").onclick = $("grDelete").onclick = null; });
  $("grClose").onclick = () => done(false);
  $("grDelete").onclick = async () => {
    done(false);
    if (!await confirmBox("Delete this report?", `<p>The report for <b>${h(r.game)}</b> will be deleted from this PC. This can't be undone.</p>`, "Delete it", true)) return;
    host("gr.delete", { id: r.id });
  };
}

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
      html += `<li class="row ${a.canClose ? "" : "disabled"}"><input type="checkbox" class="check gm-tick" data-key="${attr(a.key)}" ${a.ticked ? "checked" : ""} ${a.canClose ? "" : "disabled"}>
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
let st = { items: [], pending: {}, newIds: [], reading: false, hidden: 0, slow: false, applying: false };
const ST_TYPE = { __proto__: null, task: "Scheduled task", store: "Store app" };
const canFlip = i => i.canSwitch !== false;
const isNew = i => Array.isArray(st.newIds) && st.newIds.includes(i.id);
const VERDICT_CLASS = { __proto__: null, "Not needed": "good", "Your choice": "choice", "Keep on": "keep", "Not sure": "" };
function renderStartup() {
  const body = $("stBody");
  if (!st.items.length) { body.innerHTML = `<div class="card"><p class="empty">${st.reading ? "Reading the startup list…" : "No startup apps found."}</p></div>`; return; }
  // entries that started with Windows only lately come first, marked New (PitStop never switches them off itself)
  const newFirst = list => [...list.filter(isNew), ...list.filter(i => !isNew(i))];
  const on = newFirst(st.items.filter(i => i.enabled)), off = newFirst(st.items.filter(i => !i.enabled));
  const fresh = st.items.filter(isNew).length;
  const row = i => {
    const want = st.pending[i.id] ?? i.enabled;
    return `<li class="row norow-check ${want ? "" : "offrow"}${isNew(i) ? " st-new" : ""}">
      <div><div class="nm">${h(i.name)} ${isNew(i) ? `<span class="chip new" title="It started with Windows in the last 7 days">New</span> ` : ""}<span class="chip ${VERDICT_CLASS[i.verdict] ?? ""}">${h(i.verdict)}</span>${ST_TYPE[i.type] ? ` <span class="chip">${ST_TYPE[i.type]}</span>` : ""}${i.allUsers && !ST_TYPE[i.type] ? ` <span class="chip">Everyone on this PC · needs admin</span>` : ""}</div>
        <div class="meta">${h(i.what)}. ${h(i.why)}</div>
        ${!canFlip(i) && i.cantWhy ? `<div class="meta st-cant">${h(i.cantWhy)}</div>` : ""}${canFlip(i) && i.cantWhy ? `<div class="meta">${h(i.cantWhy)}</div>` : ""}
        <div class="pathline" title="${h(i.command)}">${h(i.publisher ? i.publisher + " · " : "")}${h(i.command)}</div></div>
      <div class="side-r"><input type="checkbox" class="switch st-sw ${st.pending[i.id] !== undefined ? "changed" : ""}" data-id="${attr(i.id)}" ${want ? "checked" : ""} ${canFlip(i) ? "" : "disabled"} title="${!canFlip(i) ? "PitStop can't change this one" : want ? "Starts with Windows" : "Switched off"}"></div></li>`;
  };
  body.innerHTML = `${fresh ? `<div class="card st-newnote"><p>${fresh === 1 ? "1 app" : `${fresh} apps`} started with Windows in the last week, marked New. PitStop hasn't switched anything off: look at ${fresh === 1 ? "it" : "them"} and decide.</p></div>` : ""}
    <div class="card"><div class="card-h"><h2>Starts with Windows <span class="muted small">(${on.length})</span></h2></div><ul class="rows">${on.map(row).join("")}</ul></div>
    ${off.length ? `<div class="card"><div class="card-h"><h2>Switched off <span class="muted small">(${off.length})</span></h2></div><ul class="rows">${off.map(row).join("")}</ul></div>` : ""}
    ${st.reading ? `<div class="card"><p class="muted">Still reading scheduled tasks and Store apps…</p></div>` : ""}
    ${!st.reading && st.slow ? `<div class="card"><p class="muted">Windows took too long to list scheduled tasks, so some may be missing. Look again later.</p></div>` : ""}
    ${!st.reading && !st.slow && st.missing ? `<div class="card"><p class="muted">PitStop couldn't read all scheduled tasks or Store apps, so some may be missing. Look again later.</p></div>` : ""}
    ${!st.reading && st.hidden > 0 ? `<p class="muted small st-hidden">${st.hidden === 1 ? "1 Windows task also runs" : `${st.hidden} Windows tasks also run`} at sign-in or start-up. ${st.hidden === 1 ? "It's" : "They're"} part of Windows, so ${st.hidden === 1 ? "it's" : "they're"} not listed. Windows doesn't show PitStop tasks that only an admin may see, so a few could be missing here.</p>` : ""}
    <div class="bar-actions"><span class="what" id="stWhat"></span><button class="btn ghost" id="stReset">Clear</button><button class="btn" id="stApply"></button></div>`;
  body.querySelectorAll(".st-sw").forEach(sw => sw.onchange = () => {
    const item = st.items.find(i => i.id === sw.dataset.id);
    if (!item || !canFlip(item)) { sw.checked = item?.enabled ?? false; return; }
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
    const admin = [...offs, ...ons].some(id => { const i = st.items.find(x => x.id === id); return i?.allUsers && !ST_TYPE[i.type]; });
    const careful = offs.map(id => st.items.find(i => i.id === id)).filter(i => i && typeof i.careful === "string" && i.careful);
    if (!await confirmBox("Change startup apps?", `${offs.length ? `<p>Stop these starting with Windows:</p>${listHtml(offs.map(name))}` : ""}
      ${careful.length ? `<div class="st-careful">${careful.map(i => `<p><b>${h(i.name)}:</b> ${h(i.careful)}</p>`).join("")}</div>` : ""}
      ${ons.length ? `<p>Start these with Windows again:</p>${listHtml(ons.map(name))}` : ""}
      <p>Nothing is uninstalled or deleted. It's the same switch Task Manager uses, and you can undo it in History.</p>
      ${admin ? "<p><b>Windows will ask for admin rights</b> for apps that start for everyone on this PC.</p>" : ""}`, "Apply")) return;
    busy(body, "Changing startup apps…");
    st.queue = []; if (offs.length) st.queue.push({ ids: offs, on: false }); if (ons.length) st.queue.push({ ids: ons, on: true });
    st.problems = []; st.pending = {}; st.applying = true;
    host("st.set", st.queue.shift());
  };
}

// ================= CLEANUP =================
// One page, three parts: your own files (Recycle Bin, undoable) · Windows leftovers (permanent, admin) · apps.
let cl = { items: [], picked: new Set(), folders: [], days: 90, expanded: {}, scanned: false, scanning: false, pct: 0, step: "",
  tab: "files", showOptions: false, sys: null, sysPicked: new Set(), sysBusy: false, apps: null, allShown: 15 };
const CAT_ORDER = ["Old temporary files", "Leftover installers", "Old downloads", "Big old files", "Duplicate files"];
const CAT_NOTE = {
  "Old temporary files": "Files apps left behind in your temp folder and haven't touched for a week or more. Files that are still in use are skipped.",
  "Leftover installers": "Setup files in your Downloads folder. The apps they installed keep working without them.",
  "Old downloads": "Files you downloaded a while ago. PitStop can't tell if you still use them, so check before ticking.",
  "Big old files": "Files of 500 MB or more on any drive that haven't changed for 6 months or more. PitStop can't tell when you last opened them, so check first.",
  "Duplicate files": "Exact copies of another file (same contents), on any drive. The oldest copy is always kept and isn't listed.",
};
const sum = list => list.reduce((s, i) => s + (typeof i.bytes === "number" ? i.bytes : typeof i.size === "number" ? i.size : 0), 0);

function openCleanup() {
  $("clBody").innerHTML = `<div class="card summary"><div><div class="sum-big" id="clSum"></div><div class="sum-sub" id="clSumSub"></div></div>
      <button class="btn ghost small" id="clLookAgain">Look again</button></div>
    <div class="segtabs" id="clTabs">
      <button data-t="files">Your files<span id="tFiles"></span></button>
      <button data-t="windows">Windows leftovers<span id="tWin"></span></button>
      <button data-t="apps">Apps<span id="tApps"></span></button></div>
    <div id="clPane"></div>`;
  $("clTabs").querySelectorAll("button").forEach(b => b.onclick = () => { cl.tab = b.dataset.t; renderCleanupAll(); });
  $("clLookAgain").onclick = () => { startScan(); cl.sys = null; host("sy.load"); cl.apps = null; host("ap.load"); };
  startScan(); host("sy.load"); host("ap.load");
}
function startScan() { cl.scanning = true; cl.pct = 0; cl.step = "Starting…"; renderCleanupAll(); host("cl.scan", { days: cl.days }); }

function renderSummary() {
  const files = sum(cl.items), sysKnown = (cl.sys ?? []).filter(i => i.present && i.bytes > 0);
  const sys = sum(sysKnown), partial = (cl.sys ?? []).some(i => i.partial && i.bytes > 0);
  const busyNow = cl.scanning || !cl.sys;
  $("clSum").innerHTML = busyNow && !files && !sys ? `<span class="spin"></span>Looking for space you could free up…`
    : `You could free up ${partial ? "at least " : "about "}<b>${fmtBytes(files + sys)}</b>${busyNow ? ` <span class="muted small">(still looking…)</span>` : ""}`;
  $("clSumSub").innerHTML = `<span class="dotk ok"></span>${fmtBytes(files)} in your files: to the Recycle Bin, can be put back
    &nbsp;·&nbsp; <span class="dotk hot"></span>${partial ? "at least " : ""}${fmtBytes(sys)} of Windows leftovers: removed for good`;
  const tw = n => n ? `<em>${n}</em>` : "";
  $("tFiles").innerHTML = cl.scanning ? `<em>…</em>` : tw(cl.items.length ? fmtBytes(files) : "");
  $("tWin").innerHTML = cl.sys ? tw(sys ? fmtBytes(sys) : "") : `<em>…</em>`;
  $("tApps").innerHTML = cl.apps ? tw(cl.apps.twice.filter(g => !g.keepAll).length ? `${cl.apps.twice.filter(g => !g.keepAll).length} twice` : "") : `<em>…</em>`;
  $("clTabs").querySelectorAll("button").forEach(b => b.classList.toggle("on", b.dataset.t === cl.tab));
}
function renderCleanupAll() {
  if (!$("clPane")) return;
  renderSummary();
  if (cl.tab === "files") renderFiles(); else if (cl.tab === "windows") renderWindows(); else renderApps();
}

// ---- your files ----
function scanRing() {
  $("clPane").innerHTML = `<div class="card"><div class="scanring"><div class="aring"><svg viewBox="0 0 120 120"><circle class="t" cx="60" cy="60" r="52"/><circle class="v" id="clRing" cx="60" cy="60" r="52" pathLength="100"/></svg><div class="apct" id="clPct">0%</div></div><div class="atitle">Looking through your drives</div><div class="astep" id="clStep"></div>
    <p class="muted small" style="margin-top:10px">Looking only. Windows, program and game folders, mods and code projects are always skipped.</p></div></div>`;
  updateRing();
}
function updateRing() { if (!$("clRing")) return; $("clRing").style.strokeDashoffset = 100 - cl.pct; $("clPct").textContent = Math.round(cl.pct) + "%"; $("clStep").textContent = plain(cl.step); }

function optionsHtml() {
  const ages = [30, 60, 90, 180, 365];
  return `<div class="card"><div class="card-h"><h2>Options</h2><button class="btn small" id="clScan">Look again with these</button></div>
    <div class="setrow" style="padding-bottom:6px"><div>Count downloads as "old" after</div><select id="clDays">${ages.map(d => `<option value="${d}" ${d === cl.days ? "selected" : ""}>${d < 365 ? d + " days" : "1 year"}</option>`).join("")}</select></div>
    <div style="margin-top:10px">Extra folders to check for smaller duplicates (1 MB+). Every drive is already checked for big ones (10 MB+):</div>
    <div class="folders" id="clFolders">${cl.folders.map(f => `<span title="${h(f)}">${h(f)}<button data-f="${attr(f)}" title="Remove">×</button></span>`).join("") || `<span class="muted">Downloads and Desktop</span>`}
      <button class="btn ghost small" id="clAdd">Add folder…</button></div></div>`;
}
function wireOptions() {
  if (!$("clScan")) return;
  $("clScan").onclick = () => { cl.days = +$("clDays").value; startScan(); };
  $("clAdd").onclick = () => host("cl.addFolder");
  $("clFolders").querySelectorAll("button[data-f]").forEach(b => b.onclick = () => host("cl.removeFolder", { folder: b.dataset.f }));
}

function renderFiles() {
  const body = $("clPane");
  if (cl.scanning) { if (!$("clRing")) scanRing(); else updateRing(); return; }
  const cats = CAT_ORDER.map(c => ({ c, items: cl.items.filter(i => i.category === c).sort((a, b) => b.size - a.size) })).filter(x => x.items.length);
  let html = `<div class="card slim"><div class="card-h"><p class="muted small">Nothing is ticked for you. Ticked files go to the <b>Recycle Bin</b>: space comes back when you empty it, and until then you can put them back from History.</p>
    <button class="linkish" id="clOpt">${cl.showOptions ? "Hide options" : "Options"}</button></div></div>`;
  if (cl.showOptions) html += optionsHtml();
  if (!cats.length) html += `<div class="card"><p class="empty">Nothing to clean up in your files. Nice and tidy.</p></div>`;
  const shown = {};
  for (const { c, items } of cats) {
    // "Tick all" only ever means the rows on screen: the owner never ticks a file they haven't been shown
    const rows = cl.expanded[c] ? items : items.slice(0, 8), hidden = items.length - rows.length;
    const ticked = items.filter(i => cl.picked.has(i.path)).length, all = rows.every(i => cl.picked.has(i.path));
    shown[c] = rows;
    const what = hidden ? `the ${rows.length} shown` : rows.length === 1 ? "this one" : `all ${rows.length}`;
    html += `<div class="card cat"><div class="card-h"><h2>${h(c)} <span class="muted small">${plural(items.length, "file")}</span></h2><span class="size">${fmtBytes(sum(items))}</span></div>
      <p class="muted small" style="margin-top:4px">${h(CAT_NOTE[c])}</p>
      <label class="inline tickall"><input type="checkbox" class="check cl-all" data-c="${attr(c)}" ${all ? "checked" : ""}><span>${all ? "Untick" : "Tick"} ${what}</span>${ticked ? `<b>${ticked} of ${items.length} ticked</b>` : ""}</label>
      <ul class="rows">${rows.map(i => `<li class="row"><input type="checkbox" class="check cl-one" data-p="${attr(i.path)}" aria-label="${h(i.path)}" ${cl.picked.has(i.path) ? "checked" : ""}>
        <div><div class="nm">${h(i.path.split("\\").pop())}</div><div class="meta">${h(i.detail)}</div>${i.cloudNote ? `<div class="warnline">${h(i.cloudNote)}</div>` : ""}
          <div class="pathline withbtn" title="${h(i.path)}"><span>${h(i.path)}</span><button class="linkish cl-show" data-p="${attr(i.path)}">Show in folder</button></div></div>
        <div class="side-r">${fmtBytes(i.size)}</div></li>`).join("")}</ul>
      ${hidden ? `<button class="linkish more cl-more" data-c="${attr(c)}">Show all ${items.length}</button>` : ""}</div>`;
  }
  const pickedItems = cl.items.filter(i => cl.picked.has(i.path));
  html += `<div class="bar-actions"><span class="what">${pickedItems.length ? `<b>${plural(pickedItems.length, "file")} ticked · ${fmtBytes(sum(pickedItems))}</b>` : "Tick the files you want to move to the Recycle Bin."}</span>
    <button class="btn" id="clGo" ${pickedItems.length ? "" : "disabled"}>Move to Recycle Bin</button></div>`;
  body.innerHTML = html;
  wireOptions();
  $("clOpt").onclick = () => { cl.showOptions = !cl.showOptions; renderFiles(); };
  body.querySelectorAll(".cl-one").forEach(c => c.onchange = () => { c.checked ? cl.picked.add(c.dataset.p) : cl.picked.delete(c.dataset.p); renderCleanupAll(); });
  body.querySelectorAll(".cl-all").forEach(c => c.onchange = () => { shown[c.dataset.c].forEach(i => c.checked ? cl.picked.add(i.path) : cl.picked.delete(i.path)); renderCleanupAll(); });
  body.querySelectorAll(".cl-more").forEach(b => b.onclick = () => { cl.expanded[b.dataset.c] = true; renderFiles(); });
  body.querySelectorAll(".cl-show").forEach(b => b.onclick = () => host("cl.show", { path: b.dataset.p }));
  $("clGo").onclick = async () => {
    const cloud = pickedItems.filter(i => i.cloudNote).length;
    const byCat = CAT_ORDER.map(c => [c, pickedItems.filter(i => i.category === c)]).filter(([, l]) => l.length);
    const fileName = p => p.split(/[\\/]/).pop();
    if (!await confirmBox(`Move ${plural(pickedItems.length, "file")} to the Recycle Bin?`,
      `<ul>${byCat.map(([c, l]) => `<li>${h(c)}: ${plural(l.length, "file")}, ${fmtBytes(sum(l))}</li>`).join("")}</ul>
       <p>The files:</p>${listHtml(pickedItems.map(i => fileName(i.path)), 15)}
       ${cloud ? `<p><b>${plural(cloud, "file")} ${cloud === 1 ? "is" : "are"} in a cloud folder</b>: recycling ${cloud === 1 ? "it" : "them"} also removes ${cloud === 1 ? "it" : "them"} from your cloud and other devices.</p>` : ""}
       <p>Nothing is deleted for good. You can put them back from History, or from the Recycle Bin, until you empty it.</p>`, "Move to Recycle Bin")) return;
    busy(body, "Moving files to the Recycle Bin…");
    host("cl.recycle", { paths: pickedItems.map(i => i.path) });
  };
}

// ---- Windows leftovers (permanent) ----
function renderWindows() {
  const body = $("clPane");
  if (cl.sysBusy) { busy(body, "Windows' own cleaner is working. This can take several minutes (removing an old Windows can take 10 or more), and its own small window shows progress. You can keep using your PC."); return; }
  if (!cl.sys) { busy(body, "Measuring Windows leftovers…"); return; }
  const present = cl.sys.filter(i => i.present && i.bytes !== 0), none = cl.sys.filter(i => !i.present || i.bytes === 0);
  let html = `<div class="card danger-note"><p><b>These can't go to the Recycle Bin.</b> Windows' own cleaner (the same one as Disk Cleanup) removes the ones you tick, <b>for good</b>. They can't be put back, and Windows will ask for admin rights. Nothing is ticked for you.</p></div>
    <div class="card"><ul class="rows">${present.map(i => `<li class="row"><input type="checkbox" class="check sy-one" data-id="${attr(i.id)}" ${cl.sysPicked.has(i.id) ? "checked" : ""}>
      <div><div class="nm">${h(i.name)} <span class="chip hot">Can't be undone</span></div><div class="meta">${h(i.what)}</div>${i.warning ? `<div class="warnline">${h(i.warning)}</div>` : ""}</div>
      <div class="side-r">${h(i.size)}</div></li>`).join("") || `<li class="row norow-check"><p class="empty">No Windows leftovers to remove.</p></li>`}</ul>
    ${none.length ? `<p class="muted small" style="margin-top:8px">Nothing to remove: ${h(none.map(i => i.name).join(", "))}.</p>` : ""}
    <p class="muted small" style="margin-top:6px">"At least" means Windows keeps part of it locked, so PitStop can only measure what it's allowed to see.</p></div>`;
  const picked = present.filter(i => cl.sysPicked.has(i.id));   // only what's on screen: one ticked earlier can be gone after a new look
  html += `<div class="bar-actions"><span class="what">${picked.length ? `<b>${plural(picked.length, "item")} ticked</b>` : "Tick what Windows' cleaner should remove."}</span>
    <button class="btn danger" id="syGo" ${picked.length ? "" : "disabled"}>Remove for good…</button></div>`;
  body.innerHTML = html;
  body.querySelectorAll(".sy-one").forEach(c => c.onchange = () => { c.checked ? cl.sysPicked.add(c.dataset.id) : cl.sysPicked.delete(c.dataset.id); renderWindows(); });
  $("syGo").onclick = async () => {
    const warns = picked.filter(i => i.warning);
    if (!await confirmBox("Remove these for good?", `<ul>${picked.map(i => `<li>${h(i.name)} (${h(i.size)})</li>`).join("")}</ul>
      ${warns.length ? `<p class="warnline"><b>Please read:</b></p><ul>${warns.map(i => `<li class="warnline">${h(i.warning)}</li>`).join("")}</ul>` : ""}
      <p><b class="hotword">This can't be undone.</b> Not even PitStop's History can put these back. Windows will ask for admin rights next, then its own cleaner does the work.</p>`, "Remove for good", true)) return;
    cl.sysBusy = true; renderWindows();
    host("sy.clean", { ids: picked.map(i => i.id) });
  };
}

// ---- apps ----
function appRow(a, removable) {
  return `<li class="row norow-check"><div><div class="nm">${h(a.name)}${a.sideBySide ? ` <span class="chip keep">Needed by other apps</span>` : ""}</div>
    <div class="meta">${[a.publisher, a.version ? "version " + a.version : "", a.installed ? "installed " + a.installed : "install date unknown"].filter(Boolean).map(x => `<bdi>${h(x)}</bdi>`).join(" · ")}</div></div>
    <div class="side-r"><span class="muted small">${h(a.size ?? "size unknown")}</span>${removable && !a.sideBySide ? ` <button class="btn ghost small danger-ghost ap-rm" data-id="${attr(a.id)}">Uninstall</button>` : ""}</div></li>`;
}
function renderApps() {
  const body = $("clPane");
  if (!cl.apps) { busy(body, "Reading your installed apps…"); return; }
  const twice = cl.apps.twice.filter(g => !g.keepAll), keep = cl.apps.twice.filter(g => g.keepAll);
  let html = `<div class="card"><div class="card-h"><h2>Installed more than once</h2></div>
    ${twice.length ? twice.map(g => `<div class="group-h">${h(g.name)}</div><p class="muted small">${h(g.note)}</p><ul class="rows">${g.apps.map(a => appRow(a, true)).join("")}</ul>`).join("")
      : `<p class="empty">No apps look installed twice.</p>`}
    ${keep.length ? `<details class="keepers"><summary>${plural(keep.length, "group")} that look doubled but should stay</summary>${keep.map(g => `<div class="group-h">${h(g.name)}</div><p class="muted small">${h(g.note)}</p><ul class="rows">${g.apps.map(a => appRow(a, false)).join("")}</ul>`).join("")}</details>` : ""}
  </div>
  <div class="card"><div class="card-h"><h2>All installed apps <span class="muted small">(${cl.apps.all.length}, biggest first)</span></h2></div>
    <p class="muted small">Sizes come from Windows; some apps don't tell Windows their size. <b>Uninstall</b> removes the app by itself when it can (no clicking through its uninstaller), or opens its own uninstaller when it can't.</p>
    <ul class="rows">${cl.apps.all.slice(0, cl.allShown).map(a => appRow(a, true)).join("")}</ul>
    ${cl.apps.all.length > cl.allShown ? `<button class="linkish more" id="apMore">Show all ${cl.apps.all.length}</button>` : ""}</div>`;
  body.innerHTML = html;
  if ($("apMore")) $("apMore").onclick = () => { cl.allShown = 9999; renderApps(); };
  body.querySelectorAll(".ap-rm").forEach(b => b.onclick = () => uninstallApp(cl.apps.all.find(x => x.id === b.dataset.id)));
}

// ================= ONE-CLICK UNINSTALL (used by Storage and Cleanup → Apps) =================
let removing = null;
async function uninstallApp(app) {
  if (removing) { toast(`Still busy with ${removing}…`); return; }
  if (app.refusal) { await confirmBox(`PitStop can't uninstall ${app.name}`, `<p>${h(app.refusal)}</p><p>You can still look for it in Windows: Settings, then Apps.</p>`, "OK"); return; }
  const quiet = app.quiet;
  if (!await confirmBox(`Uninstall ${app.name}?`, `<p>${quiet
      ? `PitStop will remove <b>${h(app.name)}</b>${app.version && !app.name.includes(app.version) ? ` (version ${h(app.version)})` : ""} by itself, quietly: no clicking through its uninstaller.`
      : `<b>${h(app.name)}</b> can't be removed quietly, so PitStop will open its own uninstaller (${h(app.how || "its normal uninstaller")}). Follow its steps there.`}</p>
    ${app.admin ? `<p>It was installed for everyone on this PC, so Windows will ask for admin rights first.</p>` : ""}
    <p><b class="hotword">This can't be undone.</b> To get it back you'd install it again. Your saves and settings usually stay, but some apps remove them too.</p>`, quiet ? "Uninstall" : "Open its uninstaller", true)) return;
  removing = app.name;
  showRemoving(app.name, quiet);
  host("ap.remove", { id: app.id });
}
function showRemoving(name, quiet) {
  let bar = $("rmBar");
  if (!bar) { bar = document.createElement("div"); bar.id = "rmBar"; bar.className = "rmbar"; document.body.appendChild(bar); }
  bar.innerHTML = `<span class="spin"></span>${quiet ? `Removing <b>${h(name)}</b>… you can keep using your PC.` : `Opening ${h(name)}'s uninstaller…`}`;
  bar.hidden = false;
}

// ================= STORAGE (look only) =================
const FOLDER_IC = '<svg viewBox="0 0 24 24"><path d="M3 6.5A1.5 1.5 0 0 1 4.5 5H9l2 2h8.5A1.5 1.5 0 0 1 21 8.5v9a1.5 1.5 0 0 1-1.5 1.5h-15A1.5 1.5 0 0 1 3 17.5z"/></svg>';
const FILE_IC = '<svg viewBox="0 0 24 24"><path d="M6 3h8l4 4v14H6z"/><path d="M14 3v4h4"/></svg>';
let sx = { drives: [], path: null, level: null, measuring: false, files: 0, where: "" };
window.PitStopOpenStorage = root => { show("storage"); if (root) sxOpen(root); };
window.PitStopGoto = v => show(v);
function sxStart() { host("sx.open", {}); }
function sxOpen(path, fresh = false) { sx.path = path; sx.measuring = true; sx.files = 0; sx.where = ""; renderStorage(); host("sx.open", { path, fresh }); }
$("sxRefresh").onclick = () => sx.path ? sxOpen(sx.path, true) : sxStart();
function crumbs(path) {
  const parts = path.replace(/\\$/, "").split("\\"), out = [];
  parts.forEach((p, i) => out.push({ name: i === 0 ? p + "\\" : p, path: i === 0 ? p + "\\" : parts.slice(0, i + 1).join("\\") }));
  return out;
}
function renderStorage() {
  const body = $("sxBody");
  let html = `<div class="drives">${window.PitStopDriveHtml(sx.drives, sx.path)}</div>`;
  if (!sx.path) html += `<p class="muted" style="margin-top:16px">Pick a drive to see which folders take up the most space.</p>`;
  else {
    const cr = crumbs(sx.path);
    html += `<div class="crumbs">${cr.map((c, i) => `<button class="${i === cr.length - 1 ? "cur" : ""}" data-p="${attr(c.path)}">${h(c.name)}</button>`).join(`<span class="sep">›</span>`)}</div>`;
    if (sx.measuring) html += `<div class="card"><div class="loading"><span class="spin"></span><div>Measuring ${h(sx.path)}… <b>${num(sx.files).toLocaleString()}</b> files counted so far.
      <div class="muted small">A whole drive can take a minute the first time; after that, going into folders is instant.</div></div></div></div>`;
    else if (sx.level) {
      const L = sx.level, top = Math.max(1, ...L.entries.map(e => e.bytes));
      html += `<div class="card"><div class="sx-head"><div><span class="big">${h(L.size)}</span> <span class="muted">in <bdi>${h(sx.path)}</bdi> · ${num(L.files).toLocaleString()} files</span></div>
        <div>${L.app ? `<button class="btn small danger" id="sxUnHere">Uninstall ${h(L.app.name)}</button> ` : ""}<button class="btn ghost small" id="sxExplorer">Open in File Explorer</button></div></div>
        ${L.partial ? `<p class="muted small" style="margin-top:4px">Some folders are locked by Windows, so their sizes are "at least" what PitStop could read.</p>` : ""}
        <ul class="sxrows">${L.entries.map(e => `<li class="sxrow ${e.folder ? "folder" : ""}" data-p="${attr(e.path)}" ${e.folder ? `title="Look inside ${h(e.name)}"` : ""}>
          <span class="ic">${e.folder ? FOLDER_IC : FILE_IC}</span><span class="nm" title="${h(e.path)}">${h(e.name)}${e.app ? `<div class="appline">App: ${h(e.app.name)}</div>` : ""}</span>
          <div class="sxbar"><i style="width:${(100 * e.bytes / top).toFixed(1)}%"></i></div>
          <span class="sz">${e.partial ? "≥ " : ""}${h(e.size)}</span><span class="pc">${L.bytes ? (100 * e.bytes / L.bytes).toFixed(e.bytes / L.bytes < 0.1 ? 1 : 0) : 0}%</span>
          <span class="acts">${e.app ? `<button class="btn ghost small danger-ghost sx-un" data-p="${attr(e.path)}">Uninstall</button>` : ""}<button class="linkish open sx-show" data-p="${attr(e.path)}">${e.folder ? "Open" : "Show"}</button></span></li>`).join("") || `<li class="empty">This folder is empty.</li>`}</ul>
        ${L.more ? `<p class="muted small">…and ${num(L.more)} smaller items.</p>` : ""}</div>`;
      html += grewHtml(L);
    }
  }
  body.innerHTML = html;
  body.querySelectorAll(".drive").forEach(b => b.onclick = () => sxOpen(b.dataset.root));
  body.querySelectorAll(".crumbs button").forEach(b => b.onclick = () => sxOpen(b.dataset.p));
  body.querySelectorAll(".sxrow.folder").forEach(r => r.onclick = e => { if (!e.target.closest(".sx-show, .sx-un")) sxOpen(r.dataset.p); });
  body.querySelectorAll(".sx-un").forEach(b => b.onclick = () => uninstallApp(sx.level.entries.find(x => x.path === b.dataset.p).app));
  if ($("sxUnHere")) $("sxUnHere").onclick = () => uninstallApp(sx.level.app);
  body.querySelectorAll(".sx-show").forEach(b => b.onclick = () => host("sx.show", { path: b.dataset.p }));
  if ($("sxExplorer")) $("sxExplorer").onclick = () => host("sx.show", { path: sx.path });
  body.querySelectorAll(".sx-forget").forEach(b => b.onclick = forgetSizes);
}

// "What grew?": only after the owner scans a whole drive; it only shows (the Open buttons are the ones above)
const GREW_KIND = { __proto__: null, grew: "grew", new: "new", moved: "moved", cantTell: "cantTell" };
function grewHtml(L) {
  const g = L.grew && typeof L.grew === "object" ? L.grew : null;
  const forget = L.saved ? `<button class="linkish sx-forget">Delete saved folder sizes</button>` : "";
  if (!g) return forget ? `<p class="muted small sx-grew-none">${forget}</p>` : "";
  const since = typeof g.since === "string" ? h(g.since) : "the last scan";
  let inner;
  if (g.state === "first") inner = `<p class="muted">This is the first scan of this drive PitStop has kept. Scan it again another day to see what grew.</p>`;
  else if (g.state === "otherDrive") inner = `<p>Can't tell: this drive letter now belongs to a different drive than at the scan on ${since}. PitStop will compare from this scan on.</p>`;
  else if (g.state === "unsure") inner = `<p>Can't tell: Windows didn't say which drive this is, so PitStop can't be sure it's the same drive as on ${since}.</p>`;
  else if (g.state === "compared") {
    const items = (Array.isArray(g.items) ? g.items : []).filter(i => i && GREW_KIND[i.kind]);
    const t = g.total && typeof g.total === "object" ? g.total : null;
    const totalLine = !t ? `Can't tell how much the whole drive changed, because Windows keeps some folders locked.`
      : t.same ? `The whole drive is about the same size as on ${since}.`
      : `Since ${since}, the folders PitStop measured ${t.up ? "grew" : "shrank"} by <b>${h(t.text)}</b> in all.`;
    const row = i => {
      const what = i.kind === "grew" ? `grew by <b>${h(i.change)}</b> to ${h(i.now)}`
        : i.kind === "new" ? `is <b>${h(i.now)}</b>: new, or under 50 MB at the last scan`
        : i.kind === "moved" ? `looks moved or renamed from <bdi>${h(i.movedFrom)}</bdi> (${h(i.now)}): not growth`
        : `can't tell (some of it couldn't be measured fully); at least ${h(i.now)} now`;
      return `<li class="sxg-row sxg-${i.kind}"><span class="nm" title="${h(i.path)}"><bdi>${h(i.path)}</bdi></span><span class="meta">${what}</span>
        <button class="linkish open sx-show" data-p="${attr(i.path)}">Open</button></li>`;
    };
    inner = `<p class="muted small">Compared with your scan of this drive on ${since}.</p><p>${totalLine}</p>${items.length ? `<ul class="rows sxg">${items.map(row).join("")}</ul>` : `<p class="muted">No folder grew by more than ${h(g.smallText || "100 MB")}.</p>`}
      <p class="muted small">Changes smaller than ${h(g.smallText || "100 MB")} are left out${num(g.small) ? ` (${num(g.small)} folders)` : ""}. Folders deeper than three levels, and folders smaller than 50 MB, aren't kept between scans. A folder moved here from another drive shows as new.</p>`;
  } else return forget ? `<p class="muted small sx-grew-none">${forget}</p>` : "";
  return `<div class="card sx-grew"><div class="card-h"><h2>What grew?</h2>${forget}</div>${inner}</div>`;
}
async function forgetSizes() {
  if (!await confirmBox("Delete saved folder sizes?", "<p>PitStop keeps the sizes of the biggest folders from your last scan of each drive, to show what grew. They stay on this PC. After deleting them, the next scan starts over.</p><p>Nothing else is deleted.</p>", "Delete them", true)) return;
  host("sx.forget");
}

// ================= HISTORY =================
const STATE_CHIP = { __proto__: null, Done: ["Done", "good"], PartlyDone: ["Partly done", "choice"], Failed: ["Didn't work", "hot"], Undone: ["Put back", "keep"], CannotUndo: ["Can't undo", "hot"], InProgress: ["Interrupted", "choice"] };
// A change can carry its own short status (PitStop uses it for uninstalls), shown instead of the normal one.
// Only a really finished removal is green; an uninstaller that was just opened hasn't removed anything yet.
const LABEL_CLASS = { __proto__: null, "removed": "good", "uninstaller opened": "choice", "not finished": "choice" };
function historyChip(c) {
  const [text, cls] = STATE_CHIP[c.state] ?? [c.state, ""], label = plain(c.label).trim();
  return label ? [label, LABEL_CLASS[label.toLowerCase()] ?? cls] : [text, cls];
}
function renderHistory(items) {
  const body = $("hiBody");
  $("hiUndoAll").disabled = !items.some(c => c.canUndo);
  if (lf.id) return;   // the leftovers panel is open; Back loads the list again
  if (!items.length) { body.innerHTML = `<div class="card"><p class="empty">PitStop hasn't changed anything yet.</p></div>`; return; }
  body.innerHTML = `<div class="card hist"><ul class="rows">${items.map(c => {
    const [label, cls] = historyChip(c);
    return `<li class="row"><div><div class="when">${h(c.when)}${c.undoneAt ? ` · put back ${h(c.undoneAt)}` : ""}</div>
      <div class="nm">${h(c.title)} <span class="chip ${cls}">${h(label)}</span></div>
      ${c.lines?.length ? `<div class="lines">${h(c.lines.slice(0, 8).join(", "))}${c.lines.length > 8 ? "…" : ""}</div>` : ""}
      ${c.note ? `<div class="meta">${h(c.note)}</div>` : ""}</div>
      <div class="side-r">${c.canUndo ? `<button class="btn ghost small hi-undo" data-id="${attr(c.id)}">Undo</button>` : ""}${c.leftovers ? `<button class="btn ghost small hi-left" data-id="${attr(c.id)}">Look for leftovers</button>` : ""}</div></li>`;
  }).join("")}</ul></div>`;
  body.querySelectorAll(".hi-left").forEach(b => b.onclick = () => openLeftovers(b.dataset.id));
  body.querySelectorAll(".hi-undo").forEach(b => b.onclick = async () => {
    const c = items.find(x => x.id === b.dataset.id);
    if (!await confirmBox("Undo this change?", `<p><b>${h(c.title)}</b></p>${c.lines?.length ? listHtml(c.lines) : ""}<p>PitStop will put this back the way it was.</p>`, "Undo")) return;
    busy(body, "Putting it back…"); host("hi.undo", { id: c.id });
  });
}
$("hiUndoAll").onclick = async () => {
  if (!await confirmBox("Undo everything?", "<p>PitStop will put back every change it has made that can still be undone, newest first: reopen apps, switch startup apps back, and restore files from the Recycle Bin.</p><p>Removed apps and Windows leftovers can't be put back.</p>", "Undo everything")) return;
  lf = { id: null, scan: null, picked: new Set() };   // the list shows again when it's done, even if this was pressed beside the leftovers
  busy($("hiBody"), "Putting everything back…"); host("hi.undoAll");
};

// ---- what a removed app left behind (PitStop 0.4) ----
// Looking changes nothing. Nothing is ticked for you; PitStop looks again just before moving anything.
let lf = { id: null, scan: null, picked: new Set() };
const LF_KIND = { __proto__: null, "Folder": "Folder", "Shortcut": "Shortcut", "Start menu folder": "Start menu folder", "Startup": "Starts with Windows" };
function openLeftovers(id) {
  lf = { id, scan: null, picked: new Set() };
  busy($("hiBody"), "Looking for what it left behind… This only looks; nothing is moved.");
  host("lf.find", { id });
}
function closeLeftovers() { lf = { id: null, scan: null, picked: new Set() }; busy($("hiBody"), "Loading…"); host("hi.load"); }
function renderLeftovers() {
  const body = $("hiBody"), s = lf.scan;
  if (!s) return;
  const app = plain(s.app) || "this app";
  let html = `<div class="card slim"><div class="card-h"><h2>What ${h(app)} left behind</h2><button class="linkish" id="lfBack">Back to History</button></div>`;
  if (s.refusal) { body.innerHTML = html + `<p style="margin-top:8px">${h(s.refusal)}</p></div>`; $("lfBack").onclick = closeLeftovers; return; }
  html += `<p class="muted small" style="margin-top:4px">Nothing is ticked for you. Ticked folders and shortcuts go to the <b>Recycle Bin</b>, so you can put them back from History. Startup entries are only switched off, so they can be switched back on. Settings the app kept in Windows' registry are left alone.</p></div>`;
  const items = s.items || [];
  if (!items.length) html += `<div class="card"><p class="empty">PitStop found nothing it can tell belonged to ${h(app)}.</p></div>`;
  else html += `<div class="card"><ul class="rows">${items.map(i => {
    const chips = [`<span class="chip keep">${h(LF_KIND[i.kind] ?? i.kind)}</span>`];
    if (!i.sure) chips.push(`<span class="chip choice">Not sure</span>`);
    if (i.mark === "saves" || i.mark === "files") chips.push(`<span class="chip hot">${i.mark === "saves" ? "May hold saves" : "May hold your files"}</span>`);
    if (i.mark === "settings") chips.push(`<span class="chip keep">Settings</span>`);
    const box = i.blocked ? `<span></span>` : `<input type="checkbox" class="check lf-one" data-id="${attr(i.id)}" aria-label="${h(i.name)}" ${lf.picked.has(i.id) ? "checked" : ""}>`;
    return `<li class="row">${box}<div><div class="nm">${h(i.name)} ${chips.join(" ")}</div><div class="meta">${h(i.why)}</div>
      ${i.markNote ? `<div class="warnline">${h(i.markNote)}</div>` : ""}${i.blocked ? `<div class="warnline">${h(i.blocked)}</div>` : ""}
      <div class="pathline" title="${h(i.path)}">${h(i.path)}</div></div><div class="side-r">${i.kind === "Startup" ? "" : h(i.size)}</div></li>`;
  }).join("")}</ul></div>`;
  const alone = s.leftAlone || [];
  if (alone.length) html += `<div class="card"><details><summary class="muted small">${plural(alone.length, "thing")} that looked like ${h(app)}'s, left alone</summary>
    <ul class="rows">${alone.map(a => `<li class="row norow-check"><div><div class="nm">${h(a.name)}</div><div class="meta">${h(a.why)}</div><div class="pathline" title="${h(a.path)}">${h(a.path)}</div></div><div></div></li>`).join("")}</ul></details></div>`;
  const pickedNow = () => items.filter(i => lf.picked.has(i.id) && !i.blocked);
  const barText = n => n ? `<b>${plural(n, "thing")} ticked</b>` : "Tick what you want to clean up.";
  html += `<div class="bar-actions"><span class="what" id="lfCount" aria-live="polite">${barText(pickedNow().length)}</span>
    <button class="btn" id="lfGo" ${pickedNow().length ? "" : "disabled"}>Clean up ticked…</button></div>`;
  body.innerHTML = html;
  $("lfBack").onclick = closeLeftovers;
  // a tick only changes the count and the button, so keyboard and screen reader users keep their place
  body.querySelectorAll(".lf-one").forEach(c => c.onchange = () => {
    c.checked ? lf.picked.add(c.dataset.id) : lf.picked.delete(c.dataset.id);
    const n = pickedNow().length;
    $("lfCount").innerHTML = barText(n); $("lfGo").disabled = !n;
  });
  $("lfGo").onclick = async () => {
    const picked = pickedNow();
    if (!picked.length) return;
    const toBin = picked.filter(i => i.kind !== "Startup"), offs = picked.filter(i => i.kind === "Startup");
    const marked = picked.filter(i => i.mark === "saves" || i.mark === "files"), unsure = picked.filter(i => !i.sure);
    const settings = picked.filter(i => i.mark === "settings");
    if (!await confirmBox(`Clean up what ${app} left behind?`,
      `${toBin.length ? `<p>Move to the Recycle Bin:</p>${listHtml(toBin.map(i => `${plain(i.name)} (${plain(i.size)}), at ${plain(i.path)}`))}` : ""}
       ${offs.length ? `<p>Stop these starting with Windows (switched off, not deleted):</p>${listHtml(offs.map(i => i.name))}` : ""}
       ${marked.length ? `<p><b>${plural(marked.length, "folder")} may hold game saves or your own files:</b> ${h(marked.map(i => i.name).join(", "))}. Check ${marked.length === 1 ? "it" : "them"} first if you're not sure.</p>` : ""}
       ${settings.length ? `<p>${h(settings.map(i => i.name).join(", "))} ${settings.length === 1 ? "holds" : "hold"} the app's settings. If you install it again, it starts fresh.</p>` : ""}
       ${unsure.length ? `<p><b>PitStop isn't sure about ${h(unsure.map(i => i.name).join(", "))}.</b> ${unsure.length === 1 ? "It" : "They"} may belong to something else.</p>` : ""}
       <p>PitStop looks again just before it moves anything. You can put it all back from History, or from the Recycle Bin until you empty it.</p>`, "Clean up")) return;
    busy(body, "Cleaning up…");
    host("lf.clean", { id: lf.id, ids: picked.map(i => i.id) });
  };
}

// ================= SETTINGS =================
let saveTimer, seSaving = 0; // saves still waiting for their reply
// PitStop answers every save with the settings as saved. Redrawing then would drop a slider the owner is still dragging,
// so after a save only the "Start with Windows" switch is brought up to date (it shows what Windows really has).
function settingsSaved(s) {
  const sw = $("seStart");
  if (!sw) { renderSettings(s); return; }
  if (document.activeElement !== sw) sw.checked = !!s.startWithWindows;
}
// Only a strictly checked version number (like 0.7.0) is ever shown; anything else means "no newer version".
const verOk = v => typeof v === "string" && /^[0-9]{1,6}\.[0-9]{1,6}\.[0-9]{1,6}$/.test(v);
const verNewer = s => s.versionCheckOn === true && verOk(s.newestVersion) ? s.newestVersion : null;
// "Check now": PitStop asks GitHub once, only when the button is pressed. The answer is kept until Settings is drawn again.
let ver = { asking: false, kind: "", newest: null }, verSettings = {};
function renderVersion() {
  const s = verSettings, newer = ver.kind === "newer" ? ver.newest : ver.kind === "newest" ? null : verNewer(s);
  const said = ver.asking ? "Asking GitHub…" : ver.kind === "newest" ? "You have the newest version."
    : ver.kind === "unknown" ? "GitHub didn't give an answer. Check your internet, or try again later." : "";
  const text = newer ? `You have ${h(verOk(s.version) ? s.version : "an older version")}. The releases page on GitHub has the new installer and what changed. Run it over this version; your settings and undo history stay. PitStop never downloads or installs anything by itself.`
    : "See if a newer PitStop is out. GitHub sees your internet address, like any website does. Nothing about your PC is sent.";
  $("seVer").innerHTML = `<div><b>${newer ? `PitStop ${h(newer)} is out` : "Updates"}</b><div class="meta">${text}</div><div class="meta" role="status" id="seVerSaid">${said}</div></div>
    <div class="se-verbtns">${newer ? `<button class="btn" id="seReleases">Open the releases page</button>` : ""}<button class="btn ghost" id="seCheckNow" ${ver.asking ? "disabled" : ""}>Check now</button></div>`;
  if ($("seReleases")) $("seReleases").onclick = () => host("ver.open");   // PitStop opens its own fixed address; the page sends none
  $("seCheckNow").onclick = () => { ver = { asking: true, kind: "", newest: null }; renderVersion(); host("ver.check"); };
}
function versionAnswer(m) {
  const newer = m.kind === "newer" && verOk(m.newest);
  ver = { asking: false, kind: newer ? "newer" : m.kind === "newest" ? "newest" : "unknown", newest: newer ? m.newest : null };
  if ($("seVer")) renderVersion();
}
function renderSettings(s) {
  $("seBody").innerHTML = `<div class="card">
    <div class="setrow"><div><b>Warn me when an app hogs the PC</b><div class="meta">PitStop sits by the clock and pops up a note if one app uses too much for too long.</div></div><input type="checkbox" class="switch" id="seWarn" ${s.warningsOn ? "checked" : ""}></div>
    <div class="setrow"><div>CPU limit<div class="meta">Warn when one app uses more than this share of your whole CPU.</div></div><div><input type="range" id="seCpu" min="20" max="100" step="5" value="${num(s.cpuLimit)}"><output id="oCpu"></output></div></div>
    <div class="setrow"><div>Memory limit<div class="meta">Warn when one app uses more than this share of your memory.</div></div><div><input type="range" id="seMem" min="10" max="90" step="5" value="${num(s.memoryLimit)}"><output id="oMem"></output></div></div>
    <div class="setrow"><div>For how long<div class="meta">Short spikes are normal; this is how long it has to last.</div></div><div><input type="range" id="seMin" min="1" max="15" step="1" value="${num(s.minutes)}"><output id="oMin"></output></div></div>
  </div>
  <div class="card">
    <div class="setrow"><div><b>Weekly cleanup check</b><div class="meta">Once a week, when your PC is idle and no game is full-screen, PitStop looks for files to clean and tells you if 2 GB or more could be freed. It never removes anything by itself.${s.lastWeeklyCheck ? ` Last check: ${h(s.lastWeeklyCheck)}.` : ""}</div></div><input type="checkbox" class="switch" id="seWeekly" ${s.weeklyCheckOn ? "checked" : ""}></div>
    <div class="setrow"><div><b>After-game report</b><div class="meta">When a game you played for 10 minutes or more closes, PitStop notes by the clock what probably held it back, like the processor or the graphics card. Never while you play, and never more than once per game. Reports stay on this PC.</div></div><input type="checkbox" class="switch" id="seGame" ${s.afterGameOn !== false ? "checked" : ""}></div>
    <div class="setrow"><div><b>Back to normal by itself</b><div class="meta">About 2 minutes after your last game closes, PitStop reopens the apps Game mode closed, the same as pressing Back to normal. It does nothing if Game mode wasn't on, and only notices games in a Steam library or a Games folder.</div></div><input type="checkbox" class="switch" id="seBack" ${s.backAfterGameOn === true ? "checked" : ""}></div>
    <div class="setrow"><div><b>New at startup note</b><div class="meta">When a program adds itself to the apps that start with Windows, PitStop tells you once by the clock. It never switches anything off by itself. The list it compares with stays on this PC.</div></div><input type="checkbox" class="switch" id="seNewStartup" ${s.newStartupOn !== false ? "checked" : ""}></div>
    <div class="setrow"><div><b>New version note</b><div class="meta">PitStop asks GitHub for the newest version number. GitHub sees your internet address, like any website does. Nothing about your PC is sent. It asks once a day at most, and only tells you about a newer version once. It never downloads or installs anything.</div></div><input type="checkbox" class="switch" id="seVersion" ${s.versionCheckOn === true ? "checked" : ""}></div>
    <div class="setrow"><div><b>Start PitStop with Windows</b><div class="meta">Starts quietly by the clock (about 25 MB of memory) so warnings work from the moment you sign in.</div></div><input type="checkbox" class="switch" id="seStart" ${s.startWithWindows ? "checked" : ""}></div>
  </div>
  <div class="card">
    <div class="setrow"><div><b>About PitStop</b> ${h(s.version || "")}<div class="meta">PitStop sends nothing online, except the question for the newest version number, when you press Check now or switch on the new version note. It never runs virus scans. Your settings and undo history are kept in <span class="pathline" style="display:inline;white-space:normal">${h(s.dataFolder)}</span>.</div></div><div></div></div>
    <div class="setrow" id="seVer"></div>
    <div class="setrow"><div><b>Saved folder sizes</b><div class="meta">For "What grew?" in Storage, PitStop keeps the sizes of the biggest folders from your last scan of each drive. They hold folder names, stay on this PC, and are never put in a test report.</div></div><button class="btn ghost" id="seForgetSizes" ${s.storageSaved === true ? "" : "disabled"}>${s.storageSaved === true ? "Delete them" : "Nothing saved"}</button></div>
    <div class="setrow"><div><b>Test report</b><div class="meta">If something isn't right, this makes a short text about it, with your name and personal folders taken out. You see it first, and nothing is sent.</div></div><button class="btn ghost" id="seReport">Copy test report</button></div>
  </div>`;
  const out = () => { $("oCpu").textContent = $("seCpu").value + "%"; $("oMem").textContent = $("seMem").value + "%"; $("oMin").textContent = plural(+$("seMin").value, "min"); };
  out();
  const save = (now = false) => {
    clearTimeout(saveTimer);
    saveTimer = setTimeout(() => (seSaving++, host("se.save", { warningsOn: $("seWarn").checked, cpuLimit: +$("seCpu").value, memoryLimit: +$("seMem").value, minutes: +$("seMin").value, startWithWindows: $("seStart").checked, weeklyCheckOn: $("seWeekly").checked, afterGameOn: $("seGame").checked, backAfterGameOn: $("seBack").checked, newStartupOn: $("seNewStartup").checked, versionCheckOn: $("seVersion").checked })), now ? 0 : 400);
  };
  ["seCpu", "seMem", "seMin"].forEach(id => $(id).oninput = () => { out(); save(); });
  $("seWarn").onchange = () => save(true);
  $("seStart").onchange = () => save(true);
  $("seWeekly").onchange = () => save(true);
  $("seGame").onchange = () => save(true);
  $("seBack").onchange = () => save(true);
  $("seNewStartup").onchange = () => save(true);
  $("seVersion").onchange = () => save(true);
  verSettings = s; ver = { asking: ver.asking, kind: "", newest: null };
  renderVersion();
  $("seReport").onclick = () => { reportWait(true); host("rp.load"); };
  $("seForgetSizes").onclick = forgetSizes;
}

// ---- test report: shown first, copied only when asked. PitStop copies the text it made itself; the page never sends it back. ----
let reportAsked = false;
function reportWait(on) { reportAsked = on; const b = $("seReport"); if (b) { b.disabled = on; b.textContent = on ? "Making it…" : "Copy test report"; } }
function showReport(text) {
  const wanted = reportAsked && !boxOpen && $("v-settings").classList.contains("on");   // not over another box or another screen
  reportWait(false);
  if (!wanted) return;
  $("rpText").value = plain(text, true); $("rpSaid").textContent = ""; $("rpCopy").disabled = false;
  const done = openBox("report", "rpText", () => { $("rpCopy").onclick = $("rpClose").onclick = null; });
  $("rpText").setSelectionRange(0, 0); $("rpText").scrollTop = 0;
  $("rpCopy").onclick = () => { $("rpSaid").textContent = ""; host("rp.copy"); };
  $("rpClose").onclick = () => done(false);
}
function reportCopied(ok) { $("rpSaid").textContent = ok ? "Copied. Paste it where you want it." : "That didn't work. Select the text and press Ctrl+C."; }

// ================= CHECKUP (looks only; runs when the screen is opened or Check again is pressed) =================
let ck = { items: null, when: "", running: false };
const CK_LABEL = { good: "Good", look: "Worth a look", unknown: "Can't tell" };
const CK_CHIP = { good: "good", look: "choice", unknown: "keep" };
const CK_ORDER = { look: 0, unknown: 1, good: 2 };
const CK_SCREENS = { storage: "Open Storage", cleanup: "Open Cleanup" };
$("ckAgain").onclick = () => ckRun();
function ckRun() {
  if (ck.running) return;
  ck.running = true; $("ckAgain").disabled = true;
  busy($("ckBody"), "Looking at your PC…");
  host("ck.run");
}
function renderCheckup() {
  const body = $("ckBody");
  ck.running = false; $("ckAgain").disabled = false;
  const items = (ck.items || []).map(i => ({ ...i, verdict: CK_LABEL[i.verdict] ? i.verdict : "unknown" }))
    .sort((a, b) => CK_ORDER[a.verdict] - CK_ORDER[b.verdict]);
  if (!items.length) { body.innerHTML = `<div class="card"><p class="empty">PitStop couldn't run the checkup. Press Check again to try once more.</p></div>`; return; }
  const look = items.filter(i => i.verdict === "look").length;
  let html = `<p class="muted small ck-sum">${look ? `${plural(look, "thing")} worth a look.` : "Nothing needs a look."} Checked at ${h(ck.when)}. PitStop changed nothing.</p>`;
  for (const i of items) {
    const details = Array.isArray(i.details) ? i.details : [];
    const screens = (Array.isArray(i.screens) ? i.screens : []).filter(v => Object.hasOwn(CK_SCREENS, v));
    html += `<div class="card ck-card ck-${i.verdict}"><div class="card-h"><h2>${h(i.title)}</h2><span class="chip ${CK_CHIP[i.verdict]}">${CK_LABEL[i.verdict]}</span></div>
      <p>${h(i.found)}</p>
      <p class="muted small">${h(i.why)}</p>
      <p class="ck-what"><b>What you can do:</b> ${h(i.what)}</p>
      ${details.length ? `<details class="ck-more"><summary>Details</summary>${listHtml(details.map(String), 40)}</details>` : ""}
      ${typeof i.settings === "string" || screens.length ? `<div class="ck-actions">${typeof i.settings === "string" ? `<button class="btn ghost ck-open" data-check="${attr(i.id)}">${h(i.settings)}</button>` : ""}${screens.map(v =>
        `<button class="btn ghost ck-goto" data-view="${v}">${CK_SCREENS[v]}</button>`).join("")}</div>` : ""}
    </div>`;
  }
  body.innerHTML = html;
  // PitStop opens the page from its own fixed list: the page only says which check
  body.querySelectorAll(".ck-open").forEach(b => b.onclick = () => host("ck.open", { check: b.dataset.check }));
  body.querySelectorAll(".ck-goto").forEach(b => b.onclick = () => show(b.dataset.view));
}

// ================= messages from PitStop =================
window.PitStopScreens = {
  on(m) {
    switch (m.type) {
      case "ck.list": ck.items = Array.isArray(m.items) ? m.items : []; ck.when = m.when || ""; renderCheckup(); break;
      case "gm.state": gm.apps = m.apps; gm.active = m.active; gm.force = m.force; renderGame(); break;
      case "gm.done": gm.outcomes = m.outcomes; gm.active = m.active; gm.apps = []; renderGame(); if (!m.active) host("gm.load"); break;
      case "gm.stopped": toast(m.note, !m.ok); gm.outcomes = null; gm.active = null; host("gm.load"); break;
      case "st.list":
        st.items = Array.isArray(m.items) ? m.items : []; st.newIds = Array.isArray(m.newIds) ? m.newIds : [];
        st.reading = m.reading === true; st.hidden = typeof m.hidden === "number" ? m.hidden : 0; st.slow = m.slow === true; st.missing = m.missing === true;
        // the full list arriving while switches are flipped keeps what was flipped (only for entries still there and still different)
        if (!st.reading) st.pending = Object.fromEntries(Object.entries(st.pending).filter(([k, v]) => st.items.some(i => i.id === k && canFlip(i) && i.enabled !== v)));
        else st.pending = {};
        if (!st.applying) renderStartup(); break;
      case "st.done":
        st.items = m.items; if (Array.isArray(m.newIds)) st.newIds = m.newIds;
        if (typeof m.hidden === "number") st.hidden = m.hidden; st.slow = m.slow === true; st.missing = m.missing === true; st.problems.push(...m.problems);
        if (st.queue.length) { host("st.set", st.queue.shift()); break; }
        st.applying = false; renderStartup(); toast(st.problems.length ? st.problems.join(" ") : "Done. You can undo this in History.", st.problems.length > 0); break;
      case "cl.progress": cl.pct = m.pct; cl.step = m.text; if (cl.tab === "files") updateRing(); break;
      case "cl.list": cl.items = m.items; cl.folders = m.folders; cl.days = m.days; cl.picked = new Set(); cl.expanded = {}; cl.scanned = true; cl.scanning = false; renderCleanupAll(); break;
      case "cl.folders": cl.folders = m.folders; cl.showOptions = true; renderCleanupAll(); break;
      case "sy.list": cl.sys = m.items; cl.sysPicked = new Set([...cl.sysPicked].filter(id => m.items.some(i => i.id === id && i.present && i.bytes !== 0))); renderCleanupAll(); break;
      case "sy.done": cl.sysBusy = false; cl.sys = m.items; cl.sysPicked = new Set(); toast(m.note, !m.ok); renderCleanupAll(); break;
      case "ap.list": cl.apps = m; renderCleanupAll(); break;
      case "ap.done":
        removing = null; if ($("rmBar")) $("rmBar").hidden = true; toast(m.note, !m.ok);
        if (m.removed) setTimeout(async () => {   // uninstallers tidy up a moment after they finish
          cl.apps = null; host("ap.load"); if (sx.path) { sx.level = null; sxOpen(sx.path, true); } host("ov.drives");
          if (m.leftovers && m.change && !boxOpen && await confirmBox("Look for what it left behind?",
            `<p>${h(m.change.title)}. Uninstallers often leave folders, shortcuts or startup entries behind.</p><p>PitStop can look for them. Looking changes nothing: you pick what goes, and it goes to the Recycle Bin.</p>`, "Look", false)) {
            show("history"); openLeftovers(m.change.id);
          }
        }, 3000);
        // it didn't start: its uninstaller may have changed, so show (and offer) it as it is now
        else if (!m.ok) { host("ap.load"); if (sx.path && !sx.measuring) host("sx.open", { path: sx.path }); }
        break;
      case "ap.gone":   // an uninstaller that was left open has finished
        if (cl.apps) host("ap.load"); host("ov.drives");
        if (m.leftovers) toast("An app's uninstaller finished. In History you can look for what it left behind.");
        break;
      case "lf.list": if (m.id === lf.id) { lf.scan = m.scan; renderLeftovers(); } break;
      case "lf.done": {
        const left = m.skipped.length;
        const did = [m.moved ? `Moved ${plural(m.moved, "thing")} (${m.size}) to the Recycle Bin.` : "", m.startupOff ? "Switched off at startup." : ""].join(" ").trim();
        toast((did || "Nothing was moved.") + (left ? ` ${left} left alone: ${m.skipped[0].why}` : ""), !m.moved && !m.startupOff);
        loaded.startup = false;
        if (m.id === lf.id) { lf.scan = m.scan; lf.picked = new Set(); renderLeftovers(); }
        break;
      }
      case "ov.drives": window.PitStopDrives?.(m.drives); sx.drives = m.drives; break;
      case "goto":
        if (m.view === "game" && typeof m.report === "string") gm.open = m.report;
        if (m.view === "startup") loaded.startup = false;   // the note is about new entries: read the list again
        if (m.view === "settings") loaded.settings = false; // the new version note: show the version it's about
        show(m.view); break;
      case "gr.list": {
        gm.reports = Array.isArray(m.reports) ? m.reports : []; gm.reportsOn = m.on !== false;
        renderReports();
        // from the note by the clock: open that report on the first list after it, only on the Game mode screen with no other box open
        const id = gm.open; gm.open = null;
        if (id && !boxOpen && $("v-game").classList.contains("on")) openGameReport(id);
        break;
      }
      case "sx.drives": sx.drives = m.drives; renderStorage(); break;
      case "sx.forgot":
        toast(m.ok ? "Saved folder sizes deleted." : "PitStop couldn't delete the saved folder sizes. Try again.", !m.ok);
        if (m.ok) { if (sx.level) { sx.level.grew = null; sx.level.saved = false; } renderStorage(); const b = $("seForgetSizes"); if (b) { b.disabled = true; b.textContent = "Nothing saved"; } }
        break;
      case "sx.progress": if (m.path === sx.path && sx.measuring) { sx.files = m.files; const b = $("sxBody").querySelector(".loading b"); if (b) b.textContent = m.files.toLocaleString(); } break;
      case "sx.level": {
        const norm = p => (p || "").toLowerCase().replace(/\\$/, "");
        if (norm(m.requested) !== norm(sx.path) && norm(m.path) !== norm(sx.path)) break;
        sx.path = m.path; sx.level = m; sx.measuring = false; renderStorage(); break;
      }
      case "cl.done": {
        const left = m.skipped.length;
        toast(`Moved ${plural(m.moved, "file")} (${m.size}) to the Recycle Bin.` + (left ? ` ${left} left alone: ${m.skipped[0].why}` : ""), m.moved === 0);
        const gone = new Set(cl.items.map(i => i.path).filter(p => !m.skipped.some(s => s.path === p) && cl.picked.has(p)));
        cl.items = cl.items.filter(i => !gone.has(i.path)); cl.picked = new Set(); renderCleanupAll(); break;
      }
      case "hi.list": renderHistory(m.items); break;
      case "hi.result": toast(m.note, !m.ok); renderHistory(m.items); loaded.startup = false; break;
      case "se.state": if (seSaving > 0) { seSaving--; settingsSaved(m); } else renderSettings(m); break;
      case "ver.answer": versionAnswer(m); break;
      case "rp.show": showReport(m.text); break;
      case "rp.copied": reportCopied(m.ok === true); break;
      case "error": {
        toast(m.text, true);
        // stop the spinner of the request that failed, so the screen doesn't stay stuck
        switch (m.op) {
          case "ck.run": ck.items = []; renderCheckup(); break;
          case "cl.scan": cl.scanning = false; renderCleanupAll(); break;
          case "cl.recycle": renderCleanupAll(); break;
          case "sy.clean": cl.sysBusy = false; renderCleanupAll(); break;
          case "ap.remove": removing = null; if ($("rmBar")) $("rmBar").hidden = true; break;
          case "gm.load": case "gm.start": case "gm.stop": gm.outcomes = null; renderGame(); break;
          case "gr.list": case "gr.delete": gm.reports = gm.reports || []; renderReports(); break;
          case "st.load": case "st.set": st.queue = []; st.pending = {}; st.applying = false; renderStartup(); break;
          case "hi.undo": case "hi.undoAll": host("hi.load"); break;
          case "lf.find": closeLeftovers(); break;
          case "lf.clean": if (lf.id) openLeftovers(lf.id); break;
          case "sx.open": sx.measuring = false; renderStorage(); break;
          case "rp.load": reportWait(false); break;
          case "ver.check": versionAnswer({ kind: "unknown" }); break;
          case "rp.copy": reportCopied(false); break;
          case "se.save": seSaving = 0; host("se.load"); break;
        }
        break;
      }
    }
  },
};
