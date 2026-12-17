import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
try {
  const p = await newPage(b, "http://127.0.0.1:9270/probe/sum");
  const r = () => p.eval("document.querySelector('#total').textContent + ' / ' + document.querySelector('#totalStr').textContent");
  console.log("hydrated", await r());
  await p.click("#rm1"); await sleep(200);
  console.log("after rm1", await r());
} finally { b.close(); }
