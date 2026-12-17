import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
try {
  const A = await newPage(b, "http://127.0.0.1:9270/feed");
  const n0 = await A.eval("document.querySelectorAll('#feed li').length");
  await A.type("#text", "self-update check"); await A.click("#post");
  const t0 = Date.now();
  try { await A.waitFor(`document.querySelectorAll('#feed li').length > ${n0}`, 20000); console.log("A saw own post after", Date.now() - t0, "ms"); } catch { console.log("A did NOT see own post within 20s"); }
} finally { b.close(); }
