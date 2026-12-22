# ASP.NET Core & Razor Integration (`AspNetCoreAdapter`)

**What You'll Learn:** How to adopt Lyn C# gradually inside an existing ASP.NET Core Minimal API, MVC, or Razor Pages application without rewriting your routes or controllers, how `AspNetCoreAdapter` bridges `HttpContext` with zero external NuGet dependencies, how to drop interactive `.lyncs` islands into `.cshtml` Razor views, and how hot reload works right inside `dotnet run`.

---

## Plain-English Mental Model: Islands Inside Existing ASP.NET Core

Already have an ASP.NET Core app with Entity Framework Core, ASP.NET Identity, controllers, and Razor views — and want reactive UI widgets (like a sortable `DataTable`, Drag-and-Drop board, or file uploader with live progress) without introducing Node.js, npm, React, or Blazor Server WebSockets?

`Lyn.Integration.AspNetCoreAdapter` lets ASP.NET Core stay in charge of Kestrel, TLS, HTTP/2, auth middleware, and Razor views, while Lyn C#:
1. Intercepts `/_lyn/*` requests (`/_lyn/rpc`, `/_lyn/live`, `/_lyn/assets/*`, `/_lyn/studio`, `/_lyn/admin`) via one middleware line.
2. Renders interactive `.lyncs` islands directly inside any `.cshtml` file via `@Html.Raw(lynView.Render("ComponentName", props))`.
3. Emits the exact deduplicated, tree-shaken JS tags once before `</body>` via `@Html.Raw(lynView.Scripts())`.

Because `AspNetCoreAdapter` interacts with `Microsoft.AspNetCore.Http.HttpContext` using reflection, referencing `Lyn.Cs` keeps **zero extra NuGet dependencies**.

---

## Step 1: Wire `AspNetCoreAdapter` into `Program.cs`

Add a project reference to `Lyn.Cs` (or the `Lyn.Cs` package), place your `.lyncs` components in `ui/components/` (and optional `lyn.json` in your content root), and wire `Program.cs`:

```csharp
using System.Security.Claims;
using Lyn.Admin;
using Lyn.Integration;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorPages();

// Load your .lyncs project once as a singleton
var lyn = AspNetCoreAdapter.FromDir(builder.Environment.ContentRootPath);

// Optional: enable /_lyn/admin (in production, configure Ability / Guard / Authenticate!)
lyn.App.Admin(new AdminPanel.Config {
    Title = "My ASP.NET Admin",
    Ability = builder.Environment.IsDevelopment() ? null : "admin",
    AllowLoopbackDev = builder.Environment.IsDevelopment()
});

builder.Services.AddSingleton(lyn);

var app = builder.Build();
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();

// Forward /_lyn/* requests (RPC, Live SSE, Assets, Studio, Admin) to LynApp
// Place AFTER UseAuthentication() so httpContext.User is populated!
app.Use(async (httpContext, next) => {
    Dictionary<string, object?>? user = null;
    if (httpContext.User?.Identity?.IsAuthenticated == true) {
        user = new Dictionary<string, object?> {
            ["id"] = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? httpContext.User.Identity.Name,
            ["name"] = httpContext.User.Identity.Name,
            ["email"] = httpContext.User.FindFirstValue(ClaimTypes.Email),
            ["role"] = httpContext.User.FindFirstValue(ClaimTypes.Role)
        };
    }

    bool handled = await lyn.TryHandleHttpContextAsync(
        httpContext,
        currentUser: user,
        handleOnlyLynPrefix: true // set false to also serve Lyn ui/pages/* & [Route] endpoints
    );
    if (!handled) await next();
});

app.MapRazorPages();
app.Run();
```

---

## Step 2: Embed `.lyncs` Islands Inside Any Razor View (`.cshtml`)

Inject `AspNetCoreAdapter`, create one per-request `ViewHelper` (so island IDs, shared `context()`, and tree-shaken scripts deduplicate cleanly across multiple islands on the same page), render your components, and output `Scripts()` once before `</body>`:

