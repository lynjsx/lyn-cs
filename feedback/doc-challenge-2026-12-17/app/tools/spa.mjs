import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
const B = process.env.BASE || "http://127.0.0.1:9270";
try {
  const p = await newPage(b, B + "/spa/a");
  await p.eval("window.__marker = 42");
  const s = async (l) => console.log(l.padEnd(14), JSON.stringify(await p.eval("({url: location.pathname+location.search, title: document.title, marker: window.__marker, cart: document.querySelector('#cartcount')?.textContent, path: document.querySelector('#path')?.textContent, toast: document.querySelector('#toast')?.textContent, activeA: document.querySelector('#toA')?.className, h1: document.querySelector('h1')?.textContent, list: [...document.querySelectorAll('#cartlist li')].map(l=>l.textContent)})")));
  await s("start");
  await p.click("#addA"); await p.click("#addA"); await sleep(200); await s("added 2");
  await p.click("#toB"); await sleep(1200); await s("link to B");
  await p.eval("history.back()"); await sleep(1200); await s("back");
  await p.click("#addA"); await sleep(200); await s("add again");
  await p.click("#goB"); await sleep(1200); await s("navigate B");
  await p.click("#clear"); await sleep(200); await s("clear");
  await p.eval("history.back()"); await sleep(1200); await s("back to A");
  await p.click("#shallow"); await sleep(500); await s("shallow");
  await p.click("#toMissing"); await sleep(1200); await s("missing");
  await p.eval("history.back()"); await sleep(1000);
  await p.click("#toSecret"); await sleep(1500); await s("secret");
  await p.eval("history.back()"); await sleep(1000);
  await p.click("#toBoom"); await sleep(1500); await s("boom");
  console.log("logs", JSON.stringify(p.logs.filter(l => !l.text.includes("favicon"))));
} finally { b.close(); }
