import { launch, newPage, sleep } from "./cdp.mjs";
const b = await launch(9279);
const st = async (p) => p.eval("JSON.stringify({url: location.pathname+location.search, h: document.querySelector('#stephdr')?.textContent, errs: [...document.querySelectorAll('#werrs li')].map(l=>l.textContent), msg: document.querySelector('#wmsg')?.textContent, done: document.querySelector('#done')?.textContent})");
try {
  const A = await newPage(b, "http://127.0.0.1:9270/wizard/1");
  const B = await newPage(b, "http://127.0.0.1:9270/wizard/1");
  console.log("A0", await st(A)); console.log("B0", await st(B));
  // A: invalid then valid step 1
  await A.click("#next"); await sleep(500); console.log("A empty", await st(A));
  await A.type("#name", "<script>alert('A')</script>"); await A.type("#email", "not-an-email"); await A.click("#next"); await sleep(500); console.log("A bad email", await st(A));
  await A.type("#email", "Ada@Example.COM"); await A.click("#next"); await sleep(1200); console.log("A step1 ok", await st(A));
  // B in parallel
  await B.type("#name", "Bob 👨‍👩‍👧"); await B.type("#email", "bob@example.com"); await B.click("#next"); await sleep(1200); console.log("B step1 ok", await st(B));
  // A step 2: free with 5 seats -> custom error; evil plan; age string
  await A.type("#age", "17"); await A.type("#seats", "5"); await A.click("#next"); await sleep(500); console.log("A age17", await st(A));
  await A.type("#age", "abc"); await A.click("#next"); await sleep(500); console.log("A age abc", await st(A));
  await A.type("#age", "30"); await A.click("#next"); await sleep(500); console.log("A free 5 seats", await st(A));
  await A.eval("(()=>{const s=document.querySelector('#plan'); s.value='evil'; s.dispatchEvent(new Event('change',{bubbles:true}))})()"); await A.click("#next"); await sleep(500); console.log("A evil", await st(A));
  await A.eval("(()=>{const s=document.querySelector('#plan'); s.value='team'; s.dispatchEvent(new Event('change',{bubbles:true}))})()"); await A.click("#next"); await sleep(1200); console.log("A step2 ok", await st(A));
  // rapid repeated clicks on step 3 submit without agree, then agree + 5 rapid clicks
  for (let i = 0; i < 5; i++) await A.click("#next");
  await sleep(800); console.log("A step3 no agree x5", await st(A));
  await A.eval("(()=>{const c=document.querySelector('#agree'); c.click();})()"); await sleep(100);
  for (let i = 0; i < 5; i++) await A.click("#next");
  await sleep(1500); console.log("A done", await st(A));
  // B back button / reload checks
  await B.goto(await B.eval("location.href.replace('/wizard/2','/wizard/3')")); console.log("B skip to 3", await st(B));
  console.log("logs A", JSON.stringify(A.logs)); console.log("logs B", JSON.stringify(B.logs));
} finally { b.close(); }