```html
@* Pages/Orders.cshtml *@
@inject Lyn.Integration.AspNetCoreAdapter Lyn
@{
    var user = User?.Identity?.IsAuthenticated == true
        ? new Dictionary<string, object?> { ["id"] = User.Identity.Name, ["name"] = User.Identity.Name }
        : null;
    var lynView = Lyn.NewViewHelper(currentUser: user);
}

<h1>Order Dashboard</h1>

<!-- Island 1: interactive board rendered with SSR + hydration -->
@Html.Raw(lynView.Render("TaskBoard", new Dictionary<string, object?> {
    ["team"] = "Fulfillment"
}))

<!-- Island 2: shares the exact same ComponentContext & deduplicated scripts -->
@Html.Raw(lynView.Render("DataTable", new Dictionary<string, object?> {
    ["rows"] = Model.OrderRows,
    ["columns"] = Model.OrderColumns,
    ["title"] = "Recent Orders"
}))

<!-- Emit runtime + tree-shaken __pe.cs.* helpers + component JS once -->
@Html.Raw(lynView.Scripts())
```

### Partial Views & Self-Contained Fragments

If you are rendering a single Razor partial view (for example returned from an HTMX or controller action), use `RenderWithScripts(...)`:

```html
@Html.Raw(lynView.RenderWithScripts("Counter", new Dictionary<string, object?> { ["start"] = 10 }))
```

---

## Step 3: Hot Reload Inside `dotnet run`

In development (`lyn.App.Config.Dev == true`), every call to `lynView.Render(...)` and `lyn.TryHandleHttpContextAsync(...)` checks `.lyncs` file modification timestamps via `Project.ReloadIfChanged()`.

When you save a `.lyncs` file:
1. Roslyn recompiles the updated `.lyncs` files in-process into a fresh collectible `AssemblyLoadContext`.
2. The old assembly context is unloaded cleanly.
3. Refreshing your Razor page renders the updated component immediately — **without restarting `dotnet run` or rebuilding your ASP.NET Core project**!

---

## Step 4: Sharing Your Database & Minimal APIs

