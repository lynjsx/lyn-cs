# Shared Context & Z-Index Management

## 1. Reactive Cross-Island `context()`

`context(key, defaultValue)` creates reactive state that is **automatically synchronized across every island on the page**:

```csharp
// ui/components/ThemeSwitch.lyncs
public LynNode ThemeSwitch() {
    string theme = context("theme", "light");
    return (
        <button onClick={() => { theme = eq(theme, "light") ? "dark" : "light"; }}>
            Switch to {eq(theme, "light") ? "dark" : "light"}
        </button>
    );
}

// ui/components/Navbar.lyncs
public LynNode Navbar() {
    string theme = context("theme", "light");
    return <nav class={$"nav nav-{theme}"}>Lyn C# App</nav>;
}
```

When the user clicks `ThemeSwitch`, `Navbar` updates instantaneously — even though they are separate islands mounted in different parts of the DOM.

---

## 2. Server-Side `ContextStore` & Security Policies

`ContextStore` holds request-scoped values shared across server components during SSR, with explicit **security policies** so sensitive server secrets can never leak to browser state or be overwritten by untrusted clients:

```csharp
using Lyn.Runtime;

// Register policies once at app startup
ContextStore.Define("tenant_id", policy: ContextPolicy.ServerOnly);
ContextStore.Define("theme", policy: ContextPolicy.Allow, defaultValue: "light");
ContextStore.Define("currency",
    policy: ContextPolicy.Guard,
    guard: (user, value) => value is "USD" or "EUR" or "GBP");
ContextStore.StrictMode = true; // reject undeclared keys!
```

| Policy | Browser readable? | Client writable? | Use case |
|--------|-------------------|------------------|----------|
| `ContextPolicy.Allow` | Yes | Yes | UI preferences (`theme`, `sidebarOpen`, `locale`) |
| `ContextPolicy.ReadOnly` | Yes | No | Public server-computed metadata (`planName`, `appVersion`) |
| `ContextPolicy.ServerOnly` | **No** (never serialized to HTML/JS) | No | Internal secrets, tenant DB routing keys, tokens |
| `ContextPolicy.Guard` | Yes | Only when `guard(user, val)` returns `true` | Validated/permission-checked shared state |

---

## 3. Semantic Z-Index Layer Manager (`zIndex`)

Avoid arbitrary `z-index: 99999` wars across modals, dropdowns, popovers, and toasts. `zIndex()`, `zIndexNext()`, and `zIndexRelease()` work identically in SSR (`Lyn.Runtime.ZIndex`) and in the browser (`__pe.cs.zIndex*`):

| Layer | Base Z-Index |
|-------|-------------|
| `base` | `0` |
| `dropdown` | `1000` |
| `sticky` | `1100` |
| `overlay` | `1200` |
| `modal` | `1300` |
| `popover` | `1400` |
| `toast` | `1500` |
| `tooltip` | `1600` |

```csharp
public LynNode ConfirmDialog(bool open) {
    int z = state(zIndexNext("modal"));
    return open ? (
        <div
            style={$"position:fixed;inset:0;z-index:{z}"}
            onMount={el => () => { zIndexRelease("modal", z); }}
        >
            <div class="dialog">Are you sure?</div>
        </div>
    ) : null;
}
```
