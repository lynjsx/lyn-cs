# Components, State & Server Functions

**What You'll Learn:** How `.lyncs` files combine C# and HTML-like JSX, how to build static components (0 bytes of JS) and interactive islands (`state()`, derived locals, `on*` event handlers, `onMount`, HTML5 Drag-and-Drop), how browser clicks call C# server functions via RPC without `async`/`await`, how to track external APIs and file uploads with `call()`, and how Lyn's built-in XSS protections keep your app safe.

You only need basic C# (variables, methods, `if`/`else`, lists, dictionaries) and basic HTML. You do not need to know React or a JavaScript framework. If you haven't created a project yet, start with [Getting Started, Config & `.env`](getting-started.md).

---

## Words Used in This Guide

| Term | Plain-English Meaning |
| --- | --- |
| **Component** | A capitalized C# method returning `LynNode` (e.g. `public LynNode TodoList()`). Rendered like an HTML tag: `<TodoList />`. |
| **JSX** | HTML-like markup written directly inside C# methods: `<p>Hello {name}</p>`. Lyn parses and compiles it into fast HTML rendering. |
| **Prop** | An input parameter passed to a component, written like an HTML attribute: `<Badge label="New" tone="ok" />`. |
| **State** | A variable created with `state(initialValue)`. When reassigned in an event handler, Lyn updates only the DOM nodes that depend on it. One that the component's body assigns is a derived local instead. |
| **Derived local** | A plain variable computed from state (`int doubled = count * 2;`). Recomputed automatically in the browser whenever its input state changes. |
| **Event handler** | A C# lambda attached to a camelCase event prop (`onClick={() => { ... }}`) that compiles to browser JavaScript. |
| **Server function (RPC)** | A lowercase `public` C# method called from an event handler. Runs on the .NET server; the browser posts to `/_lyn/rpc` and awaits the result automatically. |
| **Island** | Any interactive component on a page. Static components ship `0 bytes` of JS; only interactive islands ship JS and hydrate in the browser. |

---

## 1. Core Rules of `.lyncs` Files

