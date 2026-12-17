import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
try {
  const p = await newPage(b, process.argv[2]);
  for (const e of process.argv.slice(3)) { try { console.log(e, "=>", JSON.stringify(await p.eval(e))); } catch (x) { console.log(e, "=> ERR", x.message); } }
} finally { b.close(); }
