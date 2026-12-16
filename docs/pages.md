# Pages, Layouts & SPA Navigation

Every `.lyncs` file inside `ui/pages/` automatically maps to a URL route — or you can bind any explicit path with `[Route(...)]`.

---

## 1. File-Based Routing

| File Path | URL Pattern | Route Parameters |
|-----------|-------------|------------------|
| `ui/pages/index.lyncs` | `/` | *(none)* |
| `ui/pages/about.lyncs` | `/about` | *(none)* |
| `ui/pages/blog/index.lyncs` | `/blog` | *(none)* |
| `ui/pages/products/[id].lyncs` | `/products/{id}` | `id` passed as component parameter |
| `ui/pages/docs/[...slug].lyncs` | `/docs/{*slug}` | `slug` receives remaining path segments (`guides/intro`) |

Route parameter names automatically bind to your page component's typed parameters:

```csharp
// ui/pages/products/[id].lyncs
public LynNode ProductPage(int id) {
    Page.title($"Product #{id}");
    return <main><h1>Product #{id}</h1></main>;
}
```

### Explicit `[Route]` Override

Use `[Route("/...")]` on any page component to override its file path:

```csharp
[Route("/p/{slug}")]
public LynNode ShowPost(string slug) {
    Page.title(slug);
    return <article><h1>{slug}</h1></article>;
}
```

---

## 2. Nested `layout.lyncs` & Custom `not_found.lyncs`

### Layouts (`layout.lyncs`)

Place `layout.lyncs` in `ui/pages/` (or any subfolder like `ui/pages/dashboard/layout.lyncs`). Lyn C# nests every ancestor layout from outermost to innermost and passes the child page as `children`:

```csharp
// ui/pages/layout.lyncs
public LynNode Layout(LynNode children) {
    return (
        <div class="shell">
            <header>
                <a href="/">Home</a>
                <a href="/about">About</a>
            </header>
            <main>{children}</main>
        </div>
    );
}
```

### Custom 404 (`not_found.lyncs`)

Place `ui/pages/not_found.lyncs` to render a branded 404 page whenever no route matches:

```csharp
// ui/pages/not_found.lyncs
public LynNode NotFound() {
    Page.title("404 — Not Found");
    return <main><h1>Page not found</h1><a href="/">Go home</a></main>;
}
```

---

## 3. Document Head, Status & Redirects (`Page.*`)

`Page` controls the HTML `<head>`, HTTP status code, and redirects during SSR — and `Page.title()` / `Page.head()` / `Page.redirect()` also update live in the browser when driven by reactive state!

```csharp
public LynNode InboxPage() {
    int unread = state(3);
    Page.title($"Inbox ({unread})");            // reactive! updates document.title on state change
    Page.meta("description", "Team inbox");
    Page.head("<link rel=\"stylesheet\" href=\"/style.css\" />");

    return <main><h1>Unread: {unread}</h1></main>;
}
```

### Safe Redirects (`Page.RedirectLocal`)

- `Page.redirect("/login", 302)` — redirects on SSR or navigates in the browser.
- `Page.RedirectLocal(nextUrl, fallback: "/")` — refuses protocol-relative (`//evil.com`) and external (`https://evil.com`) URLs to prevent open-redirect vulnerabilities, falling back safely to `"/"`.
- `Page.status(410)` — sets the HTTP response status code during SSR.
- `Page.path` — reads the current request path on the server and `location.pathname` in the browser.

---

## 4. SPA Navigation & Shallow History

By default (`"navigation": "spa"` in `lyn.json`), same-origin `<a href="...">` links fetch the target page and swap `<lyn-slot>` in place without full page reloads, preserving scroll and layout chrome. Set `"navigation": "ssr"` in `lyn.json` for traditional full-page loads.

From event handlers, call `navigate(url, options)`:

```csharp
// Standard SPA navigation
navigate("/tasks/42");

// Shallow URL update (updates query/path via History API without server reload)
navigate("/board?filter=done", dict("shallow", true));

// Replace current history entry
navigate("/board?tab=metrics", dict("shallow", true, "replace", true));

// Force full browser reload (e.g., after login/logout)
navigate("/", dict("reload", true));
```
