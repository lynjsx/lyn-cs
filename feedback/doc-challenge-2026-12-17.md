# Lyn C# (lyn-cs): docs-only challenge, 2026-12-17

## 1. Summary

I built one app (`feedback/doc-challenge-2026-12-17/app/`), scaffolded with `lyncs new` and written only from `docs/`, `README.md`, `llms.txt` and `SECURITY.md`. It has a heavy SSR page (9-level component nesting, a recursive tree of 1,981 nodes at depth 60, a 10-branch `else if` grade chain, 3-deep loops that skip items, and edge values), a server-side 10,000-row table with filter, sort and pagination, and a client-side 10,000-row table held in `state()`. For parsing it has CSV, a recursive-descent expression evaluator, markdown-lite, JSON depth and type probes, query strings and unicode, each reached through RPCs, `[Route]` endpoints and a multipart upload. On the client it has a nested-state order editor (records holding tag lists: add, remove, reorder, inline edit), client validation, browser-side parsing of bulk text, and a 58-expression server/browser parity page. For flows it has a 3-step wizard with server state in `LynCache`, a `live()` feed, uploads, login with `[Auth]`, `[Auth("admin")]` and `[RateLimit]` (through the documented "embed in a console app" path), safe redirects, 404 and error pages, SPA navigation with `context()`, and hostile-input pages. I drove the browser side with headless Chrome over the DevTools protocol (`tools/cdp.mjs`).

| Category | High | Medium | Low | Total |
| --- | --- | --- | --- | --- |
| Bug | 5 | 4 | 6 | 15 |
| Crash | 1 | 0 | 0 | 1 |
| Parity | 0 | 3 | 1 | 4 |
| Security | 0 | 0 | 0 | 0 |
| Perf | 0 | 0 | 0 | 0 |
| Doc gap | 0 | 2 | 4 | 6 |
| Doc wrong | 0 | 0 | 0 | 0 |
| **Total** | **6** | **9** | **11** | **26** |

**The 5 most important findings**

1. **DC-02 / DC-03 / DC-04 (Bug, High).** Ordinary C# in a browser handler (`for (int i = 0; ...)`, a typed local inside a `while` body, or a local named `s`) is emitted as invalid JavaScript. The resulting `SyntaxError` kills *every* handler of that component, and `lyncs check` still reports `OK`.
2. **DC-05 (Bug, High).** After SPA navigation, an island on the new page fails to hydrate with `the "blocks" runtime module is not on the page` when the first page did not need `blocks.js`. The page then stays static.
3. **DC-01 (Crash, High).** A recursive component about 1,000 levels deep overflows the stack and kills the whole server process for every user. 950 levels works, and plain C# recursion handles 10,000.
4. **DC-08 (Bug, High).** `[Route]` endpoints silently treat a malformed JSON body (truncated, trailing comma, a lone surrogate, nesting ≥64, trailing garbage, a BOM) as `{}` and answer `200`. Parameters fall back to their defaults or `null`.
5. **DC-14 / DC-15 (Parity, Medium).** Hydration immediately rewrites SSR text with browser-computed derived values (`1E+17` becomes `100000000000000000`, `3` becomes `3.5`). Raw doubles re-render in the browser at about 14 significant digits (`0.33333333333333`, `4.9`, `1.0E+21`), while SSR and `str()` give `0.3333333333333333`, `4.8999999999999995` and `1E+21`.

---

## 2. Findings

### DC-01: A recursive component about 1,000 levels deep kills the server process
- **Category / severity:** Crash, High
- **Doc reference:** not documented (no recursion or depth limit appears in `docs/limits.md`).
- **Reproduction:** `ui/components/Nest.lyncs` `TreeView` renders itself once per level through `map(kids, k => <TreeView node={(Dict)k!} depth={depth + 1} />)`. `ui/pages/render.lyncs` builds a spine of `depth` nodes.
  ```
  curl "http://127.0.0.1:9270/render?depth=950&fan=1"   -> 200
  curl "http://127.0.0.1:9270/render?depth=1000&fan=1"  -> 000 (connection dropped)
  curl http://127.0.0.1:9270/_lyn/health                -> 000 (server gone)
  ```
  Server log:
  ```
  Stack overflow.
     at Lyn.Compiled.F_1_1_46862355.TreeView(...)
     at Lyn.Runtime.LynBase.renderComponent(System.String, ...)
     at Lyn.LynProject.RenderActiveComponent(System.String, ...)
     at Lyn.Runtime.LynBase.map[...]
  ...  Abort trap: 6
  ```
- **Expected vs actual:** I expected a deep tree (nested comments, org charts, a user-controlled depth) to render or to fail with a 500 for that request. Instead the `lyncs serve` process aborts and every user loses the server. For comparison, a plain recursive C# server function (`recurse(10000)`) returns `200`, so each component level costs many frames. The docs give no limit and no guidance.
- **Reproduced:** 2 times (first run at 1000, where later requests at 2000 and 4000 also failed because the server was dead; again at the end of the session). The bisect was 700 OK, 850 OK, 950 OK, 1000 crash.

