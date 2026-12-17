import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
try {
  const p = await newPage(b, "http://127.0.0.1:9270/probe/num");
  const r = () => p.eval("['x','xs','xi','big'].map(i=>i+'='+document.getElementById(i).textContent).join(' ')+' title='+document.getElementById('attr').title");
  console.log("hydrated ", await r());
  for (const b of ["set", "set2", "set3"]) { await p.click("#" + b); await sleep(150); console.log("after", b.padEnd(4), await r()); }
} finally { b.close(); }
