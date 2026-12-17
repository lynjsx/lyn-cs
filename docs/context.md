# Shared Context & Z-Index Management

**What You'll Learn:** When to use local `state()` vs. shared cross-island `context()`, how to synchronize independent islands (like a header cart badge and a product "Add to Cart" button) without prop drilling, how to lock down shared context keys with server-side `ContextStore` policies so secrets never leak to HTML, and how to eliminate `z-index: 99999` bugs with semantic z-index layers.

---

## Mental Model: `state()` vs. `context()`

Think of an app layout with a **Navbar** island at the top of the screen and a **ProductDetail** island in the middle of the page:

| Primitive | Scope | Use It For |
| --- | --- | --- |
| `state(init)` | Private to **one** island instance | Form inputs, open/closed dropdowns, local sort order, step counters |
| `context(key, defaultVal)` | Shared across **every** island on the page (and preserved across SPA swaps) | Light/dark theme, shopping cart items, active workspace/tenant switcher, toast notifications |

When any island reassigns a `context()` variable, Lyn broadcasts the new value to every other island subscribed to the same key on the page — instantaneously, with zero server round-trips.

---

## 1. Reactive Cross-Island `context()`

Declare `context("key", defaultValue)` at the top level of any two (or ten) components. They do not need to be in the same file or share a parent component.

```csharp
// ui/components/ThemeSwitch.lyncs
public LynNode ThemeSwitch() {
    string theme = context("theme", "light");

    return (
        <button
            type="button"
            onClick={() => { theme = eq(theme, "light") ? "dark" : "light"; }}
        >
            Switch to {eq(theme, "light") ? "dark" : "light"} mode
        </button>
    );
}
```

```csharp
// ui/components/SiteHeader.lyncs
public LynNode SiteHeader() {
    string theme = context("theme", "light");
    List<Dict> cart = context("cart", new List<Dict>());

    return (
        <header class={$"topbar topbar-{theme}"}>
            <strong>Lyn Store</strong>
            <span>Cart items: {size(cart)}</span>
            <ThemeSwitch />
        </header>
    );
}
```

