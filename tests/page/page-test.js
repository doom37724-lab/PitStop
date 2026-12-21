// Tests for PitStop's page, run by tests/page/run.ps1 in a headless browser with the real index.html, app.js and screens.js.
// Everything shown is made up. Results go into <pre id="results"> for the runner to read.
"use strict";
(async () => {
  const lines = []; let failed = 0;
  const ok = (good, what, detail = "") => { if (!good) failed++; lines.push(`${good ? "PASS" : "FAIL"} ${what}${good || !detail ? "" : " -> " + JSON.stringify(detail).slice(0, 400)}`); };
  const same = (got, want, what) => ok(JSON.stringify(got) === JSON.stringify(want), what, { got, want });
  const test = async (name, f) => { try { await f(); } catch (e) { ok(false, name, e.message); } };
  const tickNow = () => new Promise(r => setTimeout(r, 0));
  const id = x => document.getElementById(x), all = s => [...document.querySelectorAll(s)];
  const last = type => sent.filter(m => m.type === type).at(-1);
  const open = view => document.querySelector(`.nav[data-view=${view}]`).click();
  const flip = (box, on) => { box.checked = on; box.dispatchEvent(new Event("change")); };
  const cp = (...n) => String.fromCodePoint(...n);
  const GB = 1073741824;
  const clean = s => typeof plain === "function" ? plain(s) : s;   // an older page without plain() can still be tested

  // ---------- made-up answers ----------
  const snapshot = (n, more = {}) => ({ type: "snapshot", cpu: 12, mem: 50, memText: "8.0 GB of 16.0 GB", disk: 3, gpu: 4, programs: 5, processes: 9,
    headlines: [{ kind: "memory", line: `${n} is using 3.1 GB of memory (19%)` }, { kind: "cpu", line: `${n} is using 8% of your CPU` }],
    lists: Object.fromEntries(["cpu", "memory", "disk", "gpu"].map(k => [k, [{ name: n, share: 8, value: "8%", line: `${n} is using 8%` }]])), ...more });
  const app = (n, more = {}) => ({ id: "HKCU\\" + n, name: n, publisher: n, version: n, installed: "1 Jan 2026", bytes: 5, size: "5 B", quiet: true, how: n, sideBySide: false, ...more });
  const file = (path, size = 100, category = "Old downloads") => ({ path, category, size, detail: "Downloaded 100 days ago", cloudNote: null, duplicateOf: null });
  const scan = items => ({ type: "cl.list", items, folders: [], days: 90 });
  const change = (n, more = {}) => ({ id: "c" + n, when: "Sun 13 Dec, 8:00 PM", kind: "x", title: n, lines: [n], state: "Done", note: n, canUndo: true, undoneAt: null, ...more });
  const settings = n => ({ type: "se.state", warningsOn: true, cpuLimit: 70, memoryLimit: 40, minutes: 3, weeklyCheckOn: true, startWithWindows: true, lastWeeklyCheck: n, dataFolder: n, version: n });
  const report = (n, more = {}) => ({ id: "r1", game: n, minutes: 42, answer: "processor", headline: `${n} was probably held back by the processor.`, explain: n,
    numbers: [`Processor: 95% on average`, n], unsure: [n], when: "Sun 13 Dec, 8:00 PM", ...more });
  const drive = n => ({ name: "C:", label: n, total: 100 * GB, free: 40 * GB, totalText: "100 GB", freeText: "40 GB" });

  say(snapshot("Chrome"));
  await new Promise(r => setTimeout(r, 600));   // the first reading clears the "Analyzing your PC" cover
  ok(id("analyze").classList.contains("done"), "the page starts after the first reading");

  // ---------- 1. ticking a whole list ticks only what's on screen ----------
  await test("tick all", async () => {
    open("cleanup");
    const files = Array.from({ length: 20 }, (_, i) => file(`C:\\Made up\\file-${String(i).padStart(2, "0")}.zip`, 1000 - i));
    const other = [file("C:\\Made up\\one.tmp", 5, "Old temporary files")];
    say(scan([...files, ...other]));
    const box = () => all(".cl-all").find(b => b.dataset.c === "Old downloads"), labelOf = () => box().closest("label")?.textContent.trim() ?? box().title;
    const bar = () => document.querySelector("#clPane .bar-actions .what").textContent;
    same(all(".cl-one").length, 9, "8 rows of the long list are shown, plus the short list");
    ok(/^Tick the 8 shown/.test(labelOf()), "the tick box says it ticks the 8 shown", labelOf());
    flip(box(), true);
    ok(/^8 files ticked/.test(bar()), "ticking the list ticks only the 8 shown files", bar());
    ok(box().checked && /^Untick the 8 shown/.test(labelOf()), "with every shown row ticked the box is ticked too", labelOf());
    flip(all(".cl-one").find(b => b.dataset.p.endsWith("file-03.zip")), false);
    ok(!box().checked, "unticking one shown row unticks the list's box");
    flip(all(".cl-one").find(b => b.dataset.p.endsWith("file-03.zip")), true);
    flip(all(".cl-one").find(b => b.dataset.p.endsWith("one.tmp")), true);
    document.querySelector(".cl-more").click();
    same(all(".cl-one").length, 21, "Show all shows every file");
    ok(!box().checked && /^Tick all 20/.test(labelOf()), "after Show all the box covers all 20 and isn't ticked yet", labelOf());
    ok(/^9 files ticked/.test(bar()), "files ticked earlier stay ticked and counted", bar());
    id("clGo").click();
    same(all("#mBody > ul li").length >= 2, true, "the confirm box lists the files");
    id("mYes").click(); await tickNow();
    same(last("cl.recycle").paths.slice().sort(), [...files.slice(0, 8), ...other].map(f => f.path).sort(), "only the files that were shown and ticked are sent");
    say(scan(files));
    document.querySelector(".cl-more").click();
    flip(box(), true);
    ok(/^20 files ticked/.test(bar()), "after Show all the box ticks all 20", bar());
    id("clGo").click();
    same(files.filter(f => !id("mBody").textContent.includes(f.path.split("\\").pop())).length, 0, "every file that will move can be read in the confirm box");
    id("mNo").click();
    flip(box(), false);
    ok(/^Tick the files/.test(bar()), "and unticks all 20", bar());
  });
  await test("leftovers", async () => {
    const left = (name, bytes) => ({ id: name, name, what: "w", warning: null, present: true, bytes, partial: false, size: "1 GB" });
    say({ type: "sy.list", items: [left("a", 5), left("b", 5)] });
    document.querySelector('#clTabs [data-t="windows"]').click();
    all(".sy-one").forEach((_, i) => flip(all(".sy-one")[i], true));
    say({ type: "sy.list", items: [left("a", 5), left("b", 0)] });
    ok(/^1 item ticked/.test(document.querySelector("#clPane .bar-actions .what").textContent), "a leftover that's gone from the screen isn't counted or sent any more");
    id("syGo").click(); id("mYes").click(); await tickNow();
    same(last("sy.clean").ids, ["a"], "only leftovers on screen are sent");
    say({ type: "sy.done", ok: true, note: "Done.", items: [] });
  });

  // ---------- 2. a memory reading that failed ----------
  await test("memory", async () => {
    open("overview");
    say(snapshot("Chrome", { mem: null, memText: "Not available", headlines: [{ kind: "memory", line: "Chrome is using 3.1 GB of memory" }] }));
    const gauge = document.querySelector('.gauge[data-k="mem"]');
    same(gauge.querySelector(".num b").textContent, "Not available", "the memory gauge says Not available");
    ok(gauge.classList.contains("na"), "and shows no needle");
    same(id("memText").textContent, "Not available", "and so does the text under it");
    say(snapshot("Chrome"));
    same([gauge.querySelector(".num b").textContent, id("memText").textContent], ["50", "8.0 GB of 16.0 GB in use"], "the next good reading is shown again");
  });

  // ---------- 3. nasty names stay plain text ----------
  const NASTY = {
    "markup": `<img src=x onerror="window.pwned=1"><x-evil>hi</x-evil><script>window.pwned=1</script>`,
    "closing tags": `</span></div></li></ul></button><x-evil>`,
    "double quotes": `a" data-evil="1" onmouseover="window.pwned=1" x="`,
    "single quotes": `a' data-evil='1' onmouseover='window.pwned=1' x='`,
    "backticks": "a` data-evil=1 ${window.pwned=1} `",
    "ampersands": `&lt;x-evil&gt; &amp;lt; &#60;x-evil&#62; &quot; R&D`,
    "style": `1%;background:url(https://example.invalid/x)"><x-evil>`,
    "very long": "long-" + "W".repeat(300),
    "very long with spaces": "word ".repeat(80),
    "flipped ending": `photo${cp(0x202e)}gpj.exe`,
    "isolates": `a${cp(0x2066)}b${cp(0x2067)}c${cp(0x2069)}.exe`,
    "invisible": `Chr${cp(0x200b)}o${cp(0x200d)}m${cp(0xfeff)}e${cp(0xad)}${cp(0xe0041)}${cp(0x3164)}`,
    "control characters": `a${cp(1)}b${cp(0x1b)}[31mc${cp(0x7f)}d${cp(0x85)}e\tf\r\ng`,
    "object words": "constructor",
  };
  const BAD = /[\0-\x08\x0b\x0c\x0e-\x1f\x7f-\x9f\xad\u061c\u200b-\u200f\u202a-\u202e\u2060-\u206f\u3164\ufeff]|[\u{e0000}-\u{e007f}]/u;
  const squash = s => s.replace(/\s+/g, " ").trim();
  function check(what, name) {
    const evil = all("x-evil, [data-evil], iframe, object, embed, #v-overview img, .view img, .modal img, .toast img, main script, .modal script")
      .concat(all("*").filter(e => [...e.attributes].some(a => a.name.startsWith("on"))));
    ok(!evil.length && !window.pwned, `${what}: the name stays plain text`, evil.map(e => e.outerHTML.slice(0, 120)));
    const shown = [], walk = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    while (walk.nextNode()) if (!walk.currentNode.parentElement.closest("script, #results")) shown.push(walk.currentNode.data);
    all("[title], [aria-label]").forEach(e => shown.push(e.title, e.getAttribute("aria-label") ?? "")); all("textarea").forEach(e => shown.push(e.value));
    ok(!shown.some(s => BAD.test(s)), `${what}: no hidden characters on screen`, shown.filter(s => BAD.test(s)));
    const visible = document.body.innerText + " " + id("rpText")?.value;
    if (name) ok(squash(visible).includes(squash(clean(name))), `${what}: the whole name can be read`, clean(name));
    const m = document.querySelector("main"), wide = [...all(".view.on *"), ...all(".modal:not([hidden]) .box *")]
      .filter(e => { const r = e.getBoundingClientRect(); return r.width && (r.right > innerWidth + 1 || r.left < 0) && !e.closest("details:not([open])"); });
    ok(m.scrollWidth <= m.clientWidth + 1 && !wide.length, `${what}: nothing is pushed off the screen`, [m.scrollWidth, m.clientWidth, ...wide.slice(0, 2).map(e => e.outerHTML.slice(0, 150))]);
  }
  for (const [kind, n] of Object.entries(NASTY)) await test(kind, async () => {
    const path = `C:\\${n}\\${n}`;
    open("overview"); say(snapshot(n));
    for (const b of all("#tabs button")) b.click();
    check(`Overview, ${kind}`, n);
    say({ type: "ov.drives", drives: [drive(n)] });
    check(`Drives, ${kind}`, n);

    open("checkup"); say({ type: "ck.list", when: n, items: [{ id: n, title: n, verdict: n, found: n, why: n, what: n, details: [n, n], settings: n, screens: [n, "storage"] },
      { id: "refresh", title: "Screen refresh rate", verdict: "look", found: `${n}: 60 Hz, but it can do 144 Hz.`, why: "x", what: "y", details: [n], settings: "Open display settings", screens: [] }] });
    check(`Checkup, ${kind}`, n);
    for (const d of all("#ckBody details")) d.open = true;
    check(`Checkup details, ${kind}`, n);

    open("game"); say({ type: "gm.state", active: null, force: false, apps: [{ key: n, name: n, category: n, note: n, why: "big", cantReason: n, canClose: true, ticked: true }] });
    check(`Game mode, ${kind}`, n);
    id("gmStart").click(); check(`Game mode confirm, ${kind}`, n);
    id("mYes").click(); await tickNow(); same(last("gm.start").keys, [n], `Game mode, ${kind}: the exact app is sent`);
    say({ type: "gm.done", outcomes: [{ name: n, closed: false, result: n }], active: change(n) });
    check(`Game mode on, ${kind}`, n);
    say({ type: "gr.list", on: true, reports: [report(n)] }); check(`After-game reports, ${kind}`, n);
    document.querySelector(".gr-open").click(); check(`After-game report, ${kind}`, n);
    id("grDelete").click(); check(`After-game report delete confirm, ${kind}`, n); id("mNo").click();

    open("startup"); say({ type: "st.list", items: [{ id: n, name: n, what: n, why: n, verdict: n, publisher: n, command: n, enabled: true, allUsers: true }], newIds: [n] });
    ok(document.querySelector("#stBody .chip.new"), `Startup, ${kind}: a new entry is marked New`);
    flip(document.querySelector(".st-sw"), false); check(`Startup, ${kind}`, n);
    id("stApply").click(); check(`Startup confirm, ${kind}`, n);
    id("mYes").click(); await tickNow(); same(last("st.set").ids, [n], `Startup, ${kind}: the exact entry is sent`);
    say({ type: "st.done", items: [], problems: [n] }); check(`Startup problem note, ${kind}`, n);

    open("cleanup"); document.querySelector('#clTabs [data-t="files"]').click();
    say({ type: "cl.folders", folders: [n] });
    say({ ...scan([{ ...file(path), detail: n, cloudNote: n }]), folders: [n] }); say({ type: "cl.folders", folders: [n] });
    check(`Cleanup files, ${kind}`, n);
    document.querySelector(".cl-show").click(); same(last("cl.show").path, path, `Cleanup, ${kind}: Show in folder sends the real path`);
    document.querySelector("#clFolders button[data-f]").click(); same(last("cl.removeFolder").folder, n, `Cleanup, ${kind}: the exact folder is sent`);
    flip(document.querySelector(".cl-one"), true); id("clGo").click(); check(`Cleanup confirm, ${kind}`, n);
    id("mYes").click(); await tickNow(); same(last("cl.recycle").paths, [path], `Cleanup, ${kind}: the real path is sent`);
    say({ type: "cl.done", moved: 0, size: "0 B", skipped: [{ path, why: n }] }); check(`Cleanup result, ${kind}`, n);
    say({ type: "cl.progress", pct: 5, text: n });

    say({ type: "sy.list", items: [{ id: n, name: n, what: n, warning: n, present: true, bytes: 5, partial: true, size: n }] });
    document.querySelector('#clTabs [data-t="windows"]').click(); flip(document.querySelector(".sy-one"), true);
    check(`Windows leftovers, ${kind}`, n); id("syGo").click(); check(`Windows leftovers confirm, ${kind}`, n); id("mNo").click();

    const one = app(n, { quiet: false });
    say({ type: "ap.list", twice: [{ name: n, note: n, keepAll: false, apps: [one] }, { name: n, note: n, keepAll: true, apps: [one] }], all: [one] });
    document.querySelector('#clTabs [data-t="apps"]').click(); all("details").forEach(d => d.open = true);
    check(`Apps, ${kind}`, n);
    document.querySelector(".ap-rm").click(); check(`Uninstall confirm, ${kind}`, n);
    id("mYes").click(); await tickNow(); same(last("ap.remove").id, one.id, `Apps, ${kind}: the exact app is sent`);
    check(`Uninstalling, ${kind}`, n);
    say({ type: "ap.done", ok: false, removed: false, note: n }); check(`Uninstall result, ${kind}`, n);

    open("storage"); say({ type: "sx.drives", drives: [drive(n)] });
    sxOpen("C:\\" + n); check(`Storage measuring, ${kind}`, n);
    say({ type: "sx.level", requested: "C:\\" + n, path: "C:\\" + n, size: "5 B", bytes: 5, files: 5, partial: true, more: 3, app: one,
      entries: [{ name: n, path, folder: true, bytes: 5, size: "5 B", files: 1, partial: true, app: one }, { name: n, path: path + "2", folder: false, bytes: 1, size: "1 B", files: 1, partial: false, app: null }] });
    check(`Storage, ${kind}`);
    ok(all(".sxrow .nm").every(e => e.textContent.includes(clean(n))), `Storage, ${kind}: rows show the name`);
    document.querySelector(".sx-show").click(); same(last("sx.show").path, path, `Storage, ${kind}: the real path is sent`);
    document.querySelector(".sxrow.folder").click(); same(last("sx.open").path, path, `Storage, ${kind}: the real folder is opened`);
    open("storage"); sxOpen("C:\\");
    say({ type: "sx.level", requested: "C:\\", path: "C:\\", size: "5 B", bytes: 5, files: 5, partial: false, more: 0, app: null, saved: true, entries: [],
      grew: { state: "compared", since: n, small: 2, smallText: n, total: { up: true, same: false, text: n },
        items: [{ path, name: n, kind: "grew", now: n, before: n, change: n }, { path: path + "3", name: n, kind: "moved", movedFrom: n, now: n }, { path: path + "4", name: n, kind: "cantTell", now: n }] } });
    check(`What grew, ${kind}`, n);
    document.querySelector(".sx-grew .sx-show").click(); same(last("sx.show").path, path, `What grew, ${kind}: the real path is opened`);

    open("history"); const c = change(n, { id: n, undoneAt: n, when: n, label: n, state: n });
    say({ type: "hi.list", items: [c] }); check(`History, ${kind}`, n);
    document.querySelector(".hi-undo").click(); check(`Undo confirm, ${kind}`, n);
    id("mYes").click(); await tickNow(); same(last("hi.undo").id, n, `History, ${kind}: the exact change is sent`);
    say({ type: "hi.result", ok: false, note: n, items: [c] });

    // what a removed app left behind
    say({ type: "hi.list", items: [change(n, { id: "u" + n, state: "CannotUndo", canUndo: false, label: "Removed", leftovers: true })] });
    document.querySelector(".hi-left").click(); same(last("lf.find").id, "u" + n, `Leftovers, ${kind}: the exact change is sent`);
    const left = (more = {}) => ({ id: "f:" + path, kind: "Folder", name: n, path, size: n, why: n, sure: false, mark: "saves", markNote: n, blocked: null, ...more });
    say({ type: "lf.list", id: "u" + n, scan: { app: n, refusal: null, items: [left(), left({ id: "s:" + n, kind: "Startup", blocked: n })], leftAlone: [{ name: n, path, why: n }] } });
    all("#hiBody details").forEach(d => d.open = true); check(`Leftovers, ${kind}`, n);
    flip(document.querySelector(".lf-one"), true); id("lfGo").click(); check(`Leftovers confirm, ${kind}`, n);
    id("mYes").click(); await tickNow(); same(last("lf.clean").ids, ["f:" + path], `Leftovers, ${kind}: the exact item is sent`);
    say({ type: "lf.done", id: "u" + n, moved: 1, size: n, startupOff: false, skipped: [{ name: n, why: n }], scan: { app: n, refusal: n, items: [], leftAlone: [] } });
    check(`Leftovers done, ${kind}`, n);
    id("lfBack").click();

    open("settings"); say(settings(n)); check(`Settings, ${kind}`, n);
    id("seReport")?.click(); say({ type: "rp.show", text: n }); check(`Test report, ${kind}`, n); id("rpClose")?.click();
    say({ type: "error", text: n, op: "x" }); check(`Error note, ${kind}`, n);
  });

  // ---------- 4. normal names, in any language, are not touched ----------
  await test("normal names", async () => {
    for (const n of ["Notepad++", "O'Brien & Søn", "Ünïcôdé", "Cafe" + cp(0x301), "日本語ファイル.txt", "葛" + cp(0xe0100) + "城", "한국어", "Привет", "Ελληνικά", "Türkçe İı", "שלום.txt", "مرحبا.txt",
      "می" + cp(0x200c) + "خواهم", "क्" + cp(0x200d) + "ष", "ไทย", cp(0x1f468, 0x200d, 0x1f469, 0x200d, 0x1f467), cp(0x2764, 0xfe0f, 0x200d, 0x1f525), cp(0x1f1f8, 0x1f1ea)])
      same(clean(n), n, `normal name unchanged: ${n}`);
    same(clean(`photo${cp(0x202e)}gpj.exe`), "photo\ufffdgpj.exe", "a direction trick is shown as a visible mark, with the true order of letters");
  });

  // ---------- 5. history and uninstall wording ----------
  await test("history labels", async () => {
    open("history");
    const un = (label, more = {}) => change("Uninstall Foo", { state: "CannotUndo", canUndo: false, note: "", label, ...more });
    say({ type: "hi.list", items: [un("Removed"), un("Uninstaller opened"), un("Not finished", { state: "Failed" }), un(null), un("Something new", { state: "Failed" }), change("x")] });
    same(all(".hist .chip").map(c => [c.textContent, c.className]), [["Removed", "chip good"], ["Uninstaller opened", "chip choice"], ["Not finished", "chip choice"], ["Can't undo", "chip hot"], ["Something new", "chip hot"], ["Done", "chip good"]], "a change's own label is shown, with a fitting colour");
  });
  await test("uninstaller only opened", async () => {
    say({ type: "ap.list", twice: [], all: [app("Foo", { quiet: false, version: "1", publisher: "Maker", how: "its normal uninstaller" })] });
    open("cleanup"); document.querySelector('#clTabs [data-t="apps"]').click(); document.querySelector(".ap-rm").click();
    same(id("mYes").textContent, "Open its uninstaller", "the button says what really happens");
    id("mYes").click(); await tickNow();
    ok(!/remov/i.test(id("rmBar").textContent), "while opening, the bar doesn't say it is removing", id("rmBar").textContent);
    say({ type: "ap.done", ok: true, removed: false, note: "Foo's own uninstaller is open. Follow its steps." });
    same(id("toast").textContent, "Foo's own uninstaller is open. Follow its steps.", "the note doesn't claim it was removed");
  });

  await test("refused and changed apps", async () => {
    const asked = t => sent.filter(m => m.type === t).length, apps = more => say({ type: "ap.list", twice: [], all: [app("Foo", more)] });
    open("cleanup"); document.querySelector('#clTabs [data-t="apps"]').click();
    apps({ refusal: "Its uninstaller is a <b>script</b>." });
    const before = asked("ap.remove");
    document.querySelector(".ap-rm").click();
    ok(/can't uninstall Foo/.test(id("mTitle").textContent) && id("mBody").textContent.includes("Its uninstaller is a <b>script</b>."), "a refused app says why, in a box", id("mBody").textContent);
    id("mYes").click(); await tickNow();
    same([asked("ap.remove"), id("modal").hidden], [before, true], "and nothing is asked of PitStop");
    apps({ admin: true }); document.querySelector(".ap-rm").click();
    ok(/admin rights/.test(id("mBody").textContent), "an app for everyone says Windows will ask for admin rights"); id("mNo").click(); await tickNow();
    apps({ admin: false }); document.querySelector(".ap-rm").click();
    ok(!/admin rights/.test(id("mBody").textContent), "an app just for you doesn't"); id("mYes").click(); await tickNow();
    let loads = asked("ap.load");
    say({ type: "ap.done", ok: false, removed: false, note: "Foo's uninstall command changed." });
    same(asked("ap.load"), loads + 1, "after a refusal the list is read again"); loads++;
    say({ type: "ap.gone" });
    same(asked("ap.load"), loads + 1, "and also when an opened uninstaller has finished");
  });

  // ---------- 5b. what a removed app left behind ----------
  await test("leftovers", async () => {
    const asked = t => sent.filter(m => m.type === t).length;
    open("history");
    const removed = change("Removed Foo", { id: "u1", state: "CannotUndo", canUndo: false, label: "Removed", leftovers: true });
    say({ type: "hi.list", items: [removed, change("Moved 2 files"), change("Removed Bar", { id: "u2", state: "CannotUndo", canUndo: false, label: "Removed", leftovers: false })] });
    same(all(".hi-left").map(b => b.dataset.id), ["u1"], "only a removal PitStop noted first offers to look for leftovers");
    document.querySelector(".hi-left").click();
    same(last("lf.find").id, "u1", "looking asks PitStop about that one removal");
    say({ type: "hi.list", items: [removed] });
    ok(!document.querySelector("#hiBody .hist"), "the history list doesn't replace the leftovers panel while it's open");
    const item = (id, kind, more = {}) => ({ id, kind, name: id, path: "C:\\Made up\\" + id, size: "5 MB", why: "Made up.", sure: true, mark: null, markNote: null, blocked: null, ...more });
    const items = [item("f:Foo", "Folder", { sure: false, mark: "saves", markNote: "May hold game saves." }), item("f:Foo.lnk", "Shortcut"), item("s:Run|Foo", "Startup"),
      item("f:Program Files Foo", "Folder", { blocked: "Moving it needs admin rights, so PitStop leaves it." })];
    say({ type: "lf.list", id: "other", scan: { app: "Other", refusal: null, items: [], leftAlone: [] } });
    ok(!/Other/.test(id("hiBody").textContent), "an answer about another removal isn't shown");
    say({ type: "lf.list", id: "u1", scan: { app: "Foo", refusal: null, items, leftAlone: [{ name: "Common", path: "C:\\Made up\\Common", why: "Shared." }] } });
    same([all(".lf-one").length, all(".lf-one").filter(b => b.checked).length, id("lfGo").disabled], [3, 0, true], "nothing is ticked for you, and what needs admin rights can't be ticked");
    ok(/admin rights/.test(id("hiBody").textContent) && /Not sure/.test(id("hiBody").textContent) && /May hold saves/.test(id("hiBody").textContent), "unsure, saves and admin are all shown");
    ok(/left alone/.test(id("hiBody").textContent), "what PitStop left alone is listed too");
    const box = n => all(".lf-one").find(b => b.dataset.id === n);
    flip(box("f:Foo"), true); flip(box("s:Run|Foo"), true);
    const before = asked("lf.clean");
    id("lfGo").click();
    const t = id("mBody").textContent;
    ok(/game saves/.test(t) && /isn't sure/.test(t) && /switched off/.test(t) && /Recycle Bin/.test(t), "the confirm box warns about saves and unsure picks and says what happens", t);
    id("mNo").click(); await tickNow();
    same(asked("lf.clean"), before, "saying no sends nothing");
    id("lfGo").click(); id("mYes").click(); await tickNow();
    same([last("lf.clean").id, last("lf.clean").ids], ["u1", ["f:Foo", "s:Run|Foo"]], "saying yes sends exactly the ticked ones");
    say({ type: "lf.done", id: "u1", moved: 1, size: "5 MB", startupOff: true, skipped: [], scan: { app: "Foo", refusal: null, items: [items[1]], leftAlone: [] } });
    same([all(".lf-one").length, all(".lf-one").filter(b => b.checked).length], [1, 0], "afterwards the panel shows what's left, unticked");
    say({ type: "lf.list", id: "u1", scan: { app: "Foo", refusal: "PitStop didn't note Foo's folders.", items: [], leftAlone: [] } });
    ok(/didn't note/.test(id("hiBody").textContent) && !id("lfGo"), "a refusal is shown, with nothing to tick");
    const loads = asked("hi.load"); id("lfBack").click();
    same(asked("hi.load"), loads + 1, "Back reads the history again");
    say({ type: "hi.list", items: [removed] });
    ok(!!document.querySelector("#hiBody .hist"), "and shows it");

    // ticking keeps your place; the confirm box says where each one is, and that settings start fresh
    document.querySelector(".hi-left").click();
    const withSettings = [...items, item("f:FooSettings", "Folder", { mark: "settings", markNote: "Its settings." })];
    say({ type: "lf.list", id: "u1", scan: { app: "Foo", refusal: null, items: withSettings, leftAlone: [] } });
    const first = box("f:Foo"); flip(first, true); flip(box("f:FooSettings"), true);
    ok(box("f:Foo") === first && !id("lfGo").disabled && /2 things ticked/.test(id("lfCount").textContent), "a tick only updates the count and the button");
    id("lfGo").click();
    const t2 = id("mBody").textContent;
    ok(/C:\\Made up\\f:Foo/.test(t2) && /starts fresh/.test(t2), "the confirm box says where each folder is and that settings start fresh", t2);
    id("mNo").click(); await tickNow();

    // "Undo everything" pressed beside the leftovers panel: the history list comes back afterwards
    say({ type: "hi.list", items: [removed, change("Moved 2 files")] });
    ok(!id("hiUndoAll").disabled, "Undo everything can be pressed");
    id("hiUndoAll").click(); id("mYes").click(); await tickNow();
    say({ type: "hi.list", items: [removed] });
    ok(!!document.querySelector("#hiBody .hist"), "after undoing everything the history list shows, not a spinner");
  });
  await test("leftovers after an uninstall", async () => {
    open("cleanup");
    say({ type: "ap.done", ok: true, removed: true, note: "Foo is removed.", leftovers: true, change: change("Removed Foo", { id: "u9", state: "CannotUndo", canUndo: false, label: "Removed", leftovers: true }) });
    await new Promise(r => setTimeout(r, 3300));
    ok(!id("modal").hidden && /left behind/.test(id("mTitle").textContent), "after a removal PitStop offers to look for leftovers", id("mTitle").textContent);
    id("mYes").click(); await tickNow();
    ok(id("v-history").classList.contains("on") && last("lf.find").id === "u9", "saying yes opens History and looks for that app's leftovers");
    open("history");
  });

  // ---------- 6. the test report box ----------
  await test("test report", async () => {
    open("settings"); say(settings("x"));
    const asked = () => sent.filter(m => m.type === "rp.copy").length, before = asked();
    say({ type: "rp.show", text: "not asked for" });
    ok(id("report").hidden, "a report nobody asked for doesn't pop up");
    id("seReport").focus(); id("seReport").click();
    same([last("rp.load"), id("report").hidden, id("seReport").disabled], [{ type: "rp.load" }, true, true], "the button asks PitStop for the report");
    say({ type: "rp.show", text: "PitStop 0.3.2\nWindows 11\n  2 drives" });
    ok(!id("report").hidden && id("rpText").value === "PitStop 0.3.2\nWindows 11\n  2 drives", "the exact text is shown first, line by line", id("rpText").value);
    same(asked(), before, "nothing is copied until Copy is pressed");
    ok(id("rpText").readOnly && getComputedStyle(id("rpText")).userSelect === "text", "the text can be selected but not changed");
    ok(/nothing is sent/i.test(id("report").textContent) && /your name and personal folders are taken out, but have a quick look/i.test(id("report").textContent), "it says nothing is sent, what is taken out, and to check it");
    same(document.activeElement.id, "rpText", "the keyboard starts in the box");
    ok(document.querySelector("main").inert && document.querySelector(".side").inert, "the keyboard can't reach the screen behind");
    id("rpCopy").click(); same(last("rp.copy"), { type: "rp.copy" }, "Copy sends no text, only the request");
    say({ type: "rp.copied", ok: true }); ok(/^Copied/.test(id("rpSaid").textContent), "it says when it was copied");
    say({ type: "rp.copied", ok: false }); ok(/didn't work/.test(id("rpSaid").textContent), "and when it wasn't");
    document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", bubbles: true, cancelable: true }));
    ok(id("report").hidden && !document.querySelector("main").inert, "Escape closes it");
    same(document.activeElement.id, "seReport", "and the keyboard is back on the button");
    id("seReport").click(); say({ type: "error", text: "no", op: "rp.load" });
    ok(!id("seReport").disabled && id("report").hidden, "after an error the button works again");
  });
  // ---------- 7. checkup: looks only, plain words, opens settings by name ----------
  await test("checkup", async () => {
    const runs = () => sent.filter(m => m.type === "ck.run").length, before = runs();
    open("checkup");
    same(runs(), before + 1, "opening the screen starts the checkup");
    ok(id("ckAgain").disabled && /Looking at your PC/.test(id("ckBody").textContent), "it says it's looking, and Check again waits");
    id("ckAgain").click(); same(runs(), before + 1, "Check again doesn't start a second one while one runs");
    open("overview"); open("checkup");
    same(runs(), before + 1, "leaving and coming back while it runs doesn't start a second one");
    ok(id("ckAgain").disabled && /Looking at your PC/.test(id("ckBody").textContent), "and it still says it's looking");
    const item = (id, verdict, more = {}) => ({ id, title: id + " title", verdict, found: id + " found", why: id + " why", what: id + " what", details: [], settings: null, screens: [], ...more });
    say({ type: "ck.list", when: "8:15 PM", items: [
      item("restart", "good"), item("power", "look", { settings: "Open power settings" }), item("memory", "unknown"), item("space", "look", { screens: ["storage", "cleanup", "evil", "__proto__"] }),
      item("weird", "alarm"),
    ] });
    same(all(".ck-card h2").map(e => e.textContent), ["power title", "space title", "memory title", "weird title", "restart title"], "worth a look comes first, then can't tell, then good");
    same(all(".ck-card .chip").map(e => e.textContent), ["Worth a look", "Worth a look", "Can't tell", "Can't tell", "Good"], "every result is Good, Worth a look or Can't tell (anything else reads Can't tell)");
    ok(!all("#ckBody .chip.hot").length && !/score|at risk|danger|%/i.test(id("ckBody").textContent), "no score, no red alarm, no scary words");
    ok(/2 things worth a look/.test(id("ckBody").textContent) && /8:15 PM/.test(id("ckBody").textContent) && /changed nothing/.test(id("ckBody").textContent), "the top line counts what's worth a look and says nothing changed");
    ok(!id("ckAgain").disabled, "Check again works once the answer is in");
    same(all("#ckBody .ck-goto").map(b => b.textContent), ["Open Storage", "Open Cleanup"], "only PitStop's own screens get a button, unknown ones are dropped");
    const open1 = all("#ckBody .ck-open"); same(open1.map(b => b.textContent), ["Open power settings"], "a settings button only where PitStop gave one");
    open1[0].click(); same(last("ck.open"), { type: "ck.open", check: "power" }, "the button sends the name of the check, never an address");
    all("#ckBody .ck-goto")[1].click(); ok(id("v-cleanup").classList.contains("on"), "Open Cleanup goes to Cleanup");
    open("checkup"); same(runs(), before + 2, "coming back looks again");
    say({ type: "error", text: "no", op: "ck.run" });
    ok(!id("ckAgain").disabled && /couldn't run the checkup/.test(id("ckBody").textContent), "after an error the screen says so and Check again works");
    say({ type: "ck.list", when: "x", items: "nonsense" });
    ok(/couldn't run the checkup/.test(id("ckBody").textContent), "a broken answer doesn't break the page");
  });
  // ---------- 8. after-game reports ----------
  await test("after-game reports", async () => {
    open("overview");
    const lists = () => sent.filter(m => m.type === "gr.list").length, before = lists();
    open("game"); same(lists(), before + 1, "opening Game mode asks for the reports");
    const gmBefore = id("gmBody").innerHTML;
    say({ type: "gr.list", on: true, reports: [] });
    same(id("gmBody").innerHTML, gmBefore, "the reports list arriving first leaves Game mode's own part alone");
    say({ type: "gm.state", active: null, force: false, apps: [] });
    ok(/10 minutes or more/.test(id("grCard").textContent) && !id("grAll"), "with no reports it says when one comes, and there's nothing to delete");
    say({ type: "gr.list", on: false, reports: [] });
    ok(/off/.test(id("grCard").textContent) && /Settings/.test(id("grCard").textContent), "when it's off it says so and where to turn it on");
    const two = [report("Game A"), report("Game B", { id: "r2", answer: "nothing", headline: "Nothing stood out.", unsure: [] })];
    say({ type: "gr.list", on: true, reports: two });
    same(all("#grCard .gr-open").length, 2, "every report is listed");
    same(all("#grCard").length, 1, "the list is shown once");
    say({ type: "gm.state", active: null, force: false, apps: [{ key: "k", name: "Chat app", category: "x", note: "", why: "big", cantReason: null, canClose: true, ticked: false }] });
    same(all("#grCard").length, 1, "the list stays after Game mode's own answer");
    all("#grCard .gr-open")[1].click();
    ok(!id("gameReport").hidden && id("grTitle").textContent === "Game B" && id("grUnsureBox").hidden, "Open shows that report, and hides the unsure part when there's nothing in it");
    ok(/Processor: 95%/.test(id("grNumbers").textContent), "the numbers are shown");
    id("grClose").click(); ok(id("gameReport").hidden, "Close closes it");
    all("#grCard .gr-open")[0].click(); id("grDelete").click();
    ok(!id("modal").hidden, "Delete asks first");
    id("mNo").click(); await tickNow(); ok(!sent.some(m => m.type === "gr.delete"), "saying no deletes nothing");
    all("#grCard .gr-open")[0].click(); id("grDelete").click(); id("mYes").click(); await tickNow();
    same(last("gr.delete"), { type: "gr.delete", id: "r1" }, "saying yes deletes just that report");
    id("grAll").click(); id("mYes").click(); await tickNow();
    same(last("gr.delete"), { type: "gr.delete", all: true }, "Delete all deletes them all after asking");
    // a report arriving while Game mode is busy closing apps leaves Game mode as it is
    say({ type: "gm.state", active: null, force: false, apps: [{ key: "k", name: "Chat app", category: "x", note: "", why: "big", cantReason: null, canClose: true, ticked: true }] });
    id("gmStart").click(); id("mYes").click(); await tickNow();
    const busyText = id("gmBody").innerHTML;
    say({ type: "gr.list", on: true, reports: two });
    same(id("gmBody").innerHTML, busyText, "a new report doesn't redraw Game mode while it's busy");
    say({ type: "gm.done", outcomes: [], active: null });
    // the note clicked while another box is open: the report doesn't pop up later out of nowhere
    open("overview");
    say({ type: "goto", view: "game", report: "r2" });
    confirmBox("Made-up box", "<p>x</p>", "OK");
    say({ type: "gr.list", on: true, reports: two });
    id("mNo").click(); await tickNow();
    say({ type: "gr.list", on: true, reports: two });
    ok(id("gameReport").hidden, "a report the note asked for opens only on the list right after it");
    // from the note by the clock
    open("overview");
    say({ type: "goto", view: "game", report: "r2" });
    ok(id("v-game").classList.contains("on"), "the note opens Game mode");
    say({ type: "gr.list", on: true, reports: two });
    ok(!id("gameReport").hidden && id("grTitle").textContent === "Game B", "and opens that report");
    id("grClose").click();
    say({ type: "gr.list", on: true, reports: two });
    ok(id("gameReport").hidden, "it opens only once");
    say({ type: "goto", view: "game", report: "gone" }); say({ type: "gr.list", on: true, reports: two });
    ok(id("gameReport").hidden, "a report that's gone opens nothing");
    say({ type: "gr.list", on: true, reports: "nonsense" });
    ok(/10 minutes or more/.test(id("grCard").textContent), "a broken answer doesn't break the page");
    say({ type: "gr.list", on: true, reports: [report("x", { numbers: "nope", unsure: null })] });
    document.querySelector(".gr-open").click(); ok(!id("gameReport").hidden && id("grUnsureBox").hidden, "odd lists in a report don't break it");
    id("grClose").click();
    open("settings"); say({ ...settings("x"), afterGameOn: false });
    ok(id("seGame") && !id("seGame").checked, "Settings shows the switch as it is");
    flip(id("seGame"), true); await new Promise(r => setTimeout(r, 450));
    same(last("se.save")?.afterGameOn, true, "the switch is saved");
    ok(id("seBack") && !id("seBack").checked, "Back to normal by itself is off at first");
    flip(id("seBack"), true); await new Promise(r => setTimeout(r, 450));
    same(last("se.save")?.backAfterGameOn, true, "and its switch is saved"); say(settings("x"));   // every save gets an answer
  });
  await test("new at startup", async () => {
    const entry = (n, enabled = true) => ({ id: "UserRun|" + n, name: n, what: "x", why: "y", verdict: "Your choice", publisher: null, command: "C:\\Made up\\" + n + ".exe", enabled, allUsers: false });
    const items = [entry("Old App"), entry("Example App"), entry("Off App", false)];
    open("overview");
    const loads = () => sent.filter(m => m.type === "st.load").length, before = loads();
    say({ type: "goto", view: "startup" });
    ok(id("v-startup").classList.contains("on"), "the note opens the Startup screen");
    same(loads(), before + 1, "and reads the list again");
    say({ type: "st.list", items, newIds: ["UserRun|Example App"] });
    same(all("#stBody .nm").map(e => e.firstChild.textContent.trim()), ["Example App", "Old App", "Off App"], "new entries come first");
    same(all("#stBody .chip.new").length, 1, "only the new one is marked New");
    ok(/hasn't switched anything off/.test(id("stBody").textContent), "the screen says PitStop hasn't switched anything off");
    ok(all("#stBody .st-sw").every(b => b.checked === items.find(i => i.id === b.dataset.id).enabled), "nothing is switched by the page");
    open("overview"); say({ type: "goto", view: "startup" });
    same(loads(), before + 2, "a second note reads the list again too");
    say({ type: "st.list", items });
    same(all("#stBody .chip.new").length, 0, "an older answer without newIds marks nothing");
    ok(!/hasn't switched anything off/.test(id("stBody").textContent), "and has no new line");
    say({ type: "st.list", items, newIds: "nonsense" });
    same(all("#stBody .chip.new").length, 0, "a broken newIds marks nothing");
    say({ type: "st.list", items, newIds: items.map(i => i.id) });
    ok(/3 apps started with Windows/.test(id("stBody").textContent), "several new ones are counted");
    open("settings"); say(settings("x"));   // the answer to the save above
    say({ ...settings("x"), newStartupOn: false });
    ok(id("seNewStartup") && !id("seNewStartup").checked, "Settings shows the New at startup switch as it is");
    flip(id("seNewStartup"), true); await new Promise(r => setTimeout(r, 450));
    same(last("se.save")?.newStartupOn, true, "the switch is saved");
    say(settings("x")); say(settings("x"));
    ok(id("seNewStartup").checked, "it's on when an older answer doesn't say");
  });
  await test("scheduled tasks and Store apps at startup", async () => {
    const entry = (n, more = {}) => ({ id: "UserRun|" + n, name: n, what: "x", why: "y", verdict: "Your choice", publisher: null, command: "C:\\Made up\\" + n + ".exe", enabled: true, allUsers: false, ...more });
    const app = entry("Classic App");
    const task = entry("Made Up Updater", { id: "Task|\\Made Up Updater", type: "task", careful: "This looks like a security program. Switching it off can leave this PC less protected." });
    const admin = entry("System Thing", { id: "Task|\\System Thing", type: "task", canSwitch: false, cantWhy: "It runs for everyone on this PC, so it needs admin rights. PitStop leaves it alone." });
    const store = entry("Made Up Chat", { id: "StoreApp|MadeUp.Chat_1!Chat", type: "store", enabled: false, cantWhy: "Switched off by you in Windows Settings or Task Manager." });
    const policy = entry("Kept App", { id: "StoreApp|MadeUp.Kept_1!Kept", type: "store", canSwitch: false, cantWhy: "Your organization keeps this on." });
    const sw = k => all("#stBody .st-sw").find(e => e.dataset.id === k);
    open("startup");
    say({ type: "st.list", items: [app], newIds: [], reading: true });
    ok(/Still reading scheduled tasks/.test(id("stBody").textContent), "the old entries show first, with a reading line");
    flip(sw("UserRun|Classic App"), false);
    say({ type: "st.list", items: [app, task, admin, store, policy], newIds: [], reading: false, hidden: 37, slow: false });
    ok(!/Still reading/.test(id("stBody").textContent), "the reading line goes when the full list comes");
    same(last("st.load") !== undefined, true, "the list was asked for");
    ok(!sw("UserRun|Classic App").checked, "a switch flipped while reading stays flipped");
    ok(/1 to switch off/.test(id("stWhat").textContent), "and it's still counted");
    const chips = all("#stBody .chip").map(c => c.textContent);
    ok(chips.includes("Scheduled task") && chips.includes("Store app"), "tasks and Store apps are marked");
    ok(!chips.some(c => /needs admin/.test(c)), "the admin chip is only for Run list entries");
    const adminSw = sw("Task|\\System Thing");
    ok(adminSw.disabled, "a task that needs admin rights can't be switched");
    ok(/needs admin rights/.test(id("stBody").textContent), "and the reason is shown");
    flip(adminSw, false);
    ok(adminSw.checked && !/2 to switch off/.test(id("stWhat").textContent), "flipping it anyway does nothing");
    ok(sw("StoreApp|MadeUp.Kept_1!Kept").disabled, "a Store app held by an organization can't be switched");
    ok(!sw("StoreApp|MadeUp.Chat_1!Chat").disabled, "a Store app switched off in Settings can be switched back on");
    ok(/37 Windows tasks also run/.test(id("stBody").textContent), "Windows' own tasks are counted, not listed");
    flip(sw("Task|\\Made Up Updater"), false);
    id("stApply").click(); await tickNow();
    ok(/security program/.test(id("mBody").textContent), "a security program gets a plain warning before it's switched off");
    ok(!/admin rights<\/b>/.test(id("mBody").innerHTML), "no admin warning for tasks and Store apps");
    id("mYes").click(); await tickNow();
    same(last("st.set").ids.sort(), ["Task|\\Made Up Updater", "UserRun|Classic App"], "both are sent, nothing else");
    say({ type: "st.list", items: [app, task, admin, store, policy], newIds: [], reading: false, hidden: 37 });
    ok(!/Starts with Windows/.test(id("stBody").textContent) || /Changing startup apps/.test(id("stBody").textContent), "a list that arrives while changing doesn't hide the busy line");
    say({ type: "st.done", items: [{ ...app, enabled: false }, { ...task, enabled: false }, admin, store, policy], problems: [], hidden: 37, slow: true });
    ok(/took too long/.test(id("stBody").textContent), "running out of time is said plainly");
    say({ type: "st.list", items: [], reading: true });
    ok(/Reading the startup list/.test(id("stBody").textContent), "an empty list while reading says it's reading");
    say({ type: "st.list", items: [task], reading: false, hidden: "x", slow: "yes" });
    ok(!/Windows tasks also run|took too long/.test(id("stBody").textContent), "odd values don't show odd lines");
    say({ type: "st.list", items: [{ ...task, careful: { evil: 1 }, canSwitch: "no" }], reading: false });
    flip(document.querySelector(".st-sw"), false); id("stApply").click(); await tickNow();
    ok(!/object/.test(id("mBody").textContent), "a broken warning isn't shown"); id("mNo").click();
  });
  await test("what grew in storage", async () => {
    const lvl = (grew, more = {}) => ({ type: "sx.level", requested: "C:\\", path: "C:\\", size: "100 GB", bytes: 1, files: 1, partial: false, more: 0, app: null, entries: [], saved: true, grew, ...more });
    open("storage"); say({ type: "sx.drives", drives: [] }); sxOpen("C:\\");
    const card = () => document.querySelector(".sx-grew");
    say(lvl({ state: "first" }));
    ok(/first scan/.test(card().textContent), "the first scan says there's nothing to compare yet");
    say(lvl({ state: "otherDrive", since: "Tue 1 Dec, 6:00 PM" }));
    ok(/Can't tell/.test(card().textContent) && /different drive/.test(card().textContent), "another drive with the same letter is can't tell");
    say(lvl({ state: "compared", since: "Tue 1 Dec, 6:00 PM", total: null, small: 3, smallText: "100 MB",
      items: [{ path: "C:\\Games", name: "Games", kind: "grew", now: "14 GB", before: "10 GB", change: "4 GB" },
              { path: "C:\\Racing", name: "Racing", kind: "moved", movedFrom: "C:\\Games\\Old Racer", now: "20 GB" },
              { path: "C:\\Windows", name: "Windows", kind: "cantTell", now: "25 GB" },
              { path: "C:\\Evil", name: "Evil", kind: "<img src=x>", now: "1 GB" }] }));
    const t = card().textContent;
    ok(/Tue 1 Dec, 6:00 PM/.test(t), "the date of the scan it compares with is shown");
    ok(/grew by 4 GB/.test(t), "growth is shown with how much");
    ok(/moved or renamed/.test(t) && /not growth/.test(t), "a moved folder isn't called growth");
    ok(/Windows/.test(t) && /can't tell/.test(t), "a folder not measured fully is can't tell");
    ok(/Can't tell how much the whole drive changed/.test(t), "a drive not measured fully has no total");
    same(all(".sx-grew .sxg-row").length, 3, "an unknown kind isn't shown");
    ok(/smaller than 100 MB are left out \(3 folders\)/.test(t), "small changes are left out and counted");
    ok(!card().querySelector("button.danger, .sx-delete") && all(".sx-grew button").every(b => /Open|Delete saved/.test(b.textContent)), "it only shows: no delete button for folders");
    say(lvl({ state: "compared", since: "x", total: { up: false, same: true, text: "1 MB" }, items: [], small: 0, smallText: "100 MB" }));
    ok(/about the same/.test(card().textContent) && /No folder grew/.test(card().textContent), "nothing grew is said plainly");
    say(lvl(null, { saved: false })); ok(!card() && !document.querySelector(".sx-forget"), "no card and no delete link when nothing is saved");
    say(lvl("nonsense")); ok(!card(), "a broken answer shows nothing");
    say(lvl({ state: "first" }));
    document.querySelector(".sx-forget").click(); await tickNow();
    ok(/Delete saved folder sizes/.test(id("mBody").closest(".modal, .box, body").textContent), "deleting asks first");
    id("mYes").click(); await tickNow();
    ok(last("sx.forget") !== undefined, "the delete is sent");
    say({ type: "sx.forgot", ok: true });
    ok(!card() && !document.querySelector(".sx-forget"), "after deleting, the card and the link go");
    open("settings"); say(settings("x")); say({ ...settings("x"), storageSaved: true });
    ok(!id("seForgetSizes").disabled, "Settings has a button to delete the saved sizes");
    id("seForgetSizes").click(); await tickNow(); id("mYes").click(); await tickNow();
    say({ type: "sx.forgot", ok: true });
    ok(id("seForgetSizes").disabled && /Nothing saved/.test(id("seForgetSizes").textContent), "the button says nothing is saved after deleting");
    say({ ...settings("x") }); ok(id("seForgetSizes").disabled, "an older answer shows nothing saved");
  });
  await test("new version note", async () => {
    open("settings"); say(settings("x"));
    const row = () => id("seVersion")?.closest(".setrow");
    ok(id("seVersion") && !id("seVersion").checked, "the new version note is off when the answer doesn't say");
    const t = squash(row().textContent);
    ok(t.includes("PitStop asks GitHub for the newest version number. GitHub sees your internet address, like any website does. Nothing about your PC is sent."), "the switch says plainly what happens", t);
    ok(/never downloads or installs anything/.test(t), "and that nothing is downloaded or installed");
    ok(!/never sends anything online/.test(id("seBody").textContent), "About no longer says nothing is ever sent");
    ok(!id("seReleases"), "no releases button while it's off");
    say({ ...settings("x"), version: "0.6.0", versionCheckOn: false, newestVersion: "0.7.0" });
    ok(!id("seReleases"), "a newer version isn't shown while the switch is off");
    flip(id("seVersion"), true); await new Promise(r => setTimeout(r, 450));
    same(last("se.save")?.versionCheckOn, true, "switching it on is saved");
    say({ ...settings("x"), version: "0.6.0" }); say({ ...settings("x"), version: "0.6.0", versionCheckOn: true, newestVersion: "0.10.0" });
    ok(id("seVersion").checked, "the switch shows it's on");
    ok(id("seReleases") && /PitStop 0\.10\.0 is out/.test(id("seBody").textContent) && /You have 0\.6\.0/.test(id("seBody").textContent), "the newer version and this one are shown");
    const before = sent.length;
    id("seReleases").click(); await tickNow();
    same(sent.slice(before).map(m => m.type), ["ver.open"], "the button only asks PitStop to open its own page");
    same(Object.keys(last("ver.open")).sort(), ["type"], "the page sends no address");
    for (const bad of ["<img src=x onerror=alert(1)>", "0.7.0<b>", "https://example.invalid/0.7.0", "0.7", 7, null, { toString: "0.7.0" }]) {
      say({ ...settings("x"), version: "0.6.0", versionCheckOn: true, newestVersion: bad });
      ok(!id("seReleases") && !document.querySelector("#seBody img, #seBody b b"), `an odd version from PitStop is never shown: ${JSON.stringify(bad)}`);
    }
    say({ ...settings("x"), version: "<i>x</i>", versionCheckOn: true, newestVersion: "0.7.0" });
    ok(!document.querySelector("#seBody i") && /You have an older version/.test(id("seBody").textContent), "an odd own version is never shown either");
    say({ type: "goto", view: "settings" });
    ok(id("v-settings").classList.contains("on") && last("se.load") !== undefined, "a click on the note opens Settings and reads it again");
    flip(id("seVersion"), false); await new Promise(r => setTimeout(r, 450));
    same(last("se.save")?.versionCheckOn, false, "switching it off is saved");
  });
  await test("check now", async () => {
    open("settings"); say(settings("x")); say({ ...settings("x"), version: "0.7.0" });   // the first one answers the last save above
    const said = () => id("seVerSaid").textContent;
    ok(id("seCheckNow") && !id("seCheckNow").disabled && said() === "" && !id("seReleases"), "Check now is there with the note off, and nothing is claimed yet");
    const before = sent.length;
    id("seCheckNow").click(); await tickNow();
    same(sent.slice(before), [{ type: "ver.check" }], "a press asks once and sends nothing else");
    ok(id("seCheckNow").disabled && /Asking/.test(said()), "it can't be pressed again while it asks");
    say({ type: "ver.answer", kind: "newest", newest: null });
    ok(/You have the newest version/.test(said()) && !id("seCheckNow").disabled && !id("seReleases"), "the newest version is said plainly");
    id("seCheckNow").click(); say({ type: "ver.answer", kind: "newer", newest: "0.10.0" });
    ok(id("seReleases") && /PitStop 0\.10\.0 is out.*You have 0\.7\.0/.test(squash(id("seVer").textContent)), "a newer version is shown with the note off");
    id("seReleases").click(); await tickNow();
    same(Object.keys(last("ver.open")).sort(), ["type"], "its button sends no address");
    id("seCheckNow").click(); say({ type: "ver.answer", kind: "unknown", newest: null });
    ok(/didn't give an answer/.test(said()) && !id("seReleases"), "no answer is said plainly, never as up to date");
    for (const bad of ["<img src=x onerror=alert(1)>", "0.10", null]) {
      id("seCheckNow").click(); say({ type: "ver.answer", kind: "newer", newest: bad });
      ok(!id("seReleases") && !document.querySelector("#seVer img") && /didn't give an answer/.test(said()), `an odd answer is never shown: ${JSON.stringify(bad)}`);
    }
    id("seCheckNow").click(); say({ type: "error", text: "x", op: "ver.check" });
    ok(!id("seCheckNow").disabled, "an error frees the button");
    say({ ...settings("x"), version: "0.7.0", versionCheckOn: true, newestVersion: "0.9.0" });
    id("seCheckNow").click(); say({ type: "ver.answer", kind: "newest", newest: null });
    ok(!id("seReleases"), "a fresh answer replaces an older find");
  });
  await test("menu by keyboard", async () => {
    const nav = document.querySelector('.nav[data-view="history"]'); nav.focus();
    nav.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", bubbles: true }));
    ok(document.activeElement === nav && id("v-history").classList.contains("on"), "the side menu works with the keyboard");
  });
  await test("promise", async () => {
    const t = squash(document.querySelector(".promise").textContent);
    ok(/Every change can be undone in History, except removing apps and Windows leftovers/.test(t), "the side panel says what can't be undone", t);
    ok(!/never deleted for good/.test(id("v-cleanup").querySelector(".sub").textContent), "Cleanup doesn't promise that Windows leftovers can come back");
  });

  same(pageErrors, [], "no errors in the page");
  const out = document.createElement("pre"); out.id = "results"; out.dataset.failed = failed; out.dataset.total = lines.length;
  out.textContent = "\n" + lines.join("\n") + "\n"; document.body.appendChild(out);
})();