### DC-02: A `for` loop in a browser handler is emitted verbatim (`for(int i ...)`), so the whole component dies
- **Category / severity:** Bug, High
- **Doc reference:** `docs/browser-stdlib.md:41` says `if / else if / else`, `try / catch` give "Full control flow inside event handlers". `docs/limits.md:16` names only "LINQ query expressions ... and `foreach` loops" as untranslated. `docs/cli.md:132` says `lyncs check` "Runs the complete compiler pipeline ... Exits `0` on success and `1` on any diagnostic".
- **Reproduction:** `ui/pages/probe/forloop.lyncs`
  ```csharp
  <button id="b" onClick={() => { int t = 0; for (int i = 1; i <= 3; i++) { t = t + i; } total = t; }}>sum 1..3</button>
  ```
  `lyncs check` prints `OK: 34 .lyncs files compiled cleanly`. The JS the browser receives:
  ```
  let pos = 0; for(int i = 0; i < __pe.cs.size(s.items); i++) { ... }
  ```
  Chrome console: `SyntaxError: Unexpected identifier 'i'`. Clicking does nothing and `#o` stays `"0"`.
- **Expected vs actual:** I expected the loop to be translated, or `lyncs check` to reject it. Instead the check passes and the whole `<script data-lyn-components>` block fails to parse, so **no** handler of the component works. On `/client` that included Add, Remove, Reorder and the form handlers, none of which contain a loop.
- **Reproduced:** 2 times (the `/client` page and the minimal probe).

### DC-03: A typed local inside a `while` (or `for`) body is not translated
- **Category / severity:** Bug, High
- **Doc reference:** same as DC-02. `docs/getting-started.md:238` describes handlers as "Compiled to minimal ES2020 JavaScript".
- **Reproduction:** `ui/pages/probe/typedlocal2.lyncs`
  ```csharp
  <button id="c" onClick={() => { int n = 0; while (n < 2) { string w2 = "w" + n; msg = w2; n = n + 1; } }}>while-block</button>
  ```
  Emitted: `let n = 0; while(n < 2) { string w2 = "w" + n; s.msg = w2; n = n + 1; };`. Console: `SyntaxError: Unexpected identifier 'w2'`. The *other* buttons in the same component (`if (true) { string word = ...}`, which is translated correctly to `let word`) also stop working:
  ```
  b "" ["SyntaxError: Unexpected identifier 'w2'"]
  c "" ["SyntaxError: Unexpected identifier 'w2'"]
  d "" ["SyntaxError: Unexpected identifier 'w2'"]
  ```
  Top-level typed locals (`int q = toInt(...)`) and typed locals inside `if` blocks are translated. Inside `while` and `for` bodies they are not. `var` works everywhere.
- **Expected vs actual:** I expected `let w2 = ...`. Instead the island is dead and `lyncs check` reports OK.
- **Reproduced:** 3 times (`/client` with `string line = ...` inside the `while`, then `typedlocal2` loaded fresh for each of its 3 buttons).

### DC-04: A handler local named `s` collides with the generated state parameter
- **Category / severity:** Bug, High
- **Doc reference:** not documented. The generated parameter names `(s, p, e)` appear only incidentally in `docs/components.md:269`.
- **Reproduction:** `ui/pages/probe/shadow.lyncs` and `probe/typedlocal.lyncs`
  ```csharp
  <button id="b1" onClick={() => { var s = "shadow-s"; msg = s; }}>var s</button>
  <button id="b2" onClick={() => { var label = "plain"; msg = label; }}>var label</button>
  ```
  Emitted: `fn: (s, p, e) => { let s = "shadow-s"; s.msg = s; }`. Console: `SyntaxError: Identifier 's' has already been declared`, and **both** buttons are dead (`b2 ""`). Inside a nested block (`if (true) { string s = "inner"; msg = s; }`) it emits `{ let s = "inner"; s.msg = s; }`. That raises no error, but the state update silently goes nowhere (`#o` stays `""`).
- **Expected vs actual:** I expected a single-letter C# local to work. Instead the whole component breaks (top level), or the update is silently lost (nested block). `lyncs check` reports OK.
- **Reproduced:** 3 times (typedlocal, shadow b1, shadow b2).

