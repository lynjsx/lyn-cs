import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
const B = "http://127.0.0.1:9271";
try {
  const p = await newPage(b, B + "/secret");
  console.log("redirected to", await p.eval("location.pathname + location.search"));
  await p.type("#email", "ada@example.com"); await p.type("#password", "wrong-pass"); await p.click("#signin"); await sleep(1500);
  console.log("bad pw:", await p.eval("(document.querySelector('#lerr')||{}).textContent + ' | ok=' + !!document.querySelector('#lok')"));
  await p.type("#password", "secret123"); await p.click("#signin"); await sleep(2500);
  console.log("good pw:", await p.eval("(document.querySelector('#lerr')||{}).textContent + ' | ok=' + (document.querySelector('#lok')||{}).textContent + ' | cont=' + (document.querySelector('#cont')||{}).getAttribute?.('href')"));
  console.log("document.cookie (HttpOnly expected => empty):", JSON.stringify(await p.eval("document.cookie")));
  await p.click("#cont"); await sleep(1500);
  console.log("after continue:", await p.eval("location.pathname + ' ' + (document.querySelector('#secret')||{}).textContent"));
  await p.click("#who"); await sleep(600); console.log("who:", await p.eval("document.querySelector('#r').textContent"));
  await p.click("#adm"); await sleep(600); console.log("adm:", await p.eval("document.querySelector('#r').textContent"));
  await p.goto(B + "/adminonly"); console.log("adminonly:", await p.eval("document.body.innerText.slice(0,80)"));
  // second browser context: Bob
  const q = await newPage(b, B + "/login?next=//evil.example/x");
  console.log("bob cont href:", await q.eval("1"));
  await q.type("#email", "bob@example.com"); await q.type("#password", "hunter22"); await q.click("#signin"); await sleep(2500);
  console.log("bob login:", await q.eval("(document.querySelector('#lok')||{}).textContent + ' href=' + (document.querySelector('#cont')||{getAttribute(){}}).getAttribute('href')"));
  console.log("logs", JSON.stringify(p.logs.filter(l => !l.text.includes("favicon")).slice(0, 6)));
} finally { b.close(); }
