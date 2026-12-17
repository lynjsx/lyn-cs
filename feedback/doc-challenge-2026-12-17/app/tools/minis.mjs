import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
try {
  for (const path of ["forloop", "typedlocal", "crossfile", "callstatus"]) {
    const p = await newPage(b, "http://127.0.0.1:9270/probe/" + path);
    await p.click("#b"); await sleep(600);
    console.log(path.padEnd(11), JSON.stringify(await p.eval("document.querySelector('#o').textContent")), JSON.stringify(p.logs.filter(l => !l.text.includes("favicon")).map(l => l.text.split("\n")[0])));
    p.close();
  }
} finally { b.close(); }
