// PitStop click-through test (developer build only). Run by tools\ui-test.ps1, which prepares a dummy app,
// a made-up startup entry and made-up old files. This script only ever ticks those test items.
(async () => {
  const sleep = ms => new Promise(r => setTimeout(r, ms));
  const until = async (f, ms = 20000, what = "") => {
    const t = Date.now();
    while (Date.now() - t < ms) { try { if (f()) return; } catch { } await sleep(150); }
    throw new Error("timed out waiting for " + (what || f.toString()));
  };
  const log = text => chrome.webview.postMessage({ type: "test.log", text });
  let shotDone = false;
  chrome.webview.addEventListener("message", e => { if (e.data?.type === "test.shotDone") shotDone = true; });
  const shot = async name => { shotDone = false; chrome.webview.postMessage({ type: "test.shot", name }); await until(() => shotDone, 10000, "screenshot " + name); };
  const el = id => document.getElementById(id);
  const go = async view => { document.querySelector(`.nav[data-view=${view}]`).click(); await sleep(200); };
  const confirmNo = async name => { await until(() => !el("modal").hidden, 10000, "confirm box"); await sleep(250); if (name) await shot(name); el("mNo").click(); };
  const confirmYes = async name => { await until(() => !el("modal").hidden, 10000, "confirm box"); await sleep(250); if (name) await shot(name); el("mYes").click(); };
  const toastText = () => el("toast").hidden ? "" : el("toast").textContent;
  const waitToast = async () => { el("toast").hidden = true; await until(() => !el("toast").hidden, 60000, "result message"); return el("toast").textContent; };
  const tick = box => { if (!box.checked) { box.checked = true; box.dispatchEvent(new Event("change")); } };
  const untick = box => { if (box.checked) { box.checked = false; box.dispatchEvent(new Event("change")); } };

  try {
    await until(() => el("analyze").classList.contains("done"), 20000, "first reading");
    await sleep(1500);
    await shot("01-overview");

    // ---- Checkup: looks only. It changes nothing, and the settings buttons are never pressed here ----
    await go("checkup");
    await until(() => ck.items && !ck.running, 60000, "checkup results");
    await sleep(300);
    await shot("01b-checkup");
    log("checkup: " + ck.items.map(i => `${i.id}=${i.verdict}: ${i.found}`).join(" | "));
    const ids = ["refresh", "memory", "games", "space", "health", "power", "restart"];
    if (ck.items.map(i => i.id).sort().join() !== [...ids].sort().join()) throw new Error("checkup did not answer all 7 checks: " + ck.items.map(i => i.id).join(", "));
    const odd = ck.items.filter(i => !["good", "look", "unknown"].includes(i.verdict));
    if (odd.length) throw new Error("checkup gave a result that isn't Good, Worth a look or Can't tell: " + odd.map(i => i.id).join(", "));
    const slow = ck.items.filter(i => /too long|didn't ask again/.test(i.found));
    if (slow.length) throw new Error("Windows didn't answer in time for: " + slow.map(i => i.id).join(", "));
    const firstRun = ck.items;
    el("ckAgain").click();
    await until(() => ck.items !== firstRun && !ck.running, 60000, "checkup again");
    log("checkup again: " + ck.items.map(i => `${i.id}=${i.verdict}`).join(", "));

    // ---- Game mode: close only the dummy app, then Back to normal ----
    await go("game");
    await until(() => el("gmStart") || el("gmStop"), 30000, "game mode list");
    if (el("gmStop")) throw new Error("game mode was already on in the test data folder");
    await shot("02-game-suggested");
    document.querySelectorAll(".gm-tick").forEach(untick);
    const dummy = document.querySelector('.gm-tick[data-key="pitstopdummy"]');
    if (!dummy) throw new Error("the heavy dummy app was not suggested");
    tick(dummy);
    await sleep(200);
    el("gmStart").click();
    await confirmYes("03-game-confirm");
    await until(() => el("gmStop"), 30000, "game mode on");
    await sleep(300);
    await shot("04-game-on");
    log("game mode result: " + [...document.querySelectorAll(".outcomes li")].map(li => li.textContent).join(" | "));
    el("gmStop").click();
    await confirmYes();
    log("back to normal: " + await waitToast());
    await sleep(1500);
    await shot("05-game-back-to-normal");

    // ---- After-game reports: only the two made-up ones from the test data folder; no game is started ----
    await until(() => document.querySelectorAll("#grCard .gr-open").length === 2, 20000, "made-up after-game reports");
    document.querySelectorAll("#grCard .gr-open")[0].click();
    await until(() => !el("gameReport").hidden, 5000, "after-game report box");
    await sleep(250);
    await shot("05b-after-game-report");
    el("grDelete").click();
    await confirmYes("05c-after-game-delete-confirm");
    await until(() => document.querySelectorAll("#grCard .gr-open").length === 1, 10000, "one report deleted");
    log("after-game reports: one deleted, " + document.querySelectorAll("#grCard .gr-open").length + " left");

    // ---- Startup: switch off the made-up entry ----
    await go("startup");
    await until(() => document.querySelector(".st-sw"), 20000, "startup list");
    await until(() => !/Still reading/.test(el("stBody").textContent), 20000, "full startup list (scheduled tasks and Store apps)");
    // the made-up scheduled task (for this account only) is listed as a scheduled task; it's never switched here
    const task = [...document.querySelectorAll(".st-sw")].find(s => s.dataset.id === "Task|\\PitStopTest-UI-Task");
    if (task) {
      if (!/Scheduled task/.test(task.closest("li").textContent)) throw new Error("made-up scheduled task not marked as a scheduled task");
      if (task.closest(".st-new")) throw new Error("a scheduled task was marked New the first time after the update");
      task.closest("li").scrollIntoView(); await shot("06b-startup-task");
      log("scheduled tasks: made-up task listed, " + (/Windows tasks also run/.test(el("stBody").textContent) ? "Windows' own tasks counted" : "no Windows task count shown"));
    } else log("scheduled tasks: made-up task NOT listed (see the PowerShell log if it was skipped)");
    const sw = [...document.querySelectorAll(".st-sw")].find(s => s.dataset.id.startsWith("UserRun|PitStopTest-UI"));
    if (!sw) throw new Error("test startup entry not listed");
    // the made-up entry wasn't in the known list the test prepared: it's marked New, and nothing was switched off
    const newRows = [...document.querySelectorAll("#stBody .st-new")];
    if (!sw.closest(".st-new")) throw new Error("test startup entry not marked New");
    if (!sw.checked) throw new Error("the New entry was switched off by itself");
    log("new at startup: " + newRows.length + " entry marked New");
    await shot("06a-startup-new");
    sw.checked = false; sw.dispatchEvent(new Event("change"));
    await sleep(200);
    await shot("06-startup-pending");
    el("stApply").click();
    await confirmYes("07-startup-confirm");
    log("startup: " + await waitToast());
    await sleep(300);
    await shot("08-startup-done");

    // ---- Cleanup: scan, tick only the made-up old files, recycle ----
    await go("cleanup");   // scans by itself
    await sleep(400);
    await shot("09-cleanup-scanning");
    await until(() => !cl.scanning && (document.querySelector(".cl-one") || document.querySelector("#clPane .empty")), 180000, "scan results");
    await until(() => cl.sys && cl.apps, 60000, "Windows leftovers and apps");
    await sleep(300);
    document.querySelectorAll(".cl-more").forEach(b => b.click());
    await sleep(300);
    const mine = [...document.querySelectorAll(".cl-one")].filter(c => c.dataset.p.includes("PitStopUITest"));
    if (mine.length !== 3) throw new Error("expected 3 test files, found " + mine.length);
    for (const c of [...document.querySelectorAll(".cl-one")].filter(c => c.dataset.p.includes("PitStopUITest"))) tick(c), await sleep(50);
    await sleep(300);
    // put the test files at the top of the screenshot
    document.querySelector(".cl-one:checked")?.closest(".cat")?.scrollIntoView();
    await shot("10-cleanup-results");
    el("clGo").click();
    await confirmYes("11-cleanup-confirm");
    log("cleanup: " + await waitToast());

    // ---- Windows leftovers + apps: look, open the confirm boxes, then CANCEL (these are permanent) ----
    document.querySelector('#clTabs button[data-t="windows"]').click();
    await sleep(400);
    await shot("11b-windows-leftovers");
    const thumbs = document.querySelector('.sy-one[data-id="thumbnails"]');
    if (thumbs) { tick(thumbs); await sleep(200); el("syGo").click(); await confirmNo("11c-windows-confirm-cancelled"); untick(document.querySelector('.sy-one[data-id="thumbnails"]')); }
    document.querySelector('#clTabs button[data-t="apps"]').click();
    await sleep(400);
    await shot("11d-apps");
    const rm = document.querySelector(".ap-rm");
    if (rm) { rm.click(); await confirmNo("11e-app-remove-cancelled"); }
    log("leftovers/apps: looked, both confirm boxes cancelled");

    // ---- Storage: measure the smallest drive, then look inside its biggest folder ----
    await go("storage");
    await until(() => sx.drives.length, 20000, "drives");
    const small = [...sx.drives].sort((a, b) => (a.total - a.free) - (b.total - b.free))[0];
    sxOpen(small.name + "\\");
    await until(() => !sx.measuring && sx.level, 180000, "storage level");
    await shot("11f-storage-drive");
    // "What grew?": the test's own data folder starts empty, so the first scan has nothing to compare; a second scan compares
    if (!/first scan/.test(document.querySelector(".sx-grew")?.textContent || "")) throw new Error("What grew? didn't say first scan");
    el("sxRefresh").click();
    await until(() => !sx.measuring && sx.level && sx.level.grew && sx.level.grew.state === "compared", 180000, "second scan compared");
    await shot("11f2-storage-what-grew");
    log("what grew: " + document.querySelectorAll(".sx-grew .sxg-row").length + " folders listed after a second scan");
    document.querySelector(".sx-forget").click();
    await confirmYes("11f3-storage-forget-confirm");
    await until(() => !document.querySelector(".sx-forget"), 10000, "saved sizes deleted");
    const firstFolder = document.querySelector(".sxrow.folder");
    if (firstFolder) { firstFolder.click(); await until(() => !sx.measuring && sx.level && sx.level.path !== small.name + "\\", 60000, "inside folder"); await sleep(200); await shot("11g-storage-folder"); }
    log("storage: " + small.name + " measured, " + sx.level.size);

    // ---- One-click uninstall of the made-up test app, from Storage ----
    await until(() => cl.apps, 30000, "apps list");
    const testApp = cl.apps.all.find(a => a.name.startsWith("PitStop Test App"));
    if (!testApp || !testApp.location) throw new Error("test app not found or has no folder");
    const parent = testApp.location.replace(/\\[^\\]+$/, "");
    sxOpen(parent);
    await until(() => !sx.measuring && sx.level && document.querySelector(".sx-un"), 60000, "Uninstall button in Storage");
    await shot("11h-storage-uninstall-button");
    document.querySelector(".sx-un").click();
    await confirmYes("11i-uninstall-confirm");
    await shot("11j-uninstalling");
    await until(() => removing === null, 120000, "uninstall to finish");
    log("uninstall: " + el("toast").textContent);
    await until(() => !sx.measuring && sx.level && !document.querySelector(".sx-un"), 60000, "storage refreshed without the app");
    await shot("11k-after-uninstall");

    // ---- What the test app left behind: only its own three made-up things, then Undo everything puts them back ----
    await confirmYes("11l-leftovers-offer");
    await until(() => lf.scan && document.querySelector(".lf-one, .empty"), 60000, "leftovers");
    const ours = lf.scan.items.filter(i => /PitStop ?Test ?App/i.test(i.name) && /PitStop ?Test ?App/i.test(i.path) && !i.blocked);
    log("leftovers found: " + lf.scan.items.map(i => `${i.kind} ${i.name}${i.sure ? "" : " (not sure)"}${i.blocked ? " (can't be ticked)" : ""}`).join(", "));
    await shot("11m-leftovers");
    if (ours.length !== 3 || lf.scan.items.length !== 3) throw new Error("expected exactly the test app's 3 leftovers");
    document.querySelectorAll(".lf-one").forEach(b => { if (ours.some(i => i.id === b.dataset.id)) tick(b); });
    el("lfGo").click();
    await confirmYes("11n-leftovers-confirm");
    log("leftovers: " + await waitToast());
    await shot("11o-leftovers-done");

    // ---- History: undo everything ----
    await go("history");
    await until(() => document.querySelector(".hist"), 20000, "history list");
    await shot("12-history");
    el("hiUndoAll").click();
    await confirmYes("13-history-confirm");
    log("undo all: " + await waitToast());
    await sleep(300);
    await shot("14-history-undone");

    // ---- Settings ----
    await go("settings");
    await until(() => el("seWarn") && el("seGame"), 10000, "settings");
    await shot("15-settings");
    // the new version note starts off, and is never switched on here: this test must not ask the internet anything
    if (!el("seVersion") || el("seVersion").checked) throw new Error("the new version note should be there and off");
    if (!/Nothing about your PC is sent/.test(el("seVersion").closest(".setrow").textContent)) throw new Error("the new version switch should say what it sends");
    if (el("seReleases")) throw new Error("no releases button while the note is off");
    // the report is only looked at: pressing Copy would replace what's on the owner's clipboard
    el("seReport").click();
    await until(() => !el("report").hidden && el("rpText").value.length > 40, 20000, "test report");
    await shot("16-test-report");
    log("report:\n" + el("rpText").value);
    el("rpClose").click();
    log("ALL STEPS OK");
  } catch (e) {
    log("FAIL: " + e.message);
    try { await shot("zz-fail"); } catch { }
    // always put the test changes back, even after a failure
    try { el("modal").hidden = true; await go("history"); await sleep(800); el("hiUndoAll").click(); await confirmYes(); log("undo all after failure: " + await waitToast()); } catch (e2) { log("undo after failure failed: " + e2.message); }
  }
  chrome.webview.postMessage({ type: "test.quit" });
})();
