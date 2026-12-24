# Pages, Layouts & SPA Navigation

**What You'll Learn:** How files inside `ui/pages/` map to URLs automatically, how dynamic `[id]` and catch-all `[...slug]` routes work, how to override URLs with `[Route]`, how nested `layout.lyncs` and `not_found.lyncs` wrap your pages, how `Page.*` controls titles, meta tags, status codes, and safe redirects, and how SPA navigation (`navigate()`) works without full-page reloads.

In Lyn C#, every page is an ordinary `.lyncs` component. On the first visit, the server renders the complete HTML document (fast first paint, search-engine friendly). When `"navigation": "spa"` is enabled in `lyn.json`, subsequent clicks on internal links swap only the page body inside `<lyn-slot>` — keeping shared layout chrome, scroll smoothness, and context state intact.

---

## 1. File-Based Routing (`ui/pages/`)

Any `.lyncs` file inside `ui/pages/` becomes a `GET` route automatically. Lyn binds the **last capitalized component** in the file as that page's handler:

| File Path | Discovered Pattern | Example URL | Captured Parameters |
| --- | --- | --- | --- |
| `ui/pages/index.lyncs` | `/` | `/` | *(none)* |
| `ui/pages/about.lyncs` | `/about` | `/about` | *(none)* |
| `ui/pages/blog/index.lyncs` | `/blog` | `/blog` | *(none)* |
| `ui/pages/products/[sku].lyncs` | `/products/:sku` | `/products/green-tea` | `sku = "green-tea"` |
| `ui/pages/orders/[id].lyncs` | `/orders/:id` | `/orders/42` | `id = 42` (coerced to `int`) |
| `ui/pages/docs/[...slug].lyncs` | `/docs/*slug` | `/docs/guides/auth` | `slug = "guides/auth"` |

### Route Matching Priority

When multiple pages could match a URL, Lyn sorts routes deterministically:
1. Explicit `[Route("...")]` attributes first.
2. Static routes before parameterized routes (`/products/featured` beats `/products/[sku]`).
3. Fewer parameters before more parameters.
4. Catch-all wildcard routes (`[...slug].lyncs`) last.

### Typed Route & Query Parameter Binding

Route parameters and query string keys bind automatically to your page component's parameters (route parameters take precedence over query string keys of the same name):

```csharp
// ui/pages/products/[id].lyncs
public LynNode ProductPage(int id, string tab = "details") {
    Page.title($"Product #{id}");

    return (
        <section class="card">
            <h1>Product #{id}</h1>
            <p>Active tab from query string (?tab=...): <strong>{tab}</strong></p>
            <p><a href="/products">All products</a></p>
        </section>
    );
}
```

Visiting `/products/15?tab=reviews` binds `id = 15` and `tab = "reviews"`. You can also read query parameters imperatively anywhere during SSR using `Page.query("tab", "details")`.

A `LynRequest req` parameter gets the request being answered (cookies, headers, `req.User`, `req.QueryAll(...)`), as on endpoints and server functions. It is read while the page renders on the server and is never sent to the browser, so browser code can't use it:

```csharp
// ui/pages/welcome.lyncs (tested in tests/Lyn.Cs.Tests/DocChallengeTests.cs)
public LynNode Welcome(LynRequest req) {
    string theme = req.Cookie("theme") ?? "light";
    return (<p class={theme}>Signed in as {req.User is null ? "a guest" : "a user"}</p>);
}
```

---

## 2. Explicit `[Route]` Override

Place `[Route("...")]` directly above a component to bind a custom URL regardless of where the file lives under `ui/`. Both `{param}` and `:param` syntax (and `*rest` catch-alls) are supported:

```csharp
// ui/pages/posts/show.lyncs
[Route("/p/{slug}")]
public LynNode ShowPost(string slug) {
    Page.title($"Post: {slug}");

    return (
        <article class="card">
            <h1>{slug}</h1>
            <p>Matched via explicit [Route("/p/{slug}")].</p>
        </article>
    );
}
```

---

## 3. Nested Layouts (`layout.lyncs`) & Custom 404 (`not_found.lyncs`)

### Shared Layouts (`layout.lyncs`)