Every `.lyncs` file is compiled into a generated `public sealed class ... : LynBase` inside namespace `Lyn.Compiled`. You do **not** write a `class` wrapper, and a [`namespace` line](#a-namespace-for-each-file) is optional — write top-level `using` lines, fields, attributes, server methods, and components directly.

Lyn automatically imports:
- `System`, `System.Collections`, `System.Collections.Generic`, `System.Linq`, `System.Threading.Tasks`
- `Lyn`, `Lyn.Admin`, `Lyn.Runtime`, `Lyn.Http`, `Lyn.Db`, `Lyn.Cache`, `Lyn.Queue`, `Lyn.Schedule`, `Lyn.Storage`, `Lyn.Mail`, `Lyn.Auth`, `Lyn.Events`, `Lyn.Service`, `Lyn.Env`, `Lyn.Json`
- `using Dict = System.Collections.Generic.Dictionary<string, object?>;`

Keep these naming rules in mind:
- **Capitalized method (`public LynNode Card(...)`)** = UI Component. Used as `<Card ... />`. Component names are global across `ui/`, so every component should have a unique name.
- **Lowercase `public` method (`public Dict saveTask(...)`)** = Server function (or `[Route]` HTTP endpoint). When called from a browser handler, Lyn exposes it as a CSRF-protected RPC on `POST /_lyn/rpc`. Server function names are global: a handler can call one from any `.lyncs` file of the project.
- **Lowercase `private` method (`private int computeTax(...)`)** = Private server helper. Calling a `private` method from a browser event handler is a **compile-time security error**.

---

## 2. Static Components (0 Bytes of JS) & JSX Rules

A component with no `state()`, `context()`, `live()`, `call()`, `Page.path`, or `on*` event handlers is completely **static**. It runs once on the server during SSR and sends **0 bytes** of component JavaScript to the browser.

```csharp
// ui/components/Badge.lyncs
public LynNode Badge(string label, string tone = "info") {
    return <span class={$"badge badge-{tone}"}>{label}</span>;
}
```

### JSX Rules in Five Minutes

1. **`{expr}` evaluates C#**: `{name}`, `{count * 2}`, `{formatNumber(price, 2)}`. Text values are **always HTML-escaped**.
2. **`null` and `bool` render nothing**: `{isAdmin ? <span>Admin</span> : null}` prints nothing when `isAdmin` is `false`. To display a boolean as text, write `{done ? "Yes" : "No"}`.
3. **Use C# interpolated strings `$"..."`** (never JS backtick literals): `class={$"btn btn-{tone}"}`.
4. **Boolean HTML attributes**: `disabled`, `checked`, `selected`, `readonly`, `required`, `multiple`, `hidden`, `open`, `autofocus`, and `novalidate` are omitted when `false` and emitted as bare attributes when `true` (`disabled={saving}`).
5. **JSX-friendly attribute aliases**: Both `class` / `className` and `for` / `htmlFor` work seamlessly.
6. **Style strings or dictionaries**: Write `style="color:#0f172a;padding:8px"` or `style={dict("backgroundColor", "#fff", "zIndex", 1300)}` (camelCase keys automatically convert to CSS kebab-case).
7. **Self-closing tags**: Void elements and childless components must self-close: `<br />`, `<input type="text" />`, `<Badge label="New" />`.
8. **Multi-line markup & Fragments**: Wrap multi-line JSX in `return ( ... );`. To return multiple sibling tags without an extra wrapper `<div>`, use a fragment: `<><h1>Title</h1><p>Body</p></>`.

---

## 3. Props, Children & Composing Components

Component props are ordinary C# method parameters. Parameters without a default are required; parameters with a default are optional.

To accept inner markup between opening and closing tags, add a `LynNode children` parameter (or `Dict props` and read `get(props, "children")`):

```csharp
// ui/components/Card.lyncs
public LynNode Card(string title, LynNode? children = null) {
    return (
        <section class="card">
            <h2>{title}</h2>
            <div>{children}</div>
        </section>
    );
}
```

Use `<Card>` and `<Badge>` from any page under `ui/pages/` with zero imports:

```csharp
// ui/pages/team.lyncs
public LynNode TeamPage() {
    Page.title("Our Team");
    var members = new List<Dict> {
        dict("name", "Ana", "role", "Admin"),
        dict("name", "Ben", "role", "Editor")
    };

    return (
        <Card title="Engineering Team">
            <ul>
                {map(members, m => (
                    <li key={get(m, "name")}>
                        {get(m, "name")} <Badge label={str(get(m, "role"))} tone={eq(get(m, "role"), "Admin") ? "ok" : "info"} />
                    </li>
                ))}
            </ul>
        </Card>
    );
}
```

---

## 4. Reactive `state()` & Derived Locals

To update the page in the browser without reloading, store changing values in `state(initialValue)` at the top level of your component:

```csharp
// ui/pages/counter.lyncs
public LynNode Counter(int start = 0) {
    int count = state(start);
    int doubled = count * 2;
    string label = count == 0 ? "Click to begin" : $"Current total: {count}";

    return (
        <section class="card">
            <h1>{label}</h1>
            <p>{count} x 2 = <strong>{doubled}</strong></p>
            <button onClick={() => { count = count + 1; }}>+1</button>
            <button onClick={() => { count = Math.Max(0, count - 1); }}>-1</button>
            <button onClick={() => { count = start; }}>Reset</button>
        </section>
    );
}
```

### Rules for `state()` and Derived Locals

- **Top-level only**: Declare `state(...)`, `context(...)`, `live(...)`, and `call(...)` directly inside the component body — never inside an `if`, `for`, or lambda.
- **JSON-serializable values**: State is embedded as JSON for hydration, so use `int`, `long`, `double`, `bool`, `string`, `null`, `List<T>`, and `Dict` (`Dictionary<string, object?>`). Never put a `DbConnection` or `Stream` in state.
- **Reassign to trigger updates**: Update state with assignment (`count = count + 1`, `items = concat(items, newItem)`, `item = withKey(item, "done", true)`). Never mutate a list in-place (`items.Add(...)`) inside a browser handler.
- **Derived locals update automatically**: a local that reads state (`doubled`, `label`), or that an `if`, `else` or `switch` on state assigns, is computed again in the browser whenever that state changes (see [Conditions: `if`](#conditions-if)). A value the browser can't follow, such as one a loop on state builds up, is a compile error where browser code reads it.
- **One place changes a variable**: event handlers change it, or the component's body computes it (see [State the Body Computes](#state-the-body-computes)).
- **Keyed rows keep their elements**: give list rows a `key={...}` (`<li key={get(item, "id")}>`) and a row that moves keeps its element, and the focus and caret of an input inside it, when the list is reordered.
- **Automatic server-local forwarding**: If a non-reactive server local (e.g. `int taxRate = LoadTaxRate();`) is referenced by browser code, Lyn automatically copies only that referenced variable into the island's props (`__pMap`). Unused server locals and parameters never leave the server, nor do values that only a branch the server ruled out reads.

### State the Body Computes

You may declare a computed value with `state(...)`, to show readers that it changes on the page:

```csharp
// ui/components/Level.lyncs
public LynNode Level() {
    int count = state(0);
    string level = state("low");
    if (count > 2) {
        level = "high";
    } else {
        level = "low";
    }
    return <button onClick={() => { count = count + 1; }}>{level} {count}</button>;
}
```

`level` starts at `"low"` and follows `count`. Because the body assigns it, it is a derived local and works exactly like `string level = "low";`. If nothing it reads is state, it is computed once, on the server.

The next state change would overwrite what a handler set, so assigning a variable in the body and in an event handler is a compile error: `state variable "level" is computed in the component body and also changed in an event handler`. Let handlers change one variable, and compute a second one from it. That also goes for a first value that depends on the visitor: write it into `state(...)` (`string tab = state(isAdmin ? "all" : "mine");`).

`context()`, `live()` and `call()` variables can't be computed by an `if` on state: change them in event handlers.

### Conditions: `if`

An `if` that reads state works the way it reads. Values assigned in its branches update in the browser, and so does the markup the component returns from them:

```csharp
// ui/pages/inbox.lyncs
private List<Dict> load_messages() => new() { dict("id", 1, "subject", "Hello", "body", "Lunch at noon?") };

public LynNode Inbox() {
    List<Dict> messages = state(load_messages());
    int open = state(-1);

    string label;
    if (messages.Count > 9) {
        label = "Lots of messages";
    } else if (messages.Count > 0) {
        label = $"{messages.Count} messages";
    } else {
        label = "No messages";
    }

    if (open >= 0) {
        return (
            <article>
                <button onClick={() => { open = -1; }}>Back</button>
                <p>{get(find(messages, m => eq(get(m, "id"), open)), "body")}</p>
            </article>
        );
    }
    return (
        <section>
            <h2>{label}</h2>
            <ul>{map(messages, m => <li key={get(m, "id")} onClick={() => { open = toInt(get(m, "id")); }}>{get(m, "subject")}</li>)}</ul>
        </section>
    );
}
```

The browser turns the branches into `?:`: `label` is computed from them, and when `open` changes, it renders the markup of the return that now applies. All of these work:

- `else if`, nested `if`s, branches without braces, and `return null;`.
- A value before the `if` or none (`string label;`), `+=` and `++` in a branch, and a value read between two of its assignments.
- Markup assigned in a branch (`LynNode panel = <p>...</p>;`), with its handlers.
- `switch` statements with constant `case`s that each end in `break`, `return` or `throw`.
- `return open ? <A/> : <B/>;` with HTML elements.

`Page.title()`, `Page.head()` and `Page.redirect()` follow the same paths: after `if (open >= 0) return ...;`, a title applies only while that return doesn't.

A component that returns in several places is interactive whichever return the server picks, also when only its parameters decide. Markup that state chooses between sits in a `<div style="display:contents">`, which takes no part in the page's layout.

#### Branches for Some Visitors Only

The server decides a condition that reads no state. The browser gets the answer, and the page carries nothing that only the other branch reads:

```csharp
// ui/components/Salaries.lyncs
private List<Dict> load_staff() => new() { dict("name", "Ann", "salary", 5100) };

public LynNode Salaries(bool isAdmin = false) {
    bool open = state(false);
    if (!isAdmin) {
        return <p onClick={() => { open = !open; }}>{open ? "Ask your manager for access." : "Not for you"}</p>;
    }
    List<Dict> rows = load_staff();
    if (open) {
        return <ul>{map(rows, r => <li key={get(r, "name")}>{get(r, "name")}: {get(r, "salary")}</li>)}</ul>;
    }
    return <button onClick={() => { open = true; }}>Show salaries</button>;
}
```

A visitor who isn't an admin gets no `rows`. The same goes for values assigned in branches (`if (isAdmin) label = secret;`), for the part of a condition that reads no state (`if (open && isAdmin)`, also when a local holds it), for `?:` and `&&` in markup, and for elements with `permission="..."`. Such a condition can use any C#, as it never runs in the browser. The server decides once, when it renders the page, also for a condition behind an `if` on state that the page doesn't show yet.

> **Security:** the code of every branch that the browser can render, with the text written in it, is in the page's JavaScript for every visitor. Keep a secret in a variable the server fills, never in the markup or code as a literal. An event handler gets every value its code reads, whatever its own `if`s say: put the condition around the element. Inside a lambda's `{ ... }` body, some values are sent regardless too (see [Limits](limits.md)).

#### What Can't Be Followed

The compiler reports each of these with its line, when browser code reads the value or the return depends on state:

- A value that a loop, a `try` or a `switch` on anything but constants changes depending on state, or that is changed in place (`rows.Add(x)`). Assign it with `=` in `if`/`else`, or compute it in one expression (`map`, `filter`, `sum`, `?:`).
- A `return` inside a loop, a `try` or such a `switch`, when what the component returns depends on state.
- A local computed by server code after a return that depends on state, when a later return reads it: the browser has no value for it when it switches to that markup. Compute it before that `if`. (After a return the server decides, like `if (!isAdmin)` above, it is fine.)
- `state()`, `context()`, `live()` or `call()` in a branch, or after a return that depends on state.
- A component (`<Badge />`) or `{children}` in markup the browser renders: the server renders those. Write the markup in place, or keep them in markup that stays and hide it: `<div hidden={!open}><Badge /></div>`. The same goes for `<html>`, `<head>` and `<body>`.
- An event handler that assigns to a value computed from state: change the state instead.
- Conditions that depend on each other in too many ways for the compiler to tell what the server may send (hundreds of them, each built on the ones before): compute some of them before the first `if` that reads state, or split the component.

### Props Are Fixed When the Page Renders

When the parent's state changes, a child component doesn't get a new value: `<Badge label={"n" + count} />` shows the first `count` until the page is loaded again. Share a value that changes with `context()`, give the child state of its own, or write its markup in the parent.

### Nested Data in JSX (Lists Inside a `Dict`, Typed `context()`, Conditional Elements)

JSX expressions are C# on the server, so a value read with `get(...)` is an `object?`: helpers such as `map` and `any` can't tell what it holds, and Roslyn reports `CS0411: The type arguments for method 'LynBase.map<T, R>(...)' cannot be inferred`. Tell it the type, and use `?:` (not `&&`) to show an element or nothing:

```csharp
// ui/components/OrderCard.lyncs (tested in tests/Lyn.Cs.Tests/DocChallengeTests.cs)
public LynNode OrderCard(Dict order) {
    var tags = (List<object?>?)get(order, "tags") ?? new List<object?>();   // a list inside a Dict
    List<Dict> cart = context("cart", new List<Dict>());                   // a typed context() value
    int picked = state(0);
    return (
        <article>
            <h3>{get(order, "title")}</h3>
            <ul>{map(tags, t => <li>{t}</li>)}</ul>
            {any(tags, t => eq(t, "urgent")) ? <strong>Urgent</strong> : null}
            <p>{size(cart)} in the cart, {picked} picked</p>
            <button onClick={() => { picked = picked + 1; }}>Pick</button>
        </article>
    );
}
```

- `(List<object?>)get(row, "tags")`, `(Dict)get(row, "address")!` and `List<Dict> rows = context(...)` give the server its type; in the browser a cast does nothing.
- `cond && <p>...</p>` doesn't compile in C# (`CS0019: Operator '&&' cannot be applied to operands of type 'bool' and 'LynNode'`): write `cond ? <p>...</p> : null`.

---

## 5. Event Handlers, `onMount` & HTML5 Drag-and-Drop

Attach camelCase event props (`onClick`, `onInput`, `onChange`, `onSubmit`, `onKeyDown`, `onKeyUp`, `onFocus`, `onBlur`, `onScroll`, `onDragStart`, `onDragOver`, `onDrop`, `onDragEnd`) to any HTML element:

```csharp
// ui/pages/todo.lyncs
public LynNode TodoApp() {
    var items = state(new List<Dict> {
        dict("id", 1, "text", "Read components guide", "done", false)
    });
    string draft = state("");
    int nextId = state(2);

    int remaining = count(items, it => !truthy(get(it, "done")));

    return (
        <section class="card">
            <h1>Tasks ({remaining} left)</h1>
            <form onSubmit={e => {
                e.preventDefault();
                string clean = trim(draft);
                if (size(clean) > 0) {
                    items = concat(items, dict("id", nextId, "text", clean, "done", false));
                    nextId = nextId + 1;
                    draft = "";
                }
            }}>
                <input
                    value={draft}
                    placeholder="What needs to be done?"
                    onInput={e => { draft = e.target.value; }}
                />
                <button type="submit">Add</button>
            </form>
            <ul>
                {map(items, item => (
                    <li key={get(item, "id")}>
                        <label>
                            <input
                                type="checkbox"
                                checked={truthy(get(item, "done"))}
                                onChange={() => {
                                    var id = get(item, "id");
                                    items = map(items, x => eq(get(x, "id"), id)
                                        ? withKey(x, "done", !truthy(get(x, "done")))
                                        : x);
                                }}
                            />
                            <span> {get(item, "text")}</span>
                        </label>
                        <button onClick={() => {
                            var id = get(item, "id");
                            items = filter(items, x => ne(get(x, "id"), id));
                        }}>Remove</button>
                    </li>
                ))}
            </ul>
        </section>
    );
}
```

### Reading a Checkbox

```csharp
bool agree = state(false);
return <input type="checkbox" checked={agree} onChange={e => { agree = e.target.@checked; }} />;
```

`checked` is a C# keyword, so write `e.target.@checked`; in the browser it is the box's `checked`.

### `onMount` Lifecycle & Automatic Cleanup

`onMount={el => ...}` runs once after the element mounts in the browser DOM. Return a zero-argument cleanup lambda to clear timers or listeners automatically when the element unmounts or SPA navigation leaves the page:

```csharp
public LynNode LiveClock() {
    int seconds = state(0);

    return (
        <div onMount={el => {
            var timer = setInterval(() => { seconds = seconds + 1; }, 1000);
            return () => { clearInterval(timer); };
        }}>
            Page open for <strong>{seconds}</strong> seconds.
        </div>
    );
}
```

### HTML5 Drag-and-Drop

Use `draggable="true"` with `onDragStart`, `onDragOver` (must call `e.preventDefault()` to allow drops), `onDrop`, and `onDragEnd`. See recipe 7 in [Common Snippets & Cookbook](snippets.md) and `examples/taskboard/ui/pages/index.lyncs` for a full board implementation.

---

## 6. Direct Server Functions (RPC)

When a browser event handler needs a database, filesystem, mailer, or secret API key, write a **lowercase `public` method** (in the same `.lyncs` file or any other one, such as `ui/api/tasks.lyncs`) and call it directly from the handler. A name that is no helper, local or server function is a compile error, as is calling a `private` method or a `[Route]` endpoint:

```csharp
// ui/pages/rename.lyncs
public Dict renameTask(int id, string title) {
    var clean = validate(
        dict("title", trim(title)),
        stringMap("title", "required|string|min:2|max:120")
    );
    LynDb.Table("tasks").Where("id", id).Update(dict("title", clean["title"]));
    return dict("ok", true, "title", clean["title"]);
}

public LynNode TaskTitleEditor(int id = 1, string initial = "Draft spec") {
    string title = state(initial);
    string saved = state("");
    string err = state("");

    return (
        <section class="card">
            <input value={title} onInput={e => { title = e.target.value; err = ""; }} />
            <button onClick={() => {
                try {
                    var res = renameTask(id, title);
                    saved = str(get(res, "title"));
                } catch (Exception ex) {
                    var fe = fieldErrors(ex);
                    err = truthy(get(fe, "title")) ? str(get(fe, "title")) : ex.Message;
                }
            }}>Save Title</button>
            {truthy(err) ? <p style="color:#dc2626">{err}</p> : null}
            {truthy(saved) ? <p>Saved: <strong>{saved}</strong></p> : null}
        </section>
    );
}
```

What Lyn does automatically for `renameTask(id, title)`:
1. **No `async`/`await` boilerplate**: The compiler detects the server call and generates `async (s, p, e) => { ... await __lyn.callServer("renameTask", [p.id, s.title]); }`.
2. **CSRF header protection**: `POST /_lyn/rpc` requires `X-Lyn-Rpc: 1` and rejects cross-site `Sec-Fetch-Site` / mismatched `Origin` headers with HTTP `403`.
3. **Strict parameter type coercion**: Passing `"not-a-number"` for `int id` fails cleanly with HTTP `400 Bad Request`, and so does sending more arguments than the function takes (`renameTask(1, "x", "extra")`). Request bodies over 1 MiB get HTTP `413`.
4. **Structured validation errors**: `validate(...)` throws `LynErrors.ValidationError` -> HTTP `422` with `{ "ok": false, "error": "...", "errors": { "title": "..." } }`, unpacked cleanly in the browser by `fieldErrors(ex)`. Other errors are `{ "ok": false, "error": "..." }`: `400` for a body that isn't JSON or is nested deeper than 64 levels, for `"args"` that isn't a list, and for a missing or `null` argument of a parameter that can't be null (`string text`; write `string? text` to take `null`); `429` with `Retry-After` for `[RateLimit]`.
5. **RPC batching**: `POST /_lyn/rpc` also accepts `{ "batch": [ { "fn": "...", "args": [...] }, ... ] }` (up to 50 calls per request).
6. **Declarative guards**: Add `[Auth]`, `[Auth("admin")]`, `[Permission("tasks.edit")]`, `[RateLimit(Max = 60, Per = 60)]`, or `[Middleware(typeof(MyMw))]` right above the method.
7. **The request**: a `LynRequest req` parameter receives the request being answered (cookies, headers, `req.ClientIp`); the browser doesn't pass it and can't fake it (`public Dict whoami(LynRequest req) => dict("ip", req.ClientIp);`, called as `whoami()`).

### Only What Browser Code Calls Is Reachable

```csharp
public Dict renameTask(int id, string title) { ... }   // a handler calls it: POST /_lyn/rpc
public void reindexAll() { ... }                        // nothing in the browser calls it: 404 at /_lyn/rpc

[Service("billing")]
public Dict charge(int orderId) { ... }                 // only through the service mesh, signed with LYN_SERVICE_SECRET

[Admin(Title = "Wipe cache")]
public void wipe() { ... }                              // only through /_lyn/admin; a handler calling it is a compile error
```

Browsers and services know a function by its name alone, so two files can't each have a `wipe()` that browser code calls or that has a guard: a compile error names both places.

A function is an RPC only when some `.lyncs` browser code (a handler, markup in an island, or `live(fn())`) calls it; anything else answers `404 Unknown server function`, as if it didn't exist. `lyncs list` prints the RPCs and, apart, the `[Service]` functions that only the mesh reaches.

---

## 7. Reactive `call()` Wrapper (External APIs & Upload Progress)

Use `call(url, options)` or `call(callback)` when calling external URLs, REST endpoints, or `multipart/form-data` uploads that need live `0–100%` progress tracking.

```csharp
// ui/pages/avatar.lyncs
public LynNode AvatarUploader() {
    var upload = call("/api/upload", dict("method", "POST", "lazy", true));

    return (
        <section class="card">
            <h2>Upload Avatar</h2>
            <input type="file" onChange={e => {
                var file = e.target.files[0];
                if (file != null) {
                    var fd = new FormData();
                    fd.append("file", file);
                    upload.run(fd);
                }
            }} />
            {upload.loading ? <p>Uploading: <strong>{upload.progress}%</strong></p> : null}
            {upload.error != null ? <p style="color:#dc2626">{upload.error}</p> : null}
            {upload.data != null ? <p>Saved: {get(upload.data, "name")} ({upload.status})</p> : null}
        </section>
    );
}
```

### `call()` Reactive Properties & Options

| Member or Option | Type | Description |
| --- | --- | --- |
| `req.data` | `object?` | Parsed JSON or text response from the latest completed call |
| `req.status` | `string` | Where the call is: `"idle"` (not run yet), `"loading"`, `"success"` or `"error"`. The HTTP status code is `req.code` |
| `req.code` | `int` | The HTTP status of the last response (`200`, `201`, `404`, `422`, ...). `0` before the first response, while a call runs, and after a network error. A callback that returns a value (`call(() => save())`) counts as `200`; a failed server function gives its RPC response's status |
| `req.error` | `string?` | Error message if the request failed |
| `req.errorData` | `object?` | What a failed response said beyond its message: its JSON `"data"`, or `{ "errors": {...} }` from its `"errors"` (a `422`'s fields; a server function's `HttpError` data). `null` otherwise, and reset to `null` when a call starts |
| `req.loading` | `bool` | `true` while the request is in flight |
| `req.progress` | `int` | Upload/download completion percentage (`0` to `100`) |
| `req.run(bodyOrArgs...)` | method | Triggers or re-runs the request (aborts stale races and cleans up on unmount) |
| `call(() => fn(...))` | callback | Instead of a URL: the callback's value is `req.data` (a server function's result, `"saved"` for `call(() => save())`) |
| Option `method` | `string` | HTTP verb (`"GET"`, `"POST"`, `"PUT"`, `"DELETE"`) |
| Option `body` | `object` | Default request payload (JSON object or `FormData`) |
| Option `headers` | `Dict` | Extra request headers |
| Option `credentials` | `string` | Fetch credentials mode (`"same-origin"`, `"include"`) |
| Option `lazy` | `bool` | When `true`, waits until `req.run(...)` is called instead of running on mount |

---

## 8. Where Does Each Line Run? & What Reaches the Browser

| Component Piece | Executes On | Sent to Browser? |
| --- | --- | --- |
| Static component (no state, no events) | Server SSR only | Finished HTML only (**0 bytes** of component JS) |
| `state(...)` initial expression | Server SSR once | Initial value serialized as JSON inside `data-pe-state` |
| Derived local reading state, or assigned in an `if` on state (also one declared with `state(...)`) | Server SSR + Browser JS | Compiled expression shipped in `__lyn.register(...)` |
| Condition that reads no state | Server SSR only | Only `true` or `false`, and no value that only the ruled-out branch reads |
| Plain server local NOT read by browser | Server SSR only | **Never sent** to the browser |
| Plain server local read by handler/reactive JSX | Server SSR -> Props | Serialized into `data-pe-state` `props` |
| Lowercase `public` method called in handler | Server RPC (`/_lyn/rpc`) | Only function name + arguments sent; C# body **never** leaves server |
| Lowercase `private` method | Server only | Compile error if referenced from browser code |

> **What Reaches the Browser (Security):**
> When browser code reads a component prop or local variable (for example `user`), the entire value is serialized to JSON so the browser can use it. Never pass raw database rows containing `password_hash` or API secrets as props read by browser handlers — strip sensitive fields first (`LynAuth.StripPassword(row)` or `Model.Hidden("password_hash")`).

---

## 9. Security Defaults Built Into the Compiler

1. **Auto-escaping by default**: `{expr}` escapes `&`, `<`, `>`, `"`, and `'` on both server and client.
2. **Trusted raw HTML**: `<div html={trustedHtml} />` inserts unescaped HTML only on an **empty element** (no children). Never pass untrusted user input to `html={...}` without sanitizing it first. Lyn marks the element with `data-pe-html`, so `data-pe-*` attributes inside that HTML are never taken for Lyn's own. For HTML that comes from elsewhere, don't use the `rawHtml(...)` helper: it has no element of its own, so its content isn't marked.
3. **URL sanitization**: Dynamic `href`, `src`, `action`, `formaction`, `xlink:href`, `poster`, `cite`, `background`, `data`, `ping`, `manifest`, `codebase`, `longdesc`, `lowsrc`, `dynsrc`, `srcset`, and `imagesrcset` attributes automatically neutralize `javascript:`, `vbscript:`, and non-image `data:` URLs (such as `data:text/html`) to `about:invalid#lyn-blocked`, on the server and in the browser. Safe `http:`, `https:`, `mailto:`, `tel:`, and relative paths are preserved. `data:image/*` URLs are kept only on attributes that load an image (`src`, `poster`, `srcset`, ...), never on `href` or `action`. In a `srcset`, every candidate URL is checked, and one bad URL blanks the whole value.
4. **Compile-time XSS guards**: Lowercase dynamic event attributes like `<button onclick={x}>` and dynamic `<iframe srcdoc={x}>` are **compile errors**.
5. **Private method boundary**: Calling a `private` server method from an event handler fails at compile time.
6. **No `<script>` or `<base>` made in the browser**: when an island re-renders, the browser runtime never creates a `<script>` (in any case, in SVG too) or a `<base>` element, nor one for a name that isn't a tag name. Such an element renders nothing and is reported once per component and tag (`lyn:error`, `where: "rendering <script>"`). The server still writes the markup in your `.lyncs` source; put scripts outside islands' conditional and list markup.
7. **Granular RBAC in JSX**: `<button permission="tasks.delete">` checks `Permissions.Allowed("tasks.delete")` during SSR (omitting the element completely when denied and **never** writing `permission="..."` to HTML) and re-checks during reactive browser renders via `<meta name="lyn-permissions">`. See [Admin Console & Granular RBAC](admin.md).

---

## A namespace for each file

Optional: `namespace`, above everything but `using` lines and comments. One per file.

```csharp
// ui/components/card.lyncs
namespace Shop.Ui.Components;

public LynNode Card(string title) {
    return <b class="card">{title}</b>;
}
```

```csharp
// ui/pages/index.lyncs
namespace Shop.Ui.Pages;

public LynNode Index() {
    return <main><Card title="Tea" /></main>;
}
```

Components and server functions are still found by name in the whole project, with nothing to import, so two files can't
both have a `Card`. The generated class stays in `Lyn.Compiled`.

---

## Common Mistakes & Troubleshooting

**Putting `state()` inside an `if` block or loop**
`Analyzer` only detects `state()`, `context()`, `live()`, and `call()` at the **top level** of the component body. Always declare all reactive hooks at the top of the method, then branch with `if` or in your JSX (`{show ? <p>...</p> : null}`). To show and hide another component, which only the server renders, use an attribute: `<div hidden={!show}><Panel /></div>`.

**Writing JavaScript template literals `` `Count: ${count}` ``**
Roslyn compiles `.lyncs` files as C#. Always write C# interpolated strings: `$"Count: {count}"`.

**Mutating a `List` or `Dict` directly inside an event handler**
Writing `items.Add(x)` does not trigger a reactive re-render and does not exist on JavaScript arrays. Reassign with the non-mutating stdlib helpers: `items = concat(items, x);`, `items = filter(items, ...);`, `obj = withKey(obj, "key", val);`.

**`Server function helper() is private and cannot be called from browser code`**
Either mark the method `public` (and add `[Auth]` / `validate(...)` if it mutates data) or call it from another `public` server function.

**`<button onclick={...}>` fails compilation**
Always use camelCase event names: `onClick`, `onInput`, `onChange`, `onSubmit`.

**One component's browser code throws**
Each island is on its own: a component whose code throws while it registers, hydrates or updates (or a block of it that fails to update) is reported with `console.error` and a `lyn:error` event on `window` (`detail: { error, component, where }`) and stays as it was, and every other island keeps working. The same holds after SPA navigation and a hot reload: a page's component script that throws is reported once (`where` is `"navigating"` or `"hot reload"`) and the scripts after it still run. Listen for `lyn:error` to send these reports to your logging.

**Calling `new SqlConnection()` or `new FileStream()` inside `onClick`**
Browser event handlers compile to JavaScript and cannot instantiate server-only .NET classes. Put database and file I/O inside a lowercase `public` server function and call that function from `onClick`.

---

## Practice Exercise (Try It Yourself)

Build `ui/pages/tip_calculator.lyncs` with:
1. Two `state()` variables: `double bill = state(42.50);` and `int tipPct = state(18);`.
2. Two derived locals: `double tipAmount = bill * tipPct / 100.0;` and `double grandTotal = bill + tipAmount;`.
3. Inputs to change `bill` (`onInput={e => { bill = toDouble(e.target.value); }}`) and buttons for `15%`, `18%`, and `20%`.
4. Format currency cleanly with `${formatNumber(grandTotal, 2)}` and inspect the tiny emitted JS with `./bin/lyncs compile ui/pages/tip_calculator.lyncs --js`.

---

## Next Steps

- [C# in the Browser (`__pe.cs.*` Stdlib)](browser-stdlib.md) — every C# helper available in reactive expressions and handlers.
- [Pages, Layouts & SPA Navigation](pages.md) — organize components into multi-page routes and layouts.
- [Shared Context & Z-Index](context.md) — share reactive state across separate islands.
- [Pre-Built UI Components](ui-components.md) — drop in `DataTable`, `VirtualList`, `Pagination`, and `CrudPanel`.