### DC-05: SPA navigation does not load runtime modules the new page needs, so its island never hydrates
- **Category / severity:** Bug, High
- **Doc reference:** `docs/pages.md:225`: "4. Hydrates any new islands on the target page." `README.md:43`: "Interactive components tree-shake only the exact ... runtime modules (`blocks`, `server`, ...) they actually use."
- **Reproduction:** `ui/pages/spa/{layout,a,b}.lyncs`. `/spa/a` loads `context.js hmr.js lyn.js nav.js`, and `/spa/b` (which renders `map(cart, ...)`) needs `blocks.js` as well. Open `/spa/a`, then click the `<a href="/spa/b?x=1">` link or `navigate("/spa/b?from=a")`.
  ```
  [Lyn] <SpaB> hydrating failed: Error: the "blocks" runtime module is not on the page
      at gt (http://127.0.0.1:9270/_lyn/assets/lyn.js?v=c7c3fd1a71:2:21236) ...
      at Object.C [as navigate] (http://127.0.0.1:9270/_lyn/assets/nav.js?...)
  ```
  The cart list on B shows the server's empty default instead of the 2 items held in `context("cart")`. Loading `/spa/b` directly has no error.
- **Expected vs actual:** I expected B's island to hydrate after SPA navigation. Instead it stays static, and context-driven content is wrong.
- **Reproduced:** 2 times (against `lyncs serve` and against the embedded host), each with both a link click and `navigate()`.

### DC-06: `Page.path` in a layout island does not update on SPA navigation
- **Category / severity:** Bug, Medium
- **Doc reference:** `docs/pages.md:292`: "Reading `Page.path` makes the component automatically re-evaluate on every SPA route change." The example given is `class={eq(Page.path, "/about") ? "active" : ""}`.
- **Reproduction:** `ui/pages/spa/layout.lyncs` renders `<span id="path">{Page.path}</span>` and `class={eq(Page.path, "/spa/a") ? "active" : ""}`.
  ```
  link to B   {"url":"/spa/b?x=1", ..., "path":"/spa/a","activeA":"active", "h1":"Page B from [] x=1"}
  navigate B  {"url":"/spa/b?from=a", ..., "path":"/spa/a","activeA":"active"}
  clear       {"url":"/spa/b?from=a", ..., "path":"/spa/b","activeA":""}      <- only after a context() change re-rendered the layout
  back to A   {"url":"/spa/a", ..., "path":"/spa/b","activeA":""}
  ```
- **Expected vs actual:** I expected the path and active class to follow the route. They stay stale until an unrelated state change re-renders the island.
- **Reproduced:** 2 times (serve and host).

### DC-07: A handler calling a public server function from another `.lyncs` file gives `ReferenceError` at runtime and passes `lyncs check`
- **Category / severity:** Bug, Medium
- **Doc reference:** `docs/components.md:35`: "Lowercase `public` method ... When called from a browser handler, Lyn exposes it as a CSRF-protected RPC". `docs/components.md:231` says "in the same `.lyncs` file" but nowhere says other files fail. `docs/cli.md:132` says check includes "cross-file component verification".
- **Reproduction:** `ui/api/shared.lyncs` has `public string sharedHello(string n) => "hello " + n;`. `ui/pages/probe/crossfile.lyncs` has `onClick={() => { msg = sharedHello("x"); }}`. `lyncs check` passes (Roslyn resolves it). Clicking gives:
  ```
  [Lyn] <CrossFile> click handler failed: ReferenceError: sharedHello is not defined
  ```
  The same happens with `[Auth] secretRpc()` from `ui/api/auth.lyncs` called on `/secret`. Calling the RPC directly with `curl` works.
- **Expected vs actual:** I expected either an RPC call or a compile error. I got a silent runtime failure.
- **Reproduced:** 2 times.

### DC-08: `[Route]` endpoints treat a malformed or too-deep JSON body as an empty object and answer 200
- **Category / severity:** Bug, High
- **Doc reference:** `docs/endpoints.md:105`: "`ServerRegistry.Coerce` strictly converts incoming JSON/query values ... and returns HTTP `400` if a client sends invalid data". `docs/endpoints.md:98`: JSON body fields are a binding source.
- **Reproduction:** `ui/api/parse.lyncs` has `[Route("/api/json","POST")] jsonEndpoint(LynRequest req)`, which returns `req.JsonMap()`.
  ```
  json ep '{"text": '            : 200 {"depth":1,"keys":[],"types":{},"echo":{}}
  json ep '{"text":"a",}'        : 200 {... "echo":{}}
  json ep "{'text':'a'}"         : 200 {... "echo":{}}
  json ep '[1,2]'                : 200 {... "echo":{}}
  json ep '{"text":"\ud800"}'    : 200 {... "echo":{}}      <- one lone surrogate drops the whole body
  json ep BOM + '{"text":"bom"}' : 200 {... "echo":{}}
  json ep '{"text":"a"} trailing': 200 {... "echo":{}}
  ep obj depth 63                : 200 {"depth":64, ... full echo}
  ep obj depth 64 .. 100000      : 200 {"depth":1,"keys":[],"types":{},"echo":{}}
  ```
  With named parameters: `POST /api/csv {"text":"a,b","junk":<70-deep object>}` gives `500 {"ok":false,"error":"Object reference not set to an instance of an object."}`, because `text` silently became `null`. An endpoint with `string priority = "medium"` would silently get its default instead.
