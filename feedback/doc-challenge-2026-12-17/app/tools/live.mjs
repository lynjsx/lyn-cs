import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
try {
  const A = await newPage(b, "http://127.0.0.1:9270/feed");
  const B = await newPage(b, "http://127.0.0.1:9270/feed");
  const reqs = []; B.listeners.push((m) => { if (m.method === "Network.requestWillBeSent" && m.params.request.url.includes("/_lyn/")) reqs.push(m.params.request.method + " " + m.params.request.url.replace("http://127.0.0.1:9270", "")); });
  const cnt = (p) => p.eval("document.querySelector('#fcount').textContent + ' | ' + [...document.querySelectorAll('#feed li')].slice(0,3).map(l=>l.textContent).join(' / ')");
  console.log("A", await cnt(A)); console.log("B", await cnt(B));
  await A.type("#author", "Alice"); await A.type("#text", "hello <b>world</b> 👋"); await A.click("#post");
  const t0 = Date.now();
  try { await B.waitFor("document.querySelectorAll('#feed li').length >= 1", 15000); console.log("B got update after", Date.now() - t0, "ms"); } catch (e) { console.log("B no update in 15s"); }
  console.log("A", await cnt(A)); console.log("B", await cnt(B));
  // burst: A posts 20 quickly
  for (let i = 0; i < 20; i++) { await A.type("#text", "msg " + i); await A.click("#post"); }
  await sleep(4000);
  console.log("A", await cnt(A)); console.log("B", await cnt(B));
  console.log("B live reqs", reqs.slice(0, 12).join("\n  "), "\n  total", reqs.length);
  console.log("logs A", JSON.stringify(A.logs.filter(l => !l.text.includes("favicon")))); console.log("logs B", JSON.stringify(B.logs.filter(l => !l.text.includes("favicon"))));
} finally { b.close(); }
