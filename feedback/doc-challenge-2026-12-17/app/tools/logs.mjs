import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
try {
  const p = await newPage(b, process.argv[2]);
  await sleep(1000);
  console.log(JSON.stringify(p.logs, null, 1));
  console.log("scripts:", await p.eval("[...document.scripts].map(s=>(s.src||'inline')+':'+(s.type||'')+':'+s.textContent.length).join('\\n')"));
} finally { b.close(); }
