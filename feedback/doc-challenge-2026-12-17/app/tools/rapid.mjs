import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
try {
  const p = await newPage(b, "http://127.0.0.1:9270/rapid");
  for (let i = 0; i < 10; i++) { await p.click("#go"); await sleep(15); }
  await sleep(2500);
  console.log("rapid:", await p.eval("document.querySelector('#out').textContent"));
  const c = await newPage(b);
  const t0 = Date.now(); await c.goto("http://127.0.0.1:9270/ctable"); console.log("ctable load+hydrate ms", Date.now() - t0, await c.eval("document.querySelector('#ct').textContent"));
  let t = Date.now(); await c.type("#q", "z"); await c.waitFor("document.querySelector('#ct').textContent.startsWith('1250')"); console.log("filter 'z' ms", Date.now() - t, await c.eval("document.querySelector('#ct').textContent"));
  t = Date.now(); await c.type("#q", ""); await c.click("#sscore"); await sleep(50); await c.waitFor("document.querySelector('#ct').textContent.startsWith('10000')"); console.log("sort score ms", Date.now() - t, await c.eval("[...document.querySelectorAll('tbody tr')].slice(0,3).map(r=>r.textContent).join(' | ')"));
  t = Date.now(); for (let i = 0; i < 20; i++) await c.click("#next"); await sleep(100); console.log("20 pages ms", Date.now() - t, await c.eval("document.querySelector('#ct').textContent"));
  console.log("logs", JSON.stringify([...p.logs, ...c.logs].filter(l => !l.text.includes("favicon"))));
} finally { b.close(); }
