import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
try {
  const p = await newPage(b, "http://127.0.0.1:9270/parity");
  const read = (cls) => p.eval(`Object.fromEntries([...document.querySelectorAll('td.${cls}')].map(td=>[td.dataset.k, td.textContent]))`);
  const ssrCli = await read("cli"), ssr = await read("ssr");
  await p.click("#inc"); await sleep(200); await p.click("#dec"); await sleep(300);
  const cli = await read("cli");
  await p.click("#rpc"); await sleep(800);
  const rpc = await read("rpc");
  console.log("h1:", await p.eval("document.querySelector('h1').textContent"));
  let diffs = 0;
  for (const k of Object.keys(ssr)) {
    const same = ssr[k] === cli[k] && ssr[k] === rpc[k] && ssrCli[k] === ssr[k];
    if (!same) { diffs++; console.log(`DIFF ${k}: ssr=${JSON.stringify(ssr[k])} ssr-derived=${JSON.stringify(ssrCli[k])} browser=${JSON.stringify(cli[k])} rpc=${JSON.stringify(rpc[k])}`); }
    else console.log(`same ${k}: ${JSON.stringify(ssr[k])}`);
  }
  console.log("diffs", diffs, "of", Object.keys(ssr).length);
  console.log("logs", JSON.stringify(p.logs));
} finally { b.close(); }
