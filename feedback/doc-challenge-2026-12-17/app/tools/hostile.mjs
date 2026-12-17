import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
const X = `"'><script>alert(1)</script><!--<img src=x onerror=alert(2)>&amp;</title></style></textarea> \${x}{{x}}`;
try {
  const p = await newPage(b);
  await p.send("Page.addScriptToEvaluateOnNewDocument", { source: "window.__alerts=[]; window.alert=(m)=>window.__alerts.push(String(m)); window.confirm=window.alert; window.prompt=window.alert;" });
  const q = new URLSearchParams({ x: X, u: "https://ok.example/" }).toString();
  await p.goto("http://127.0.0.1:9270/hostile?" + q);
  const snap = async (l) => console.log(l, JSON.stringify(await p.eval(`({alerts: __alerts, title: document.title, text: document.querySelector('#text').textContent===${JSON.stringify(X)}, live: document.querySelector('#live').textContent, got: document.querySelector('#got').textContent, livelink: document.querySelector('#livelink').getAttribute('href'), bag: [...document.querySelectorAll('#bag li')].length, imgs: document.querySelectorAll('section img').length, scripts: document.querySelectorAll('section script').length})`)));
  await snap("hydrated");
  await p.type("#inp", "<img src=x onerror=alert('typed')><svg onload=alert('svg')>"); await sleep(100);
  await p.click("#echo"); await sleep(500); await snap("after echo");
  for (const u of ["javascript:alert('url')", " javascript:alert(1)", "data:text/html,<b>x", "data:image/png;base64,AA", "JAVASCRIPT:alert(1)", "java\nscript:alert(1)", "https://fine.example/"]) {
    await p.type("#urlinp", u); await sleep(80);
    console.log("url", JSON.stringify(u), "->", await p.eval("document.querySelector('#livelink').getAttribute('href')"));
  }
  await p.click("#livelink").catch(()=>{}); await sleep(300); await snap("after clicking link");
  console.log("logs", JSON.stringify(p.logs.filter(l => !l.text.includes("favicon"))));
} finally { b.close(); }