Give a `context()` local its type (`List<Dict> cart = ...`, not `var cart = ...`) when you pass it to `map`, `any` or `filter` in JSX: with `var` the server sees an `object?` and Roslyn reports `CS0411` (see [Nested data in JSX](components.md#nested-data-in-jsx-lists-inside-a-dict-typed-context-conditional-elements)).

```csharp
// ui/pages/shop.lyncs
public LynNode ShopPage() {
    Page.title("Shop");
    List<Dict> cart = context("cart", new List<Dict>());

    return (
        <section class="card">
            <h1>Starter Mug — $18.00</h1>
            <button onClick={() => {
                cart = concat(cart, dict("sku", "MUG-1", "name", "Starter Mug"));
            }}>Add to Cart</button>
        </section>
    );
}
```

Clicking **Add to Cart** inside `ShopPage` immediately updates `Cart items: 1` inside `SiteHeader`, even though they are completely separate islands.

---

## 2. Server-Side `ContextStore` & Security Policies

During SSR, Lyn stores request-wide context values in `Lyn.Runtime.ContextStore` and emits the client-safe snapshot once into `<script type="application/json" data-pe-context>{...}</script>`.

In production apps, you often want **defense-in-depth** rules controlling which context keys are allowed to exist, which keys must stay strictly on the server, which keys require an authorized user, and which dictionary properties may be serialized to the browser.

Configure global policies once at application startup using `ContextStore.Define(...)` and `ContextStore.Strict(true)`:

```csharp
using Lyn.Runtime;

// 1. Strictly server-only: NEVER serialized into <script data-pe-context>
ContextStore.Define(
    key: "tenant_db_shard",
    defaultValue: "shard-01",
    serverOnly: true
);

// 2. Public UI preference with default value
ContextStore.Define(
    key: "theme",
    defaultValue: "light"
);

// 3. Guarded by user predicate: only sent to the browser if guard(user) returns true
ContextStore.Define(
    key: "beta_flags",
    defaultValue: new Dictionary<string, object?> { ["newSearch"] = true },
    guard: user => user is Dictionary<string, object?> u
        && u.GetValueOrDefault("role")?.ToString() is "admin" or "beta"
);

// 4. Dictionary field allowlist: strips every other key (like password_hash or internal_notes)
ContextStore.Define(
    key: "viewer",
    allow: new[] { "id", "name", "role" }
);

// 5. Optional strict mode: throw HTTP 500 if any code reads/writes an undeclared context key
ContextStore.Strict(true);
```

### `ContextStore` API Reference

| Method / Parameter | Behavior |
| --- | --- |
| `ContextStore.Define(key, defaultValue, serverOnly, guard, allow)` | Registers a security policy for `key` |
| `serverOnly: true` | Completely excludes `key` from `ClientSnapshot(user)` so it never leaves the server |
| `guard: user => bool` | Includes `key` in browser HTML only when the predicate returns `true` for the active user |
| `allow: IEnumerable<string>` | When the context value is a `Dictionary<string, object?>`, serializes **only** the listed keys |
| `ContextStore.Strict(true)` | Rejects reading or writing any undeclared context key with an HTTP `500` error |
| `ContextStore.ResetPolicies()` | Clears policies and disables strict mode (handy between unit tests) |

### Where Does Each Line Run? & What Reaches the Browser

| Step | Runs On | What Reaches the Browser |
| --- | --- | --- |
| `ContextStore.Define(...)` | Server startup | Nothing — policies live purely in server memory |
| `context("viewer", userRow)` | Server SSR | Filtered through `ClientSnapshot(user)`: only `allow` keys (`id`, `name`, `role`) appear in `data-pe-context` |
| `context("tenant_db_shard", ...)` | Server SSR | **Nothing** when `serverOnly: true` |
| `theme = "dark";` in `onClick` | Browser JS (`context.js`) | Updates every subscribed island in the browser tab |

> **What Reaches the Browser (Security):**
> Without a policy, any value placed into `context(...)` during SSR is serialized into `<script type="application/json" data-pe-context>` for browser hydration. Use `serverOnly: true` for server secrets and `allow: new[] { ... }` whenever sharing a user or account dictionary via `context()`.

---

## 3. Semantic Z-Index Layer Manager (`zIndex`)

In growing apps, developers often fight CSS stacking bugs by typing `z-index: 999`, then `9999`, then `999999` until dropdowns hide behind modals or toasts disappear behind overlays.

Lyn C# ships a semantic z-index manager (`Lyn.Runtime.ZIndex` on the server and `__pe.cs.zIndex*` in the browser) with **1:1 SSR and client parity**:

| Layer Name | Base Z-Index | Typical UI Elements |
| --- | --- | --- |
| `base` | `0` | Normal positioned page content |
| `dropdown` | `1000` | Select menus, autocomplete lists, nav dropdowns |
| `sticky` | `1100` | Sticky headers, table header rows, floating toolbars |
| `overlay` | `1200` | Modal backdrops, drawer dimmers |
| `modal` | `1300` | Dialog boxes, slide-over drawers |
| `popover` | `1400` | Date pickers, context menus inside modals |
| `toast` | `1500` | Status notifications, undo snackbars |
| `tooltip` | `1600` | Hover tooltips that must sit above everything |

### Helper Functions

- `zIndex(layer = "base", offset = 0)` — returns the base number for `layer` plus `offset` (e.g. `zIndex("sticky")` -> `1100`, `zIndex("modal", 5)` -> `1305`).
- `zIndexNext(layer = "modal")` — allocates the next highest integer on that layer (`1301`, `1302`, ...) so a second modal opened on top of a first modal always renders above it.
- `zIndexRelease(layer, val)` — decrements the layer counter cleanly when the topmost dialog closes.

### Complete Stacked Modal Example

```csharp
// ui/components/ConfirmModal.lyncs
public LynNode ConfirmModal(string title, string body, bool open = false) {
    int z = state(open ? zIndexNext("modal") : zIndex("modal"));

    return open ? (
        <div
            style={$"position:fixed;inset:0;background:rgba(15,23,42,0.5);display:grid;place-items:center;z-index:{z}"}
            onMount={el => () => { zIndexRelease("modal", z); }}
        >
            <div class="card" style="max-width:440px;width:92%">
                <h2>{title}</h2>
                <p>{body}</p>
            </div>
        </div>
    ) : null;
}
```

---

## Common Mistakes & Troubleshooting

**Two islands use `context()` but do not sync**
Check spelling and casing of the context key: `"theme"` and `"Theme"` are different keys (`StringComparer.Ordinal`). Both islands must also be interactive (reading/writing `context(...)` makes an island interactive automatically).

**`Context key 'foo' is not defined (strict mode)`**
`ContextStore.Strict(true)` is enabled. Call `ContextStore.Define("foo", defaultValue: ...)` at startup before any page renders.

**Nested modal still appears behind the first modal**
Use `zIndexNext("modal")` inside the click handler that opens each modal (rather than hardcoding `zIndex("modal")` which always returns `1300`), and release it with `zIndexRelease("modal", z)` when closed or in `onMount` cleanup.

**`context()` value vanished after full browser refresh**
Browser `context()` lives in memory for the lifetime of the browser tab (surviving SPA navigations). To persist a theme across full reloads, store it in `localStorage` inside `onMount` or persist it via a server RPC/cookie.

---

## Practice Exercise (Try It Yourself)

1. Add a `ToastHost` component to `ui/pages/layout.lyncs` that reads `string toast = context("toast", "");` and renders a fixed banner at `z-index:{zIndex("toast")}` whenever `truthy(toast)` is true, with a dismiss button setting `toast = "";`.
2. From any page under `ui/pages/`, read `string toast = context("toast", "");` and set `toast = "Settings saved!";` inside a button click handler.
3. Verify the toast appears immediately at the top right above all page content and stays visible if you navigate to another page in SPA mode.

---

## Next Steps

- [Components, State & Server Functions](components.md) — review `state()`, derived locals, and `onMount`.
- [Pages, Layouts & SPA Navigation](pages.md) — see how layouts preserve shared context across page swaps.
- [C# in the Browser (`__pe.cs.*` Stdlib)](browser-stdlib.md) — explore every browser helper compiled by Lyn.