Place `layout.lyncs` in `ui/pages/` to wrap every page in your app. You can also place nested `layout.lyncs` files inside subfolders (for example `ui/pages/dashboard/layout.lyncs`) — Lyn applies every ancestor layout from outermost to innermost and passes the inner content in `children`.

If your root `layout.lyncs` renders a full `<html lang="en"><head>...</head><body>...</body></html>` document, Lyn injects `<title>`, `<meta>` tags, and runtime scripts automatically before `</head>` and `</body>`. If your layout renders only an inner shell (`<div class="shell">...</div>`), Lyn wraps it in a clean HTML5 document automatically.

```csharp
// ui/pages/layout.lyncs
public LynNode Layout(LynNode children) {
    return (
        <html lang="en">
        <head>
            <meta charset="utf-8" />
            <meta name="viewport" content="width=device-width, initial-scale=1" />
            <link rel="stylesheet" href="/style.css" />
        </head>
        <body>
            <header class="topbar">
                <a href="/">Home</a>
                <a href="/products">Products</a>
                <a href="/about">About</a>
            </header>
            <main>{children}</main>
        </body>
        </html>
    );
}
```

Nested subfolder layout example:

```csharp
// ui/pages/dashboard/layout.lyncs
public LynNode DashboardLayout(LynNode children) {
    return (
        <div class="dashboard-grid">
            <aside>
                <a href="/dashboard">Overview</a>
                <a href="/dashboard/billing">Billing</a>
            </aside>
            <section>{children}</section>
        </div>
    );
}
```

A page at `ui/pages/dashboard/billing.lyncs` renders inside `Layout` -> `DashboardLayout` -> `BillingPage`.

### Custom 404 Page (`not_found.lyncs`)

Place `ui/pages/not_found.lyncs` (or `NotFound.lyncs`) to render a branded 404 inside your layout whenever no route matches or when a page calls `Page.notFound()`:

```csharp
// ui/pages/not_found.lyncs
public LynNode NotFound(string path = "") {
    Page.title("404 — Page Not Found");

    return (
        <section class="card">
            <h1>We could not find that page</h1>
            <p>Nothing exists at <code>{path}</code>.</p>
            <a href="/">Return home</a>
        </section>
    );
}
```

---

## 4. Document Head, Status Codes & Safe Redirects (`Page.*`)

`Lyn.Runtime.Page` manages request-scoped `<head>` tags, HTTP status codes, headers, and redirects during SSR. When `Page.title(...)`, `Page.head(...)`, `Page.redirect(...)`, or `Page.path` reads reactive state, or is in an `if` that does, Lyn also keeps it live in the browser! (What `Page.head(...)` gets there has to be a string, not JSX.)

```csharp
// ui/pages/inbox.lyncs
public LynNode InboxPage() {
    int unread = state(3);
    Page.title($"Inbox ({unread})");           // updates <title> during SSR AND live in browser!
    Page.meta("description", "Team messages");
    Page.meta("og:title", "Team Inbox", isProperty: true);
    Page.header("Cache-Control", "private, no-store");

    return (
        <section class="card">
            <h1>Unread Messages: {unread}</h1>
            <p>Current route: <code>{Page.path}</code></p>
            <button onClick={() => { unread = Math.Max(0, unread - 1); }}>Mark 1 Read</button>
        </section>
    );
}
```

### Complete `Page.*` API Reference