- **Expected vs actual:** I expected `400` for a body that isn't valid JSON or is too deep. I got `200` and an empty map.
- **Reproduced:** 2 times for the depth case (two sweeps); each of the 8 malformed variants once.

### DC-09: The JSON depth limit is undocumented and RPC reports it misleadingly
- **Category / severity:** Doc gap, Low
- **Doc reference:** not documented (limits and endpoints docs cover body sizes only).
- **Reproduction:** `POST /_lyn/rpc {"fn":"jsonRpc","args":[{"x":[[[...64 deep...]]]}]}` and `{"fn":"unicodeInfo","args":["a\ud800b"]}`
  ```
  400 {"ok":false,"error":"Expected JSON {\"fn\": ..., \"args\": [...]}"}
  ```
- **Expected vs actual:** I expected a documented limit and an error that names depth or invalid unicode. The message suggests the envelope was wrong.
- **Reproduced:** 2 times (the depth sweep and the lone surrogate).

### DC-10: A `decimal` parameter from a JSON number goes through `double`
- **Category / severity:** Bug, Medium
- **Doc reference:** `docs/endpoints.md:111`: "`double` / `decimal` | Numbers or numeric strings (`"19.95"`)". `docs/limits.md:54` lists `decimal` as allowed.
- **Reproduction:** `public Dict numbers(long big, double d, decimal m, int i)` returns `m`.
  ```
  decimal json 1.10 : "m":1.1000000000000000888178419700
  decimal json 0.1  : "m":0.1000000000000000055511151231
  decimal json 19.95: "m":19.949999999999999289457264240
  decimal json 0.3  : "m":0.2999999999999999888977697537
  numbers big as str ("1.10"): "m":1.10      <- a string argument is exact
  ```
- **Expected vs actual:** I expected `1.10m`. I got binary-float noise in a money type.
- **Reproduced:** 5 values, 2 runs.

### DC-11: A missing or `null` argument for a non-nullable `string` RPC parameter gives 500 NullReferenceException
- **Category / severity:** Bug, Low
- **Doc reference:** `docs/components.md:271` ("Strict parameter type coercion ... fails cleanly with HTTP `400`"). `docs/endpoints.md:101` ("`null` for reference/nullable types (`string?`, `int?`)"; a missing `int` gives `400`).
- **Reproduction:** `parseCsv(string text)`
  ```
  csv missing : 500 {"ok":false,"error":"Object reference not set to an instance of an object.","ref":"9215a4dddda0"}
  csv null    : 500 {"ok":false,"error":"Object reference not set to an instance of an object.","ref":"9ad360248d5b"}
  numbers missing int: 400 {"ok":false,"error":"Missing required parameter 'i'"}
  ```
- **Expected vs actual:** I expected a parameter without a default to be required (`400`), as it is for `int`. Instead `null` is passed into a non-nullable `string`, which turns into a 500 (and in dev the exception text goes to the client).
- **Reproduced:** 3 times (missing, null, and a form body without the field).

### DC-12: An RPC with `"args": {…}` (an object) is accepted
- **Category / severity:** Bug, Low
- **Doc reference:** `docs/components.md:273` shows the envelope as `{ "fn": "...", "args": [...] }`.
- **Reproduction:** `{"fn":"echo","args":{"v":1}}` gives `200 {"ok":true,"result":null}`.
- **Expected vs actual:** I expected `400` like the other envelope errors. The function ran with `null`.
- **Reproduced:** 1 time.

### DC-13: Repeated query-string keys cannot be read
- **Category / severity:** Doc gap, Medium
- **Doc reference:** `docs/endpoints.md:100,128` (`req.Query()` is a `Dictionary<string, string>`). `docs/endpoints.md:114`: `List<T>` accepts "JSON arrays".
- **Reproduction:**
  ```
  GET /api/qs?tag=a&tag=b&tag=c&n=1&n=2
    {"raw":"tag=a&tag=b&tag=c&n=1&n=2&...","query":{"tag":"c","n":"2",...},"tag":"c","n":2}
  GET /api/qs-list?tag=a&tag=b   (qsList(List<string> tag))
    {"ok":false,"error":"Invalid parameter 'tag': cannot convert to List`1"}
  ```
- **Expected vs actual:** The docs don't say what happens. The last value silently wins, there is no documented multi-value accessor (only by parsing `req.QueryString` yourself), and the error leaks the CLR name ``List`1``.
- **Reproduced:** 2 times.

