// Stands in for PitStop (C#) so the real page can run in a plain browser. Nothing here can touch the PC:
// messages from the page are only written down in "sent", and "say" plays an answer back to the page.
"use strict";
const sent = [], listeners = [];
Object.defineProperty(window, "chrome", { configurable: true, value: { webview: {
  postMessage: m => sent.push(JSON.parse(JSON.stringify(m))),
  addEventListener: (type, f) => { if (type === "message") listeners.push(f); },
} } });
const say = m => listeners.forEach(f => f({ data: JSON.parse(JSON.stringify(m)) }));
const pageErrors = [];
window.addEventListener("error", e => pageErrors.push(e.message));
window.addEventListener("unhandledrejection", e => pageErrors.push(String(e.reason)));
