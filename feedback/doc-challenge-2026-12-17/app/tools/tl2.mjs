import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
try {
  for (const btn of ["b", "c", "d"]) {
    const p = await newPage(b, "http://127.0.0.1:9270/probe/typedlocal2");
    await p.click("#" + btn).catch(e => console.log("click err", e.message)); await sleep(400);
    console.log(btn, JSON.stringify(await p.eval("document.querySelector('#o').textContent")), JSON.stringify(p.logs.filter(l => !l.text.includes("favicon")).map(l => l.text.split("\n")[0])));
    p.close();
  }
} finally { b.close(); }
