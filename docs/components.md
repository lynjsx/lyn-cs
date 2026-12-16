# Components, State & Server Functions

In Lyn C#, every `.lyncs` file contains top-level `using` directives, fields, server functions (lowercase), and UI components (Capitalized) — no boilerplate `class` or `namespace` wrapper needed.

The compiler parses JSX expressions, splits server vs. browser code, generates a strongly typed C# class (`Lyn.Compiled.<File> : LynBase`) compiled in-process by Roslyn, and emits minimal ES2020 JavaScript **only for interactive components** (`0 bytes` for static components).

---

## 1. Static vs. Interactive Components

A capitalized method returning `LynNode` is a **component**:

```csharp
// Static component -> emits 0 bytes of JavaScript!
public LynNode Badge(string label, string tone = "info") {
    return <span class={`badge badge-${tone}`}>{label}</span>;
}
```
> **Note:** Inside `.lyncs` files, always use C# interpolated strings `$"badge badge-{tone}"` (never JS backtick literals):

```csharp
public LynNode Badge(string label, string tone = "info") {
    return <span class={$"badge badge-{tone}"}>{label}</span>;
}
```

Render any component with JSX syntax: `<Badge label="Active" tone="ok" />`. Cross-file components are discovered automatically across `ui/`, and unknown component tags are caught at build time (`lyncs check`).

---

## 2. Reactive `state()` & Derived Locals

Declare reactive state at the top level of a component with `state(initialValue)`:

```csharp
public LynNode Counter(int start = 0) {
    int count = state(start);
    int doubled = count * 2; // derived local — automatically recomputed in browser

    return (
        <section>
            <p>{count} × 2 = <strong>{doubled}</strong></p>
            <button onClick={() => { count = count + 1; }}>+1</button>
            <button onClick={() => { count = start; }}>Reset</button>
        </section>
    );
}
```

Rules for `state()` and derived locals:
- Declare `state(...)`, `context(...)`, `live(...)`, and `call(...)` at the top level of the component body.
- State values must be JSON-serializable (`int`, `double`, `string`, `bool`, `List<T>`, `Dict` / `Dictionary<string, object?>`).
- State mutates inside event handlers (`onClick`, `onInput`, `onChange`, `onSubmit`, `onDrop`, etc.).
- Non-reactive server locals (e.g. `int rowH = Math.Max(20, itemHeight);` or `string label = LoadLabel();`) that are read by reactive expressions or handlers are automatically serialized into island props (`__pMap`) so they work seamlessly in the browser without leaking unused server objects.

---

## 3. Event Handlers & HTML5 Drag-and-Drop

Use camelCase JSX event attributes (`onClick`, `onInput`, `onChange`, `onSubmit`, `onKeyDown`, `onScroll`, `onDragStart`, `onDragOver`, `onDrop`, `onDragEnd`, `onFocus`, `onBlur`):

```csharp
<input
    value={query}
    onInput={e => { query = e.target.value; }}
    onKeyDown={e => { if (eq(e.key, "Enter")) { submitSearch(); } }}
/>
```

### `onMount` Lifecycle & Cleanup

`onMount` runs once when an element appears in the DOM; return a cleanup function to dispose timers or listeners when the element unmounts or SPA navigation swaps the page:

```csharp
<div onMount={el => {
    var timer = setInterval(() => { tick = tick + 1; }, 1000);
    return () => { clearInterval(timer); };
}}>
    Elapsed: {tick}s
</div>
```

---

## 4. Direct Server Functions (RPC)

Any **lowercase `public` method** in a `.lyncs` file called from an event handler becomes a typed server RPC automatically:

```csharp
public Dict renameTask(int id, string title) {
    var clean = Validator.Validate(dict("title", title), dict("title", "required|string|min:2"));
    LynDb.Table("tasks").Where("id", id).Update(dict("title", clean["title"]));
    return dict("ok", true, "title", clean["title"]);
}

public LynNode TaskTitle(int id, string initial) {
    string title = state(initial);
    string saved = state("");

    return (
        <div>
            <input value={title} onInput={e => { title = e.target.value; }} />
            <button onClick={() => {
                var res = renameTask(id, title); // automatically awaits POST /_lyn/rpc!
                saved = str(get(res, "title"));
            }}>Save</button>
            {truthy(saved) ? <small>Saved: {saved}</small> : null}
        </div>
    );
}
```

What happens under the hood:
- No `async`/`await` required in your `.lyncs` handler — the compiler detects server RPC calls and emits `async` + `await __lyn.callServer("renameTask", [...])`.
- `POST /_lyn/rpc` enforces the `X-Lyn-Rpc: 1` CSRF header, performs **strict type coercion** (invalid types return HTTP `400`), catches `ValidationError` (HTTP `422` with structured field errors readable via `fieldErrors(ex)`), and catches `HttpError` (custom status & message).
- Multiple concurrent RPC calls support batching (`{ "batch": [...] }`).
- Calling a **`private`** method from a browser handler is a **compile-time security error** — keep internal helper functions `private`.

---

## 5. Reactive `call()` Wrapper (External APIs & Upload Progress)

Use `call(url, options)` or `call(callback)` for external HTTP requests, multipart `FormData` uploads with live 0–100% progress, or browser Promise APIs:

```csharp
public LynNode AvatarUploader() {
    var upload = call("/api/avatar", dict("method", "POST", "lazy", true));

    return (
        <div>
            <input type="file" onChange={e => {
                var file = e.target.files[0];
                if (file != null) {
                    var fd = new FormData();
                    fd.append("file", file);
                    upload.run(fd);
                }
            }} />
            {upload.loading ? <p>Uploading: {upload.progress}%</p> : null}
            {upload.error != null ? <p class="err">{upload.error}</p> : null}
            {upload.data != null ? <p>Saved: {get(upload.data, "url")}</p> : null}
        </div>
    );
}
```

Reactive properties exposed on `var req = call(...)`:
- `req.data` — parsed JSON/text response payload
- `req.status` — HTTP status code
- `req.error` — error message if request failed
- `req.loading` — boolean in-flight state
- `req.progress` — upload/download percentage (`0`–`100`)
- `req.run(bodyOrArgs...)` — trigger or re-run the request (with automatic race protection and abort on unmount)

---

## 6. Escaping, Trusted HTML & Security Rules

1. **Auto-escaping by default**: `{expr}` in JSX text and attributes is always HTML-escaped.
2. **Trusted HTML**: use `<div html={trustedHtml} />` on an **empty element** (no children allowed).
3. **URL sanitization**: `href`, `src`, `action`, `formaction`, `poster`, `cite`, `data` automatically neutralize `javascript:`, `vbscript:`, and `data:text/html` to `about:invalid#lyn-blocked` (safe `http:`, `https:`, `mailto:`, `tel:`, `sms:`, `blob:`, and `data:image/*` are allowed).
4. **Compile-time XSS guards**: lowercase `onclick={expr}` (and any dynamic `on*={expr}` lowercase event attribute) and `srcdoc={expr}` are **compile errors**.
5. **Granular RBAC in JSX**: `<button permission="tasks.delete">Delete</button>` checks `Permissions.Check(...)` during SSR (removing the element completely if unauthorized and **never** emitting `permission=` into HTML) and re-checks during browser hydration via `<meta name="lyn-permissions">`. See [Admin Console & Granular RBAC](admin.md).