Because `LynDb.ConnectAdo(DbConnection)` accepts any standard ADO.NET connection, your `.lyncs` server functions can query the exact same SQL Server, PostgreSQL, or SQLite database your ASP.NET Core app already uses (and can also share plain C# services inside `src/`).

You can also return a rendered `.lyncs` page directly from a Minimal API route:

```csharp
app.MapGet("/widget-preview", (AspNetCoreAdapter lyn) => {
    var view = lyn.NewViewHelper();
    string html = $"<!doctype html><html><body>{view.RenderWithScripts("Counter")}</body></html>";
    return Results.Content(html, "text/html; charset=utf-8");
});
```

---

## `AspNetCoreAdapter` API Reference

| Member | Behavior |
| --- | --- |
| `new AspNetCoreAdapter(LynApp app)` / `AspNetCoreAdapter.FromDir(dir)` | Creates an adapter wrapping a `LynApp` singleton |
| `adapter.App` | Exposes the underlying `LynApp` (to register middleware, `Admin`, `LiveHub` guards, etc.) |
| `adapter.TryHandleHttpContextAsync(httpContext, currentUser, handleOnlyLynPrefix)` | Dispatches an ASP.NET Core `HttpContext` to `LynApp`; returns `false` to fall through when `handleOnlyLynPrefix: true` and path does not start with `/_lyn/` |
| `adapter.NewViewHelper(currentUser = null)` | Creates a per-request `ViewHelper` sharing one `ComponentContext` |
| `view.Render(componentName, props = null)` | Renders SSR HTML (with island marker + JSON state script) and tracks required JS modules |
| `view.Scripts()` | Emits deduplicated `<script>` tags for `lyn.js`, required runtime modules, tree-shaken `__pe.cs.*`, and registered components |
| `view.RenderWithScripts(componentName, props = null)` | Convenience helper combining `Render` + `Scripts` |

---

## Common Mistakes & Troubleshooting

**Razor prints literal `<section data-pe-id="i1">` text on screen instead of HTML**
Razor auto-escapes plain `@lynView.Render(...)`. Always wrap Lyn output in `@Html.Raw(lynView.Render(...))` and `@Html.Raw(lynView.Scripts())` — Lyn has already HTML-escaped every `{expr}` safely inside your `.lyncs` component!

**My `.lyncs` island renders visually, but clicking buttons does nothing**
Check two things: (1) make sure `@Html.Raw(lynView.Scripts())` is called at the bottom of your view or `_Layout.cshtml`, and (2) confirm `lyn.TryHandleHttpContextAsync(...)` is registered in `Program.cs` so `/_lyn/assets/lyn.js` and `/_lyn/rpc` are served (check browser DevTools Network tab for `404` on `/_lyn/assets/lyn.js`).

**`[Auth]` inside a `.lyncs` RPC returns `401` even though I am signed into ASP.NET Core**
Make sure `app.Use(async (httpContext, next) => ...)` is registered **after** `app.UseAuthentication()`, and pass a `Dictionary<string, object?>` populated from `httpContext.User` as `currentUser` (not a raw `ClaimsPrincipal` which cannot be JSON-serialized cleanly into sessions or RBAC inspection).

**`[RateLimit]` treats every visitor as the same person behind Nginx or a load balancer**
Lyn reads `HttpContext.Connection.RemoteIpAddress` and `Request.IsHttps` from ASP.NET Core. If a proxy sits in front, either list it in `lyn.json` `"trusted_proxies"` (then Lyn reads `X-Forwarded-For` / `X-Forwarded-Proto` from it), or turn on ASP.NET Core's own forwarded-headers middleware (`app.UseForwardedHeaders(...)`) before the Lyn handler so `RemoteIpAddress` and `IsHttps` are already the visitor's (in production; see the next point). When Kestrel listens on a Unix socket there is no address: such requests don't count as local, so Studio and the quick Admin sign-in stay closed. See [Behind a Proxy](auth-and-middleware.md#behind-a-proxy-trusted_proxies--the-real-client-ip).

**Studio is a `404`, and the Admin Console asks me to sign in, with `app.UseForwardedHeaders(...)`**
That middleware (also turned on by `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, and by IIS or IIS Express with out-of-process hosting) puts an address from `X-Forwarded-For` in place of the one that connected, and may drop the visitor's own from the list. Lyn sees that it did (`X-Original-For`) and no longer takes such a request for [yours, at this computer](studio-lsp-testing.md#who-counts-as-this-computer). In development, open the app at Kestrel's own port, or leave the middleware off: `if (!app.Environment.IsDevelopment()) app.UseForwardedHeaders(...);`. Don't rename its `OriginalForHeaderName` or `OriginalHostHeaderName`: Lyn looks for the default names. On Kestrel, Lyn asks the server itself which address connected; on another server, code of your own that sets `Connection.RemoteIpAddress` from a header must not run in development.

**`413 Request body too large` from `/_lyn/rpc`**
RPC calls and JSON bodies are limited to 1 MiB (`"max_json_bytes"` in `lyn.json`), separately from Kestrel's own limit. The adapter reads at most the limit plus one byte, so a huge body is refused without being loaded into memory.

**Razor routes are hijacked when `handleOnlyLynPrefix: false`**
Setting `handleOnlyLynPrefix: false` sends every path into `LynApp` (which returns its own 404 for unknown routes). Keep `handleOnlyLynPrefix: true` when ASP.NET Core owns your page routes and Lyn only powers embedded islands and `/_lyn/*`.

---

## Practice Exercise (Try It Yourself)

1. In an ASP.NET Core Razor Pages app, create `ui/components/FeedbackBox.lyncs` with a `public Dict submitFeedback(string message)` RPC and an interactive form.
2. Embed `@Html.Raw(lynView.Render("FeedbackBox"))` and `@Html.Raw(lynView.Scripts())` inside `Pages/Index.cshtml`.
3. Run `dotnet run`, submit feedback, and inspect the request in `http://127.0.0.1:<port>/_lyn/studio`.

---

## Next Steps

- [Limits & Trade-offs](limits.md) — understand `DevServer` vs. ASP.NET Core / Kestrel for production traffic.
- [Admin Console (`/_lyn/admin`) & Granular RBAC](admin.md) — mount `/_lyn/admin` directly on your ASP.NET Core app.
- [Lyn Studio, Hot Reload, LSP 3.17 & Testing](studio-lsp-testing.md) — test your integrated `LynApp` in milliseconds.
