// PitStop page: the live view. It only shows what the C# side measured; changes are asked for by screens.js, after a confirm box.
"use strict";

const ICONS = {
  cpu: '<svg viewBox="0 0 24 24"><rect x="6" y="6" width="12" height="12" rx="2"/><path d="M9 3v3M15 3v3M9 18v3M15 18v3M3 9h3M3 15h3M18 9h3M18 15h3"/></svg>',
  memory: '<svg viewBox="0 0 24 24"><rect x="3" y="7" width="18" height="10" rx="1.5"/><path d="M7 17v3M12 17v3M17 17v3M7 10.5v3M11 10.5v3M15 10.5v3"/></svg>',
  disk: '<svg viewBox="0 0 24 24"><rect x="3" y="5" width="18" height="14" rx="2"/><circle cx="15" cy="12" r="3"/><path d="M6.5 8.5h.01M6.5 15.5h.01"/></svg>',
  gpu: '<svg viewBox="0 0 24 24"><path d="M3 7h16a2 2 0 0 1 2 2v6a2 2 0 0 1-2 2H3z"/><circle cx="11" cy="12" r="2.5"/><path d="M6 17v3M3 4v16"/></svg>',
};
const QUIET = /^Nothing |can't read/;

// ---- names are always plain text ----
// File, app and folder names come from outside PitStop, so a name can hold anything: page code, quotes, or hidden characters
// that make "photo[flip]gpj.exe" look like "photoexe.jpg". Everything shown goes through these (screens.js uses them too):
//   h(text)    for text and tooltips: hidden characters are made harmless, page code becomes ordinary letters
//   attr(text) for data-... values PitStop sends back: the exact name, only made safe to sit inside quotes
//   plain(text) for textContent, which needs no page-code escaping
// Left alone: accents, emoji, and the joiners that Persian, Hindi and similar scripts need after a letter.
const JOINS_BEFORE = String.raw`(?<=(?![\p{Script=Latin}\p{Script=Greek}\p{Script=Cyrillic}\p{Script=Han}\p{Script=Hiragana}\p{Script=Katakana}\p{Script=Hangul}])[\p{L}\p{M}\p{Extended_Pictographic}\p{Emoji_Modifier}])`;
const HIDDEN = new RegExp(String.raw`(?!${JOINS_BEFORE})[\u200C\u200D]`            // joiners where they mean nothing
  + String.raw`|[\u202A-\u202E\u2066-\u2069]`                                      // direction changers
  + String.raw`|[\0-\x08\x0B\x0C\x0E-\x1F\x7F-\x9F\p{Cs}]`                        // control characters, broken halves
  + String.raw`|[\xAD\u034F\u115F\u1160\u17B4\u17B5\u180E\u200B\u2060-\u2065\u206A-\u206F\u3164\uFEFF\uFFA0\uFFF0-\uFFFB\u{E0000}-\u{E00FF}]`, "gu"); // invisible ones