| Member | Runs On | Behavior |
| --- | --- | --- |
| `Page.title(value)` | SSR + Browser | Sets `<title>` during SSR; updates `document.title` reactively in browser when reading state |
| `Page.meta(name, content, isProperty: false)` | SSR | Appends `<meta name="..." content="..." />` (or `property="..."` for Open Graph when `isProperty: true`) |
| `Page.head(html)` | SSR + Browser | Appends raw `<head>` tag HTML (e.g. canonical `<link>` or stylesheet) |
| `Page.path` | SSR + Browser | Current request path on server; `location.pathname` in browser |
| `Page.query(key, fallback = "")` | SSR | Reads a URL query string parameter safely |
| `Page.status(code)` | SSR | Overrides HTTP status code (e.g. `404`, `410`) |
| `Page.notFound()` | SSR | Sets HTTP `404` and renders `not_found.lyncs` if present |
| `Page.header(name, value)` | SSR | Adds a custom HTTP response header |
| `Page.redirect(url, statusCode = 302)` | SSR + Browser | Redirects **within your site**: a local path (`/inbox`), or an absolute `http://` / `https://` URL for this request's own host or a host in `lyn.json` `"redirect_hosts"`. Any other host sends the user to `/` (with a `[lyn]` log line on the server; the browser refuses another origin too). `javascript:`, a backslash, or control characters (CR, LF, tab...) give HTTP `400` |
| `Page.redirectExternal(url, statusCode = 302)` | SSR | Redirects to **another site on purpose** (`http://` / `https://` only, otherwise HTTP `400`). Also `Page.RedirectExternal(...)` |
| `Page.RedirectLocal(target, fallback = "/", statusCode = 302)` | SSR | Open-redirect-safe redirect: allows **only** same-origin paths starting with a single `/` |

> **Security Default (`Page.RedirectLocal`):**
> After a user logs in from `/login?next=...`, never pass the raw `next` query parameter to `Page.redirect(next)` — an attacker could craft `/login?next=//evil.com` or `/login?next=https://phishing.test`. Always call `Page.RedirectLocal(next, fallback: "/dashboard")` (also available as `Page.redirectLocal(...)`). It strips external hosts, protocol-relative `//` URLs, backslashes, and control characters, falling back safely to `"/dashboard"`.

### Redirecting to Another Site (`Page.redirectExternal`)

`Page.redirect` keeps users on your site, so a bug or a crafted link can't turn your app into a springboard to a phishing page. When you *do* mean to send someone elsewhere, say so:

```csharp
// ui/pages/checkout/pay.lyncs
public LynNode PayPage(string orderId = "") {
    // Fixed, trusted destination: leave the site on purpose
    Page.redirectExternal($"https://pay.example.com/checkout?order={Uri.EscapeDataString(orderId)}");
    return rawHtml("");
}
```

If you redirect to the same partner host often, you can list it in `lyn.json` instead and keep using `Page.redirect`:

```json
{ "redirect_hosts": ["pay.example.com"] }
```

| Call | Result |
| --- | --- |
| `Page.redirect("/inbox")` | `302` to `/inbox` |
| `Page.redirect("https://myapp.example/inbox")` (request host is `myapp.example`) | `302` to that URL |
| `Page.redirect("https://pay.example.com/x")` with `"redirect_hosts": ["pay.example.com"]` | `302` to that URL |
| `Page.redirect("https://evil.example/")` | `302` to `/`, plus a server log line naming the host |
| `Page.redirect("/\\evil.example")` | HTTP `400` (browsers read `\` as `/`, which would make it `//evil.example`) |
| `Page.redirectExternal("https://evil.example/")` | `302` to that URL (you asked for it, so only pass trusted URLs) |

> Never pass a URL from the query string (`?next=...`, `?return=...`) to `Page.redirectExternal`. Use `Page.RedirectLocal(next, fallback: "/")` for those.

---

## 5. SPA Navigation & Shallow History (`navigate()`)

By default (`"navigation": "spa"` in `lyn.json`), clicking any same-origin `<a href="...">` link:
1. Fetches the destination page HTML in the background.
2. Merges `<title>` and `<head>` metadata.
3. Swaps only the innermost changed `<lyn-slot>` so shared layouts do not blink or lose scroll/state.
4. Loads the runtime module files (`blocks.js`, `call.js`, ...) the target page has and the current one doesn't, once each, then hydrates its new islands, and re-renders islands that read `Page.path` (a layout's active link follows the route). Each module is a file of its own under `/_lyn/assets`, which the browser caches (`?v=` changes with the runtime). The state of the new islands replaces any state of the same island ids.

To opt a single link out of SPA swapping, add `target="_blank"` or `data-lyn-no-spa`. To disable SPA globally and use traditional full-page loads (0 JS on static pages), set `"navigation": "mpa"` in `lyn.json`.

### Programmatic Navigation (`navigate()`)

Call `navigate(url, options)` inside browser event handlers:

```csharp
// Standard SPA navigation (fetches page and swaps <lyn-slot>)
navigate("/products/green-tea");

// Shallow URL update (updates browser address bar via History API without server fetch)
navigate("/board?filter=done", dict("shallow", true));

// Shallow replace (updates URL without adding a Back-button entry)
navigate("/board?tab=metrics", dict("shallow", true, "replace", true));

// Force full browser reload (useful right after login or logout)
navigate("/", dict("reload", true));
```

---

## 6. Protecting Pages with `[Auth]` & `[Permission]`

Add `[Auth]`, `[Auth("admin")]`, or `[Permission("reports.view")]` directly above a page component:

```csharp
// ui/pages/admin_reports.lyncs
[Auth("reports.view")]
public LynNode ReportsPage() {
    Page.title("Quarterly Reports");
    return <section class="card"><h1>Confidential Reports</h1></section>;
}
```

- If a guest visits an `[Auth]` page and the app has a page `/login` (or `"login_path"` in `lyn.json` names another address), Lyn redirects to `/login?next=%2Fadmin_reports`.
- Without either, or with `"login_path": ""`, unauthenticated guests receive HTTP `401` and unauthorized signed-in users receive HTTP `403`, both with `Cache-Control: no-store`.
- `[RateLimit(Max = 30, Per = 60)]` above a page component limits how often one client IP may load it: the 31st request in 60 seconds gets HTTP `429` with a `Retry-After` header. (Builds older than `v0.1.0` ignored `[RateLimit]` on pages.)

---

## Where Does Each Line Run?

| Feature | Server SSR | Browser JS |
| --- | --- | --- |
| Route matching (`ui/pages/**/*.lyncs`, `[Route]`) | Matches URL & extracts params | `nav.js` intercepts internal `<a>` clicks in SPA mode |
| `layout.lyncs` wrapping | Wraps page output in `<lyn-slot>` | Unchanged outer layouts stay mounted during SPA swaps |
| `Page.title($"Inbox ({unread})")` | Emits initial `<title>` in `<head>` | Updates `document.title` when `unread` state changes |
| `Page.RedirectLocal(next)` | Sends HTTP `302 Location` | Never runs in browser; server enforces safety before HTML is sent |
| `navigate("/items", dict("shallow", true))` | Calls `Page.redirect` if invoked during SSR | Calls `history.pushState` cleanly in browser |

---

## Common Mistakes & Troubleshooting

**My page under `ui/pages/products/detail.lyncs` did not match `/products/42`**
Dynamic segments require square brackets in the filename (`ui/pages/products/[id].lyncs`) or an explicit `[Route("/products/{id}")]` attribute on the component.

**`Page.redirect(...)` ran, but the page still rendered content after it**
`Page.redirect(...)` records the redirect on `Page.State` — it does not exit your C# method early. Return immediately afterward (`Page.redirect("/login"); return rawHtml("");`) so expensive queries below it do not run.

**Two components in one page file — the wrong one rendered**
For file-based pages without `[Route]`, Lyn routes to the **last capitalized component** declared in that file. Put small helper components above your main page component (or move shared helpers into `ui/components/`).

**Active nav link doesn't highlight on SPA navigation**
Read `Page.path` inside your nav component (`class={eq(Page.path, "/about") ? "active" : ""}`). Reading `Page.path` makes the component automatically re-evaluate on every SPA route change.

---

## Practice Exercise (Try It Yourself)

1. Create `ui/pages/docs/[...slug].lyncs` with `public LynNode DocsCatchAll(string slug = "intro")` that displays the breadcrumb segments using `split(slug, "/")` and `map(...)`.
2. Add a `<button onClick={() => { navigate("/docs/getting-started/install"); }}>Jump to Install</button>`.
3. Verify the route appears in `./bin/lyncs list` and test both `/docs/intro` and `/docs/a/b/c` in the browser.

---

## Next Steps

- [Shared Context & Z-Index](context.md) — share state like dark mode or cart items across layout and page islands.
- [JSON & Multipart Endpoints](endpoints.md) — build `/api/*` endpoints alongside your pages.
- [Auth, OAuth 2.0 PKCE, Validation & Middleware](auth-and-middleware.md) — wire up `/login` and `login_path`.
