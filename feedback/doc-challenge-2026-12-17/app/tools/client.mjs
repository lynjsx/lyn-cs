import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
const out = (l, v) => console.log(l.padEnd(18), typeof v === "string" ? v : JSON.stringify(v));
try {
  const p = await newPage(b, "http://127.0.0.1:9270/client");
  const S = async () => out("sum", await p.eval("document.querySelector('#sum').textContent + ' | raw=' + document.querySelector('#rawtotal').textContent"));
  const L = async () => out("list", await p.eval("[...document.querySelectorAll('#list > li')].map(li=>li.dataset.id+':'+li.querySelector('.name, .edit')?.[li.querySelector('.edit')?'value':'textContent']+'['+[...li.querySelectorAll('.tags i')].map(i=>i.textContent.slice(1,-2)).join(',')+']').join(' ; ')"));
  await S(); await L();
  // validation
  await p.type("#dname", ""); await p.click("#add"); await sleep(150);
  out("errs empty", await p.eval("[...document.querySelectorAll('#errs li')].map(l=>l.textContent)"));
  await p.type("#dname", "ok"); await p.type("#dqty", "1.5"); await p.click("#add"); await sleep(150);
  out("errs qty1.5", await p.eval("[...document.querySelectorAll('#errs li')].map(l=>l.textContent)"));
  await p.type("#dqty", " 07"); await p.click("#add"); await sleep(150);
  out("errs qty 07", await p.eval("[...document.querySelectorAll('#errs li')].map(l=>l.textContent)"));
  await p.type("#dname", "<script>alert(1)</script>"); await p.type("#dqty", "2"); await p.click("#add"); await sleep(150);
  out("errs script", await p.eval("[...document.querySelectorAll('#errs li')].map(l=>l.textContent)"));
  await p.type("#dname", "<img src=x onerror=alert(1)>"); await p.type("#dqty", "2"); await p.type("#dprice", "0.7"); await p.click("#add"); await sleep(150);
  out("errs ok", await p.eval("[...document.querySelectorAll('#errs li')].map(l=>l.textContent)"));
  await S(); await L();
  out("img injected?", await p.eval("document.querySelectorAll('#list img').length"));
  // bulk parse
  await p.type("#bulk", "# comment\nAlpha;2;1.25;a|b||c\n\nbad line\nBeta; 3 ;0.1\nSTOP\nGamma;1;1");
  await p.click("#parse"); await sleep(200);
  out("parselog", await p.eval("document.querySelector('#parselog').textContent"));
  await S(); await L();
  // nested edits
  await p.click("#list > li[data-id='2'] .addtag"); await sleep(100);
  await p.click("#list > li[data-id='2'] .addtag"); await sleep(100);
  await p.click("#list > li[data-id='1'] .rmtag"); await sleep(100);
  await L();
  // reorder: move id 3 up twice
  await p.click("#list > li[data-id='3'] .up"); await sleep(100);
  await p.click("#list > li[data-id='3'] .up"); await sleep(100);
  await L();
  // edit
  await p.click("#list > li[data-id='2'] .edit-btn"); await sleep(100);
  await p.type("#list > li[data-id='2'] .edit", "Renamed & <ok>"); await sleep(50);
  await p.click("#list > li[data-id='2'] .save"); await sleep(100);
  await L();
  // search & sort
  await p.type("#search", "B"); await sleep(100); await L();
  await p.type("#search", ""); await p.eval("(()=>{const s=document.querySelector('#sortkey'); s.value='price'; s.dispatchEvent(new Event('change',{bubbles:true}))})()"); await sleep(100); await L();
  await p.click("#dir"); await sleep(100); await L();
  await p.eval("(()=>{const s=document.querySelector('#sortkey'); s.value='name'; s.dispatchEvent(new Event('change',{bubbles:true}))})()"); await sleep(100); await L();
  // remove
  await p.click("#list > li[data-id='1'] .rm"); await sleep(100); await S(); await L();
  // save to server
  await p.click("#save"); await sleep(800);
  out("order", await p.eval("document.querySelector('#order').textContent"));
  out("servermsg", await p.eval("document.querySelector('#servermsg').textContent"));
  out("logs", p.logs);
} finally { b.close(); }