const SIDE_MARKS = /[\u200E\u200F\u061C]/g;   // normal in Hebrew and Arabic names, and nothing to see: just left out
const plain = (s, keepLines = false) => {
  const t = String(s ?? "").replace(SIDE_MARKS, "").replace(HIDDEN, "\uFFFD");
  return keepLines ? t.replace(/\r\n?|[\u2028\u2029]/g, "\n") : t.replace(/[\t\r\n\u2028\u2029]+/g, " ");
};
const attr = s => String(s ?? "").replace(/[&<>"'`\t\r\n]/g, c => `&#${c.charCodeAt(0)};`);
const h = s => attr(plain(s));
const num = n => Number.isFinite(+n) ? +n : 0;   // numbers that go into styles and text

// ---- gauges: a 270° speedometer arc with tick marks ----
const START = 135, SWEEP = 270, CX = 100, CY = 100, R = 78;
const pt = (deg, r) => { const a = deg * Math.PI / 180; return [CX + r * Math.cos(a), CY + r * Math.sin(a)]; };
function arcPath(r) {
  const [x1, y1] = pt(START, r), [x2, y2] = pt(START + SWEEP, r);
  return `M ${x1.toFixed(2)} ${y1.toFixed(2)} A ${r} ${r} 0 1 1 ${x2.toFixed(2)} ${y2.toFixed(2)}`;
}
function buildGauge(svg) {
  let ticks = "";
  for (let i = 0; i <= 40; i++) {
    const major = i % 4 === 0, deg = START + SWEEP * i / 40;
    const [x1, y1] = pt(deg, R + 12), [x2, y2] = pt(deg, R + (major ? 20 : 16));
    const cls = "tick" + (major ? " major" : "") + (i >= 36 ? " red" : "");
    ticks += `<line class="${cls}" x1="${x1.toFixed(2)}" y1="${y1.toFixed(2)}" x2="${x2.toFixed(2)}" y2="${y2.toFixed(2)}"/>`;
  }
  svg.innerHTML = ticks + `<path class="track" d="${arcPath(R)}"/><path class="val" pathLength="100" d="${arcPath(R)}"/>`;
}
document.querySelectorAll(".gauge svg").forEach(buildGauge);

function setGauge(key, value) {
  const g = document.querySelector(`.gauge[data-k="${key}"]`);
  const b = g.querySelector(".num b");
  if (value === null || value === undefined) {
    g.className = "gauge na";
    b.textContent = "Not available";
    return;
  }
  const v = Math.max(0, Math.min(100, value));
  g.className = "gauge" + (v >= 90 ? " hot" : v >= 75 ? " warn" : "");
  const off = (100 - v).toFixed(1), val = g.querySelector(".val");
  if (val.style.strokeDashoffset !== off) val.style.strokeDashoffset = off;
  const txt = String(Math.round(v));
  if (b.textContent !== txt) b.textContent = txt;
}

// ---- top programs list ----
let tab = "cpu", last = null;
const NOTES = {
  cpu: "Share of all your processor cores together, like Task Manager.",
  memory: "Memory each program keeps for itself. Programs with many parts (like browsers) are added together.",
  disk: "Counts all the file reading and writing a program does, so it can include network files too.",
  gpu: "Each program's busiest part of the graphics card.",
};
document.getElementById("tabs").addEventListener("click", e => {
  const t = e.target.closest("button"); if (!t) return;
  tab = t.dataset.t;
  document.querySelectorAll("#tabs button").forEach(x => x.classList.toggle("on", x === t));
  if (last) drawList(last);
});
function setText(id, t) { const el = document.getElementById(id); if (el.textContent !== t) el.textContent = t; }
// compared with what was last put there (the browser writes the same page code back a little differently)
function setHtml(id, html) { const el = document.getElementById(id); if (el.lastHtml !== html) { el.lastHtml = html; el.innerHTML = html; } }

function drawList(s) {
  const items = s.lists[tab] || [];
  const top = Math.max(0.0001, ...items.map(i => i.share)); // longest bar = busiest program
  if (tab === "gpu" && s.gpu === null) {
    setHtml("list", `<li class="empty">PitStop can't read the graphics card on this PC. Its driver may be too old, or this may be a virtual machine.</li>`);
  } else {
    setHtml("list", items.map((it, i) => `
      <li title="${h(it.line)}"><span class="rank">${i + 1}</span>
        <div><div class="nm">${h(it.name)}</div><div class="bar"><i style="width:${Math.max(1.5, 100 * it.share / top).toFixed(0)}%"></i></div></div>
        <span class="v">${h(it.value)}</span></li>`).join(""));
  }
  document.getElementById("listNote").textContent = NOTES[tab];
}

// ---- messages from PitStop ----
const analyze = document.getElementById("analyze");
function analyzing(pct, text) {
  document.getElementById("aval").style.strokeDashoffset = 100 - pct;
  document.getElementById("apct").textContent = Math.round(pct) + "%";
  if (text) document.getElementById("astep").textContent = plain(text);
}
let staleTimer;
function markLive() {
  const live = document.querySelector(".live");
  live.classList.remove("stale");
  setText("liveText", "Live · updates every second");
  clearTimeout(staleTimer);
  staleTimer = setTimeout(() => { live.classList.add("stale"); document.getElementById("liveText").textContent = "Paused"; }, 4000);
}

function onSnapshot(s) {
  last = s;
  setGauge("cpu", s.cpu); setGauge("mem", s.mem); setGauge("disk", s.disk); setGauge("gpu", s.gpu);
  setText("memText", s.mem === null || s.mem === undefined ? "Not available" : plain(s.memText) + " in use");
  setHtml("headlines", s.headlines.map(x =>
    `<li class="${QUIET.test(x.line) ? "quiet" : ""}"><span class="ic">${ICONS[x.kind] ?? ""}</span><span>${h(x.line)}</span></li>`).join(""));
  setText("counts", `${s.programs} programs running (${s.processes} processes).`);
  drawList(s);
  markLive();
  if (!analyze.classList.contains("done")) { analyzing(100, "Done"); setTimeout(() => analyze.classList.add("done"), 450); }
}

// ---- drive space card ----
const pctUsed = d => num(100 * (d.total - d.free) / d.total);
window.PitStopDriveHtml = (drives, onPath) => drives.map(d => {
  const u = pctUsed(d);
  return `<button class="drive${onPath && onPath.toUpperCase().startsWith(d.name.toUpperCase()) ? " on" : ""}" data-root="${attr(d.name)}\\">
    <div class="dn">${h(d.name)} <span>${h(d.label)}</span></div>
    <div class="dbar ${u >= 95 ? "hot" : u >= 85 ? "warn" : ""}"><i style="width:${u.toFixed(1)}%"></i></div>
    <div class="df"><b>${h(d.freeText)} free</b> of ${h(d.totalText)}</div></button>`;
}).join("");
window.PitStopDrives = drives => {
  const el = document.getElementById("ovDrives");
  el.innerHTML = window.PitStopDriveHtml(drives);
  el.querySelectorAll(".drive").forEach(b => b.onclick = () => window.PitStopOpenStorage?.(b.dataset.root));
};
document.getElementById("ovStorage").onclick = () => window.PitStopOpenStorage?.();
document.getElementById("ovFree").onclick = () => window.PitStopGoto?.("cleanup");
setInterval(() => window.chrome?.webview?.postMessage({ type: "ov.drives" }), 60000);
window.chrome?.webview?.postMessage({ type: "ov.drives" });

analyzing(8);
if (window.chrome && chrome.webview) {
  chrome.webview.addEventListener("message", e => {
    const m = e.data;
    if (m.type === "progress") analyzing(100 * m.step / m.of, m.text);
    else if (m.type === "snapshot") onSnapshot(m);
    else if (m.type === "error" && !analyze.classList.contains("done")) { analyze.classList.add("error"); analyzing(100, m.text); }
    else window.PitStopScreens?.on(m);
  });
}