### DC-14: Hydration replaces SSR text with browser-computed derived values before any interaction
- **Category / severity:** Parity, Medium
- **Doc reference:** `docs/components.md:137`: derived locals are re-evaluated "whenever that state changes". `docs/browser-stdlib.md:52`: "identical semantics".
- **Reproduction:** `ui/pages/parity.lyncs`. The derived dict `res` renders in `td.cli`. The raw HTML from `curl` has `<td class="cli" data-k="big">1E+17</td>`. Right after load in Chrome, with no clicks, the same cell holds:
  ```
  DIFF big:    ssr="1E+17"   ssr-derived(after hydrate)="100000000000000000"
  DIFF intdiv: ssr="3"       ssr-derived="3.5"
  DIFF upper:  ssr="STRAßE"  ssr-derived="STRASSE"
  DIFF concat: ssr="aTrue"   ssr-derived="anulltrue"
  DIFF nested: ssr="System.Collections.Generic.List`1[System.Object]" ssr-derived="1,2,3"
  ```
  Same on `/probe/members` (`"😀".Length` shows SSR `2`, then `""` after hydration).
- **Expected vs actual:** I expected hydration to attach handlers without changing content. Instead the first paint is replaced by different text, causing visible flicker and content that search engines never see. The individual value differences are in `limits.md:80-88`, but not the fact that hydration rewrites SSR output on load.
- **Reproduced:** 3 times (three parity runs).

### DC-15: Raw `double` in JSX text and attributes renders at about 14 digits on browser updates
- **Category / severity:** Parity, Medium
- **Doc reference:** `docs/browser-stdlib.md:25` ("Values are written as C# writes them") and `:59` (`str(v)`: "numbers as .NET writes them (`1.5E-07`)"). `docs/limits.md:90`: "`str()` ... match the server".
- **Reproduction:** `ui/pages/probe/num.lyncs` has `<p id="x">{x}</p> <p id="xs">{str(x)}</p> <p id="attr" title={x}>`.
  ```
  after set2 (x = 1.0/3.0) x=0.33333333333333 xs=0.3333333333333333 title=0.33333333333333
  after set3 (x = 1e21)    x=1.0E+21          xs=1E+21              title=1.0E+21
  SSR of {1.0 / 3.0}|{1e21}: 0.3333333333333333|1E+21
  ```
  On `/probe/sum`, after removing an item, `{total}` shows `4.9` while `{str(total)}` shows `4.8999999999999995` (the server's `sum` also gives `4.8999999999999995`).
- **Expected vs actual:** I expected `{x}` to render like `str(x)` and like SSR. A cart total differs between first paint and the first update.
- **Reproduced:** 2 times (num probe and sum probe; also seen on `/client`).

### DC-16: `str()` of a list or dict differs between server and browser
- **Category / severity:** Parity, Medium
- **Doc reference:** `docs/browser-stdlib.md:52` ("identical semantics") and `:59`. `docs/limits.md:90` ("`str()` ... match the server").
- **Reproduction:** parity page
  ```
  nested  (str(list(1,2,3)))  server "System.Collections.Generic.List`1[System.Object]"  browser "1,2,3"
  strDict (str(dict("a",1)))  server "System.Collections.Generic.Dictionary`2[System.String,System.Object]"  browser "[object Object]"
  ```
- **Expected vs actual:** I expected the same string on both sides, or the difference listed in the limits table. The server leaks CLR type names.
- **Reproduced:** 3 times.

### DC-17: Smaller undocumented parity gaps
- **Category / severity:** Parity, Low
- **Doc reference:** `docs/browser-stdlib.md:40,52`. `docs/limits.md:78-88` lists only `upper("ß")` among casing differences.
- **Reproduction (parity and members pages):**
  ```
  lower("İSTANBUL")        server "İstanbul"   browser "i̇stanbul"
  "😀".Length (literal)     server "2"          browser ""   (s.Length on a variable works: 17 = 17)
  substring("a😀b", 1, 1)  server renders U+FFFD "�", browser keeps lone "\ud83d"
  round(-0.4)               server "-0"         browser "0"   (the documented -0 class, but via round())
  ```
- **Reproduced:** 3 times.

### DC-18: Runtime exceptions are not source-mapped to `.lyncs` lines
- **Category / severity:** Bug, Medium
- **Doc reference:** `docs/studio-lsp-testing.md:34`: "both Roslyn compile errors and runtime exceptions automatically map back to the original `.lyncs` filename, line number, column, and highlighted source code snippet". `docs/endpoints.md:163`: "logs a unique 12-character hex reference ID ... with `.lyncs` line mapping".
- **Reproduction:** `ui/pages/boom.lyncs` line 2 throws `InvalidOperationException`. The dev error page reads:
  ```
  InvalidOperationException: kaboom <script>alert(1)</script> secret=hunter2 GET /boom · ref a06db1d352f8
  Stack Trace (.lyncs Source-Mapped) CLR /_/src/Lyn.Cs/LynProject.cs:484 RenderActiveComponent CLR /_/src/Lyn.Cs/LynProject.cs:525 ...
  ```
  It shows no `boom.lyncs` frame. The RPC `parseCsv` (`FormatException` thrown in `src/Parsers.cs`) logs `[lyn] error ref=109fd6b22f57 POST /_lyn/rpc at /_/src/Lyn.Cs/Runtime/ServerRegistry.cs:304`, and the top frame is `BindAndInvoke`, with no user frame.
- **Expected vs actual:** I expected `boom.lyncs:2`. I got framework frames only.
- **Reproduced:** 3 times (host page, `lyncs serve` page, `lyncs serve` RPC).

### DC-19: Compile errors inside JSX report the `return (` line with a large column
- **Category / severity:** Bug, Low
- **Doc reference:** `llms.txt:11`: "`lyncs check` ... reports file:line:col". `docs/studio-lsp-testing.md:34`.
- **Reproduction:** In `render.lyncs` the error is on line 35 (`{nothing == null && <i>...</i>}`). Output:
  ```
  ui/pages/render.lyncs:24:1663: ... CS0019: Operator '&&' cannot be applied to operands of type 'bool' and 'LynNode'
  ```
  Also `client.lyncs:44:691` (error on line 128) and `spa/b.lyncs:4:467` (error on line 8). Errors outside JSX map correctly (for example `client.lyncs:38:117`).
- **Reproduced:** 3 times.

### DC-20: `call()` `.status` is `"success"`, not the HTTP status
- **Category / severity:** Bug, Low
- **Doc reference:** `docs/components.md:311`: "`req.status` | `int` | HTTP status code (`200`, `201`, `422`, etc.)"
- **Reproduction:** `ui/pages/probe/callstatus.lyncs`, where an endpoint returns `LynResponse.Json(..., status: 201)`, and `<p>status={c.status}</p>`.
  ```
  callstatus "status=success loading= error="
  ```
  The login page (copied from `docs/auth-and-middleware.md:178-214`) shows `Signed in! status success`.
- **Reproduced:** 2 times.

### DC-21: No documented way to run startup code under `lyncs serve`, and pages cannot read the request
- **Category / severity:** Doc gap, Medium
- **Doc reference:** `docs/auth-and-middleware.md:106` ("Startup Setup (`Program.cs` or Startup Hook)"). `docs/getting-started.md:388` (`bootstrap`: "Optional metadata reference to your startup configuration file"). `docs/getting-started.md:471-486` (embedding).
- **Reproduction:** Nothing in the docs explains how `lyncs serve` runs `app.Use(LynApp.SessionMiddleware(...))`, `LynAuth.RegisterUsers`, `LiveHub.Allow` or `LynStorage.Register`. The startup hook is never defined. Under plain `lyncs serve`, `LynAuth.Attempt` always gives `401 Invalid email or password` and `[Auth]` pages can never be opened. I had to write `host/Program.cs` (an `LynApp.FromDir` + `DevServer` console app referencing `src/Lyn.Cs/Lyn.Cs.csproj`), which then lost Studio and hot reload.

  Related: a page parameter `LynRequest req` is silently `null`:
  ```
  curl -H "Cookie: wiz=abc" /probe/req?q=1  ->  <p id="ssr">cookie= user= q=1
  ```
  An RPC *does* get `LynRequest` injected (`whoami()` gives `{"cookie":"abc","user":null,"ip":"127.0.0.1"}`), which is also undocumented. There is no server-side session store, so the wizard keeps its state in `LynCache` keyed by a URL id.
- **Reproduced:** 2 times.

### DC-22: C#-only JSX patterns for nested data are undocumented
- **Category / severity:** Doc gap, Low
- **Doc reference:** `docs/components.md:132-138`, `docs/context.md:44,60`, `docs/browser-stdlib.md:95`.
- **Reproduction:**
  ```
  client.lyncs:38:117: CS0411: The type arguments for method 'LynBase.any<T>(...)' cannot be inferred   // any(get(it,"tags"), ...)
  spa/b.lyncs:4:467:  CS0411: ... 'LynBase.map<T, R>(...)' cannot be inferred                          // var cart = context("cart", new List<Dict>()); map(cart, ...)
  render.lyncs:24:1663: CS0019: Operator '&&' cannot be applied to operands of type 'bool' and 'LynNode'
  ```
  Workarounds I found: `(List<object?>)get(it, "tags")`, `List<Dict> cart = context(...)`, and ternary `? <x/> : null`.
- **Expected vs actual:** The docs never show iterating a list nested in a `Dict` or a `context()` value, or say that `cond && <x/>` is not available.
- **Reproduced:** 3 times.

### DC-23: RPC 422 bodies have an extra `data` member
- **Category / severity:** Bug, Low
- **Doc reference:** `docs/components.md:272`: `{ "ok": false, "error": "...", "errors": { "title": "..." } }`
- **Reproduction:**
  ```
  RPC  : 422 {"ok":false,"error":"division by zero","errors":{"e":"division by zero"},"data":{"errors":{"e":"division by zero"}}}
  Route: 422 {"ok":false,"error":"Unterminated quoted field","errors":{"text":"Unterminated quoted field"}}
  ```
- **Reproduced:** 3 times.

### DC-24: An RPC `[RateLimit]` 429 has no `Retry-After`
- **Category / severity:** Doc gap, Low
- **Doc reference:** `docs/pages.md:264` (pages: "HTTP `429` with a `Retry-After` header"). `docs/auth-and-middleware.md:273` (works on RPCs).
- **Reproduction:** `[RateLimit(Max = 5, Per = 60)] public int limited()`: calls 6 and 7 return `429`, and the `Retry-After` header is `None`. `/limitedpage` returns `429` with `Retry-After: 60`.
- **Reproduced:** 2 times (calls 6 and 7).

### DC-25: A wrong HTTP method on a `[Route]` endpoint gives an HTML 404
- **Category / severity:** Doc gap, Low
- **Doc reference:** `docs/endpoints.md:217` ("The default HTTP method when omitted is `GET` only").
- **Reproduction:** `GET /api/csv` (declared POST) returns `404 <h1>404 Not Found</h1><p>No route matches <code>/api/csv</code></p>`. `GET /_lyn/rpc` returns `405 {"ok":false,"error":"Method not allowed"}`.
- **Expected vs actual:** For an API path I expected `405` with JSON, as the RPC endpoint gives.
- **Reproduced:** 1 time.

### DC-26: `List<Dict>` and `List<T>` accept `null` elements
- **Category / severity:** Bug, Low
- **Doc reference:** `docs/endpoints.md:114` ("every element recursively coerced to `T`").
- **Reproduction:** `saveOrder(List<Dict> items)` with `[null]` reaches the function (my validation returns `422 items.0.name ...`). With `[1,2]` it gives `400 expected object`.
- **Expected vs actual:** I expected `400` for a `null` element of a non-nullable `Dict`.
- **Reproduced:** 1 time.

---

## 3. What held up

- **Heavy SSR:** 9-level nested components with children, a 1,981-node recursive tree (depth 60), the 10-branch `else if` chain, nested ternaries, 3-deep `map`/`filter` with skips, and keyed lists. Edge values rendered as C# would: `9007199254740993`, `0.30000000000000004`, `-0`, `null` → empty, `true`/`false` → nothing, `NaN`, `Infinity`, empty lists.
- **10k-row server table:** 35–80 ms for 1.08 MB of HTML, with filter, sort and paging from typed query parameters. Bad input gives the documented 400 (`Invalid parameter 'per': expected int`, `'activeOnly': expected bool`).
- **10k rows in browser state:** SSR 24–33 ms (800 KB), load plus hydrate 520 ms, filter 23 ms, sort 69 ms. Paging is correct.
- **RPC coercion:** NaN, `1e999`, `2^63`, int overflow, bool for int, float for long and `"Infinity"` for double all give 400 as documented. `-0` is preserved. Integer-like keys and `__proto__` keep their insertion order across the RPC. 50-call batches work and 51 gives 400. Mixed per-call errors carry `_status`.
- **Unicode:** RTL, combining marks, ZWJ emoji, surrogate pairs and NUL round-trip byte-exact through RPC, query strings and SSR.
- **Limits:** 1 MiB JSON gives 413 and 1 MiB minus 100 passes. 1001 multipart parts give 413. Chunked requests give 501. Duplicate Content-Length gives 400. Over 64 KB of headers (a 70 KB URL) or 101 headers gives 431. A raw NUL in the path gives 400. Traversal and `/.env` give 404.
- **Escaping and URLs:** every text, attribute, `<title>`, `<meta>`, style-dict and state-JSON sink escaped hostile strings (`<` in state, no raw `<script>alert`). Typed `<img onerror>`/`<svg onload>` stayed text in the browser. `javascript:` (case, leading space, tab, newline, `\x01`), `vbscript:` and `data:text/html` were blocked on the server and in the browser. `data:image/*` was kept only on `src`. No dialogs fired.
- **CSRF:** a missing `X-Lyn-Rpc`, `Sec-Fetch-Site: cross-site` or a foreign `Origin` gives 403 on RPC and POST endpoints.
- **Auth (embedded host):** a guest is redirected to `/login?next=%2Fsecret` (also via SPA). A member gets 403 on `[Auth("admin")]` with `no-store`. Tampered cookies, revoked cookies after logout, and a session token sent as Bearer all give 401. The cookie is `HttpOnly; SameSite=Lax`. Page `[RateLimit]` gives 429 with `Retry-After: 60`.
- **Redirects:** match the table in `pages.md`: foreign hosts go to `/`, and `//evil`, `/\evil`, CRLF and `javascript:` give 400. `RedirectLocal` uses the fallback and `redirectExternal` is honoured.
- **Wizard:** 2 concurrent sessions stay isolated, 422 per-field errors arrive through `fieldErrors(ex)`, skipping ahead redirects back, an invalid step gives `notFound()`, a bad step type gives 400, and an XSS name is escaped on the summary page.
- **Client logic:** with `while`, `continue`, `break` and `var`, the nested-state editor works (add, remove, reorder, edit, tags), as do client validation, browser bulk parsing and keyed updates. Server and browser agree on 47 of the 58 parity expressions, including `round` midpoints, `formatNumber`, `sortBy` numeric awareness, ordinal `sort`, `toInt` clamping, `ceilDiv` and `sum`.
- **live():** another tab updated in about 1.4 s and the posting tab in 55–140 ms.
- **Uploads:** magic-byte checks (415 for a PNG or HTML named `.csv`), the size cap (413), and `SafeFilename()` dropping `../../`.
- **Production (`--prod`):** Studio and Admin give 404. Errors show `Reference: <code>…</code>` and `"Internal server error"`. Security headers are present and `hmr.js` is not emitted.
- **Perf:** 200 sequential RPCs took 417 ms (p50 0.6 ms). 200 concurrent RPCs (50 threads) took 167 ms with 200 unique counter values. An 815 KB CSV parsed in 79 ms and a 200 KB expression evaluated in 65 ms. Nothing was pathological apart from DC-01.

## 4. Not tested

- **HMR and hot reload:** outside the scope of the challenge (I edited files freely while the server ran).
- **Admin Console, RBAC permission objects, queue, scheduler, mail, microservices `--split`, Redis/Mercure, S3, ASP.NET Core adapter:** none were needed for the required flows, and some need external services.
- **`BrowserSession` and `LynAppTester`:** I used real Chrome instead.
- **SSE mode of `live()`:** the client used polling GETs (`/_lyn/live?channels=feed&since=N`), and I did not force SSE.
- **Upload progress (`call()` `.progress`):** the endpoint was tested with `curl` multipart, not through a browser file picker.
- **A 1 MB string through the browser:** tested over HTTP only (413 at 1 MiB, as documented).
- **Production with a short `LYN_APP_SECRET`:** not tested.

## 5. Environment

- macOS 26.7.1 (25G241), arm64
- .NET SDK 11.0.101 (`/opt/homebrew/bin/dotnet`); `lyncs version`: `lyn-cs 0.2.0 (.NET 11.0.1)`
- Node v24.11.0 (CDP driver only); Google Chrome 159.0.8154.60, headless
- Worktree commit `9c60fe7214aa0e4695c7eaf2afd040fc58e9521d` (branch `doc-challenge`)
- Servers: `lyncs serve` on 9270, embedded host (`app/host`) on 9271, `--prod` on 9272, Chrome DevTools on 9279. All were stopped at the end.
- Reproduce with `tools/srv.sh start 9270` (absolute paths inside), `node tools/<name>.mjs`, and `python3 tools/rpc.py`-based snippets (`BASE=http://127.0.0.1:9271` for the host). The host project reference is rewritten to `../../../../src/Lyn.Cs/Lyn.Cs.csproj` for this location.

## 6. Reading log

Framework files I opened, in order:

1. `README.md`
2. `llms.txt`
3. `docs/getting-started.md`
4. `docs/components.md`
5. `docs/browser-stdlib.md`
6. `docs/limits.md`
7. `docs/pages.md`
8. `docs/endpoints.md`
9. `docs/cli.md`
10. `docs/snippets.md`
11. `docs/live.md`
12. `docs/context.md`
13. `docs/auth-and-middleware.md`
14. `docs/README.md`
15. `SECURITY.md`
16. `docs/uploads-and-storage.md`
17. `docs/studio-lsp-testing.md`
18. `grep` across `docs/*.md` (for startup/bootstrap/session terms and, later, for line numbers to cite)
19. `docs/ui-components.md` (lines 1–120)
20. `docs/cache.md` (lines 1–80)

I also listed the top level of the worktree and `docs/`, ran the CLI (`lyncs version|new|check|list|serve`), built `src/Lyn.Cs.Cli` and (through my host project) `src/Lyn.Cs` as the docs instruct, and read only HTTP responses, the HTML and JS the browser received, server stdout/stderr, and Chrome console output.

**Rule slip:** while collecting environment details I ran `ls feedback` in the worktree, which listed the names of two existing files (`hardening-baseline.md`, `hardening-round2.md`). I did not open them. That was after all testing was finished.
