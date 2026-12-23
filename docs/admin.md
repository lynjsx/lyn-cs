# Application Admin Console (`/_lyn/admin`) & Granular RBAC

**What You'll Learn:** How to turn your existing `.lyncs` endpoints and server functions into a complete, tabbed **Application Admin Console** at `/_lyn/admin` with 9 built-in renderers (KPI stats, searchable CSV-exportable tables, charts, audit logs, auto-generated forms, drag-and-drop CSV imports, and guarded actions), how the **fail-closed production guard** and built-in login work, and how **Granular RBAC Permission Objects** protect both your JSX UI (`permission="..."`, `isAllowed`, `is_allowed`) and your server endpoints (`[Permission]`).

---

## Plain-English Mental Model

Almost every real web app eventually needs an internal back-office panel so operators can view KPIs, search users, import CSV files, trigger maintenance tasks, and manage roles. Normally that means building a second frontend app from scratch.

**Lyn Admin (`/_lyn/admin`)** eliminates that boilerplate:
- Unlike **Lyn Studio** (`/_lyn/studio`, which is strictly development-only), **Lyn Admin works in both development and production** with built-in authentication, brute-force rate limiting (10 attempts / 60s), signed HttpOnly sessions, CSRF headers (`X-Lyn-Admin: 1`), and per-item RBAC.
- You annotate your C# endpoints or server functions with `[Admin(...)]` (or follow naming conventions like `/api/admin/*`), and `/_lyn/admin` builds the grouped tabs, forms, tables, charts, and CSV importer automatically.
- Full **9-guide interactive documentation** is also built right inside `/_lyn/admin` (pinned in the left sidebar **Documentation** dock and via the **Tab Docs** button in every group tab).

---

## 1. Enabling `/_lyn/admin` (Fail-Closed in Production)

In development (`lyncs serve --admin`, or automatically in dev whenever `[Admin]` items exist), `/_lyn/admin` is open without a sign-in to you, [at this computer](studio-lsp-testing.md#who-counts-as-this-computer), as long as the app has no accounts (no `users` table and no `LynAuth.RegisterUsers`) and no rule below. With accounts it asks you to sign in, and offers the quick sign-in. Until you set `LYN_ADMIN_PASSWORD` or another rule, it refuses everyone else with a `403`, on its sign-in page too.

In C# startup code, configure `app.Admin(...)` with `AdminPanel.Config`:

```csharp
using Lyn.Admin;
using Lyn.Http;

var app = LynApp.FromDir(Directory.GetCurrentDirectory());

// Option 1: Shorthand gated by LynAuth.Can("admin") ability
app.Admin(ability: "admin", title: "Acme Admin");

// Option 2: Full configuration object
app.Admin(new AdminPanel.Config {
    Title = "Acme Admin",
    Prefix = "/_lyn/admin",
    Ability = "admin",                         // or Guard = req => ..., or Authenticate = (id, pw, req) => ...
    BuiltInLogin = true,                       // serves /_lyn/admin/login (false renders 401/403 without login UI)
    RequireLogin = !app.Config.Dev,            // require login outside local dev
    AutoDiscover = true,                       // discover /api/admin/* and admin_* conventions
    IncludeAll = false,                        // set true to surface all endpoints & public RPCs
    AllowedHosts = new List<string> { "admin.acme.test" } // merged with LYN_ADMIN_HOSTS env var
});
```

> **Fail-Closed Production Guard:**
> When `LynConfig.IsProductionEnv()` is `true` (`LYN_ENV=production`, `APP_ENV=production`, `ASPNETCORE_ENVIRONMENT=production`, `DOTNET_ENVIRONMENT=production`, or `lyncs serve --prod`), calling `app.Admin()` **throws `InvalidOperationException`** unless at least one authentication guard is configured (`Guard`, `Ability`, `Authenticate`, `LYN_ADMIN_PASSWORD`, or `LYN_ADMIN_PASSWORD_HASH`).

### `AdminPanel.Config` Reference

| Property | Type | Default | Description |
| --- | --- | --- | --- |
| `Title` | `string?` | `"<name> Admin"` with `lyn.json`'s `"name"`, else `"Lyn Admin"` | Console heading shown in the top bar |
| `Prefix` | `string` | `"/_lyn/admin"` | Mount URL prefix (customize e.g. `"/internal/admin"`) |
| `Guard` | `Func<LynRequest, bool>?` | `null` | Explicit per-request predicate returning `true` to allow |
| `Ability` | `string?` | `null` | `LynAuth.Can(ability, user)` gate required for console access |
| `Authenticate` | `Authenticator?` | `null` | Custom login callback `(identifier, password, req) => userObjOrBool` |
| `BuiltInLogin` | `bool` | `true` | Enables built-in `/_lyn/admin/login` screen and `/api/login` |
| `RequireLogin` | `bool?` | `null` | Force login in dev (`true`) or let the developer at this computer in without one (`false`); `null` asks when the app has accounts or auth is configured |
| `AutoDiscover` | `bool` | `true` | Auto-discover convention endpoints/RPCs (`/api/admin/*`, `admin_*`) |
| `IncludeAll` | `bool` | `false` | Surface every endpoint and public RPC (except `Hidden = true`) |
| `AllowLoopbackDev` | `bool` | `false` | Let a visitor [at this computer](studio-lsp-testing.md#who-counts-as-this-computer) in without login in development. Not once `LYN_ADMIN_PASSWORD(_HASH)` is set (unless `RequireLogin = false`) |
| `AllowedHosts` | `List<string>` | empty | Host allowlist merged with comma-separated `LYN_ADMIN_HOSTS` |

---

## 2. Quickstart: Annotate Endpoints & Functions with `[Admin]`

Put `[Admin(...)]` and optional `[AdminField(...)]` attributes directly above any `[Route]` endpoint, public RPC, or admin-only plain function in a `.lyncs` file:

```csharp
// ui/api/admin.lyncs

/// <summary>Live workspace KPIs rendered automatically when the Dashboard tab opens.</summary>
[Route("/api/admin/kpis", "GET")]
[Admin(Group = "Dashboard", Type = AdminType.Stats, Title = "Workspace KPIs", Order = 1, GroupOrder = 1)]
public Dict adminKpis() {
    return dict(
        "healthy", true,
        "users", LynDb.Table("users").Count(),
        "openTickets", LynDb.Table("tickets").Where("status", "open").Count()
    );
}

/// <summary>Searchable, sortable, CSV-exportable user directory.</summary>
[Route("/api/admin/users", "GET")]
[Admin(Group = "Users", Type = AdminType.Table, Title = "All Users", Order = 1,
       Columns = new[] { "id", "name", "email", "role", "status" })]
[AdminField("role", Type = "select", Label = "Role Filter", Options = new[] { "=All", "admin=Admin", "lead=Lead", "member=Member" })]
public Dict adminListUsers(string role = "") {
    var q = LynDb.Table("users");
    if (!string.IsNullOrWhiteSpace(role)) q.Where("role", role);
    return dict("items", q.OrderBy("id", "DESC").Get());
}

/// <summary>Admin-only function: [Admin] without [Route] is never on /_lyn/rpc (a UI caller is a compile error).</summary>
[Admin(Group = "Users", Type = AdminType.Form, Title = "Create User", Order = 2, SubmitLabel = "Create Account")]
[AdminField("name", Type = "text", Label = "Full Name", Required = "true", Placeholder = "Ada Lovelace")]
[AdminField("email", Type = "email", Label = "Email", Required = "true", Placeholder = "ada@example.com")]
[AdminField("role", Type = "select", Label = "Role", Options = new[] { "member=Member", "lead=Lead", "admin=Admin" })]
[Auth("admin")]
public Dict createAdminUser(string name, string email, string role = "member") {
    var clean = validate(
        dict("name", trim(name), "email", lower(trim(email))),
        stringMap("name", "required|min:2", "email", "required|email")
    );
    long id = LynDb.Table("users").Insert(dict("name", clean["name"], "email", clean["email"], "role", role, "status", "active"));
    return dict("id", id, "name", clean["name"], "email", clean["email"], "role", role);
}

/// <summary>Bulk CSV upload with drag-and-drop preview, Dry Run toggle, and Download Template CSV.</summary>
[Route("/api/admin/users/import", "POST")]
[Admin(Group = "Users", Type = AdminType.Import, Title = "Import Users CSV", Icon = "upload", Order = 3,
       Columns = new[] { "name", "email", "role" })]
[AdminField("dryRun", Type = "checkbox", Label = "Dry run (validate only)", DefaultValue = "false")]
[Auth("admin")]
public Dict importUsersCsv(UploadedFile? file, bool dryRun = false) {
    if (file is null) throw new LynErrors.HttpError("CSV file is required", 400);
    string[] lines = file.TextContent().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    int totalRows = Math.Max(0, lines.Length - 1);
    return dict("dryRun", dryRun, "totalRows", totalRows, "imported", dryRun ? 0 : totalRows);
}

/// <summary>Destructive operational action with inline amber confirmation prompt.</summary>
[Admin(Group = "Maintenance", Type = AdminType.Action, Title = "Prune Expired Sessions",
       Confirm = "Remove expired sessions now?", Danger = true, SubmitLabel = "Run Prune")]
[Auth("admin")]
public Dict pruneSessions(int olderThanDays = 30) {
    return dict("ok", true, "pruned", 0, "olderThanDays", olderThanDays);
}
```

---

## 3. How Discovery & Smart Inference Work

### 4 Ways Items Appear in `/_lyn/admin`

| Source | Item ID Prefix | Transport | How to Declare | Publicly Exposed? |
| --- | --- | --- | --- | --- |
| **HTTP Endpoints** | `endpoint:METHOD:/path` | Direct HTTP or multipart | Add `[Admin]` alongside `[Route("/api/...")]` | At its `[Route]` URL |
| **Public RPC Functions** | `rpc:fnName` | `POST /_lyn/rpc` | A server function browser code calls, found by `AutoDiscover` (admin-like name) | Via `/_lyn/rpc` |
| **Admin-Only Functions** | `admin_rpc:fnName` | `POST /_lyn/admin/api/invoke` | Add `[Admin]` to a `.lyncs` method with no `[Route]` (browser code calling it is a compile error) | **Admin only** (never on `/_lyn/rpc`) |
| **Programmatic Callables** | `registered:id` | `POST /_lyn/admin/api/invoke` | Call `AdminRegistry.Register(...)` in startup C# | **Admin only** |

### Automatic Convention Discovery (`AutoDiscover = true`)

Even without an explicit `[Admin]` attribute, a `[Route]` endpoint or public RPC is auto-discovered when **any** of these match:
- Route path equals or starts with `/admin` or `/api/admin`, or contains `/admin/`.
- Function name starts with `admin_` or camelCase `admin` followed by an uppercase letter (e.g. `adminListUsers`).
- Function declares `[Auth("...")]` containing `"admin"` (e.g. `[Auth("admin")]`, `[Auth("billing.admin")]`).

Plain `.lyncs` helper methods without `[Route]` or UI callers are **never** guessed by convention — they only appear when explicitly annotated with `[Admin]`. To exclude a specific route that matches convention, add `[Admin(Hidden = true)]`.

### Smart Metadata Inference

When omitted on convention-discovered items, `AdminPanel` infers defaults cleanly:

| Property | Automatic Inference Rule |
| --- | --- |
| `Group` | First non-placeholder URL segment after skipping `api` and `admin` (e.g. `/api/admin/reports/summary` becomes **Reports**); fallback **General** |
| `Type` | Upload + `import`/`csv`/`bulk` -> `import`; `stats`/`metrics`/`kpi`/`summary`/`overview`/`counts` -> `stats`; `audit`/`log`/`events`/`history` -> `log`; `chart`/`breakdown`/`series`/`trend` -> `chart`; `health`/`status`/`info`/`config`/`detail`/`get_`/`show_` -> `detail`; HTTP `GET` or `list_`/`search_`/`find_`/`fetch_` -> `table`; HTTP `DELETE` or `delete_`/`remove_`/`purge_`/`prune_`/`flush_`/`revoke_` -> `action`; else `form` if parameters exist, otherwise `action` |
| `Danger` & `Confirm` | Auto-enabled on HTTP `DELETE` or names containing `delete`, `remove`, `purge`, `prune`, `flush`, `revoke`, `reset`, `drop`, `destroy`, `ban`, or `suspend` |
| `Title` | Humanized method name (e.g. `listAdminUsers` becomes **List Admin Users**) |
| `Description` | Extracted from leading `/// <summary>` or `//` comment above the method |
| `AutoLoad` | `true` for `table`, `stats`, `chart`, `log`, `detail` when no required parameter lacks a default; `false` for `custom`, `form`, `action`, `import` |
| `Ability` | Falls back to `[Auth("...")]` ability or the first enforced `[Permission("...")]` key |

---

## 4. `[Admin]`, `[AdminField]`, `AdminGroups` & `AdminRegistry` Reference

### `[Admin(...)]` Properties

| Property | Type | Default | Description |
| --- | --- | --- | --- |
| `Group` | `string` | `"General"` | Top-level sidebar tab name |
| `Type` | `string` | `AdminType.Action` | One of the 9 `AdminType.*` constants |
| `Title` | `string?` | `null` | Card heading (defaults to humanized method name) |
| `Description` | `string` | `""` | Card subtitle (falls back to leading doc comment) |
| `Icon` | `string` | `""` | Built-in SVG icon key (zero emojis) |
| `Order` | `int` | `100` | Sort order inside its group tab (lower first) |
| `GroupOrder` | `int` | `int.MinValue` | Optional tab sort priority when `AdminGroups.Group` is not set |
| `Ability` | `string?` | `null` | Per-item `LynAuth.Can` gate (hides from schema and returns `403` on invoke) |
| `Columns` | `string[]` | empty | Preferred column order for `Table`, or CSV template header row for `Import` |
| `Confirm` | `string?` | `null` | Inline amber confirmation prompt before executing |
| `Danger` | `bool` | `false` | Destructive red submit/action button styling |
| `AutoLoad` | `string?` | `null` | `"false"`: the panel waits for its button. `"true"` changes nothing for `custom`, `form`, `action` and `import`, which never load by themselves |
| `SubmitLabel` | `string?` | `null` | Custom button label |
| `Hidden` | `bool` | `false` | Exclude from `/_lyn/admin` even if conventions match |

### `[AdminField("paramName", ...)]` (Repeatable)

Override form inputs generated from C# parameters with `Type`, `Label`, `Placeholder`, `Help`, `DefaultValue`, `Required` (`"true"` or `"false"`), `Min`, `Max`, `Step`, `Rows`, and `Options` (e.g. `new[] { "low=Low", "high=High" }` or `new[] { "a", "b" }`). `Type` chooses only the input: the value is still sent as the parameter's own type (an `int` parameter shown as a `select` gets a number).

### Built-In SVG Icon Keys (Zero Emojis)

`dashboard`, `users`, `tasks`, `settings`, `table`, `stats`, `chart`, `form`, `action`, `log`, `detail`, `import`, `upload`, `download`, `shield`, `database`, `mail`, `key`, `layers`, `folder`, `terminal`, `spreadsheet`, `book`, `custom`.

### Configuring Groups & Registering Plain C# Handlers Outside `.lyncs`

```csharp
using Lyn;

AdminGroups.Group("Dashboard", icon: "dashboard", order: 1, description: "Live KPIs and charts");
AdminGroups.Group("Users", icon: "users", order: 2, description: "Directory, accounts, and CSV import");
AdminGroups.Group("Maintenance", icon: "settings", order: 3, description: "Operational commands");

AdminRegistry.Register(
    id: "flush_cache",
    group: "Maintenance",
    type: AdminType.Action,
    title: "Flush Application Cache",
    handler: (args, req) => {
        Lyn.Cache.LynCache.Flush();
        return new Dictionary<string, object?> { ["flushed"] = true };
    },
    description: "Clears all cached keys immediately.",
    ability: "admin",
    confirm: "Flush all cached entries now?",
    danger: true,
    order: 10
);
```

---

## 5. All 9 Panel Types (`AdminType.*`) & Return Shapes

| Constant | String Value | Default Auto-Load | Rendered UI | Expected Return Shape |
| --- | --- | --- | --- | --- |
| `AdminType.Stats` | `"stats"` | Yes | KPI stat cards + boolean green/red coloring + nested sub-tables | Flat scalar `Dict` plus optional nested `List<Dict>` arrays |
| `AdminType.Table` | `"table"` | Yes | Searchable, sortable, paginated (25/page) table + Export/Import CSV | `List<Dict>`, or `Dict` wrapping `items`, `data`, `rows`, `records`, `entries`, `logs`, `events`, `users`, `tasks`, or `results` |
| `AdminType.Chart` | `"chart"` | Yes | Proportional horizontal bar chart with share % and optional `color` | `List<Dict>` of `label`, `value`, optional `color`, or flat `{ key: number }` `Dict` |
| `AdminType.Log` | `"log"` | Yes | Chronological event/audit stream with live filter and status badges | `List<Dict>` of log entries (same wrapper unwrapping as `Table`) |
| `AdminType.Detail` | `"detail"` | Yes | Two-column key/value property inspector with formatted nested JSON | Any `Dict` |
| `AdminType.Form` | `"form"` | No | Auto-generated labeled typed form + inline HTTP `422` field errors | Any JSON value (auto-refreshes sibling auto-load panels in same group) |
| `AdminType.Import` | `"import"` | No | `.csv` dropzone, Paste CSV toggle, live preview table, Download Template CSV | Summary `Dict` (e.g. `dryRun`, `totalRows`, `imported`, `errors`) |
| `AdminType.Action` | `"action"` | No | Operational trigger card with optional `Danger` and inline `Confirm` | Any JSON summary (auto-refreshes sibling auto-load panels) |
| `AdminType.Custom` | `"custom"` | No | Smart fallback (table if rows, detail if map, else JSON) + Raw JSON toggle | Any JSON value |

### Semantic Status Badge Auto-Coloring

Cells matching common status values automatically render semantic badges:
- **Green**: `active`, `completed`, `ok`, `done`, `open`, `enabled`, `pass`, `admin`, `approved`, `true`
- **Amber**: `pending`, `warning`, `warn`, `medium`, `lead`, `delayed`, `in progress`, `draft`
- **Red**: `failed`, `error`, `deleted`, `blocked`, `suspended`, `rejected`, `critical`, `high`, `false`

### CSV Import & Table Pairing

When an `AdminType.Table` panel and an `AdminType.Import` panel share the same `Group`, the table toolbar automatically shows an **Import CSV** button beside **Export CSV**. Declaring `Columns = new[] { "name", "email", "role" }` on `AdminType.Import` generates a one-click **Download Template CSV** button.

---

## 6. Built-In Login, Localhost Quick Sign-In & Security Headers

`/_lyn/admin/login` provides a zero-dependency login UI backed by `POST /_lyn/admin/api/login` (rate-limited at **10 attempts per 60 seconds per client IP**, an IPv6 client by its `/64` network, and at **20 failed attempts per 10 minutes per account** wherever they come from; behind a proxy set [`trusted_proxies`](auth-and-middleware.md#behind-a-proxy-trusted_proxies--the-real-client-ip)) and `POST /_lyn/admin/api/logout` with an `HttpOnly`, `SameSite=Lax` signed cookie (`lyn_admin_session`, 8-hour TTL, `Secure` in production or on HTTPS).

The Admin cookie is signed for the `admin` purpose only: an app session cookie or a Bearer API token pasted into it is refused, and the Admin cookie doesn't work as an app session either. Logging out revokes the token on the server, so a copy of the cookie kept elsewhere stops working too. (After upgrading to `v0.1.0`, Admin users sign in once more.)

A session made with a database account follows that account: changing its password, role or deleting it counts on the next request. The per-account limit doesn't keep out someone who already signed in to that account from the same address since the server started.

Credentials are verified in this priority order:
1. Custom `Config.Authenticate` callback
2. Environment variables `LYN_ADMIN_PASSWORD_HASH` (PBKDF2) or `LYN_ADMIN_PASSWORD` + optional `LYN_ADMIN_USER` (defaults to `"admin"`)
3. Database `users` table / `LynAuth.Attempt(...)` (which takes the same time for unknown accounts, so attackers can't use timing to find usernames)

**Being signed in to your app is not enough to enter the console.** Without `Ability` or `Guard`, only an Admin session counts, and a database account gets one only with an admin role (`admin`, `super`, `superadmin`, `super_admin`, `owner`), the `*` permission or a passing `LynAuth.Can("admin", user)`. To let other accounts in, set `Ability`.

### Localhost Dev Quick Admin Sign-In

In development, `/_lyn/admin/login` displays a **Localhost Dev — Quick Admin Sign-In** picker for accounts whose `role` is `admin`, `super`, `superadmin`, `super_admin`, or `owner` (via `POST /_lyn/admin/api/dev-login`). It is there only when all of these hold, and answers HTTP `403` otherwise:

- the visitor is [at this computer](studio-lsp-testing.md#who-counts-as-this-computer), so not behind a tunnel;
- the console is opened at `localhost`, `*.localhost`, `127.x.x.x` or `[::1]` (a name in `studio_hosts` or `LYN_ADMIN_HOSTS` isn't enough);
- no `LYN_ADMIN_PASSWORD`, `LYN_ADMIN_PASSWORD_HASH`, `Guard`, `Ability` or `Authenticate` is set.

A session made this way works only while all of these still hold: not from another computer, and not once a password is set. In a test, send a `Host`: `t.PostJson("/_lyn/admin/api/dev-login", ..., new() { ["Host"] = "localhost", ["X-Lyn-Admin"] = "1" })`.

**To show the console to someone else** in development, use an HTTP tunnel (ngrok, cloudflared) and set `LYN_ADMIN_PASSWORD`. Raw TCP forwards (`ssh -R`, `ngrok tcp`) and proxies that pass on no address [can't be detected](studio-lsp-testing.md#who-counts-as-this-computer).

### Enforced Admin Security Headers & Checks

- Every `/_lyn/admin/api/*` request requires `X-Lyn-Admin: 1` and refuses `Sec-Fetch-Site: cross-site` with HTTP `403`.
- Every Admin response sets `Cache-Control: no-store`, `X-Frame-Options: DENY`, and `Content-Security-Policy: frame-ancestors 'none'`.
- A body that isn't a JSON object is answered with `400`, and a field of the wrong type, an unknown role or group id, or a permission key that can't be one with `422` and its reason.
- Underlying target methods' own `[Auth]`, `[Permission]`, and `[RateLimit]` attributes are always enforced on invoke.
- When an Admin action throws, the exception message is shown only in dev mode; in production the panel shows `Internal Server Error` and the details go to the server log.
- `Access-Control-*` headers added by app-wide `CorsMiddleware` are removed from Admin responses.

---

## 7. Granular RBAC — Permission Objects, Roles & User Groups

**Lyn Admin** includes a complete **Access Control (RBAC)** workspace (`/_lyn/admin#rbac/roles`) where administrators create **Roles**, toggle **Permission Objects** by category (or wildcards like `*` and `tasks.*`), organize **User Groups**, assign Roles to User Groups (only roles that exist), manage group memberships, and inspect any user's effective access live.

Entering the console isn't enough to use this workspace. It needs an admin role or `*`, or the **`admin.rbac`** permission. Someone with only `admin.rbac` can't hand out, change or delete anything that goes beyond what they hold themselves, nor touch system roles; they get HTTP `403`.

### 4 Ways Developers Define & Check Permission Objects

Permission Objects are automatically discovered across your entire `.lyncs` project (`Permissions.DiscoverInProject`) and listed under `/_lyn/admin#rbac/permissions`:

1. **Inline JSX element or component attribute (`permission="..."`)** — unauthorized elements are stripped completely during SSR and the `permission` attribute is **never** emitted into HTML:
   ```csharp
   <button permission="tasks.delete" class="danger" onClick={() => { deleteTask(id); }}>
       Delete Task
   </button>
   <BillingPanel permission="billing.view" />
   ```
2. **Component, route, or RPC attribute (`[Permission(...)]`)** — enforces access on SSR and RPC/endpoint calls:
   ```csharp
   [Permission("analytics.view", Label = "View Board Analytics", Group = "Analytics", Fallback = "")]
   public LynNode AnalyticsWidget() {
       return <section class="card"><h2>Board Velocity</h2></section>;
   }
   ```
3. **Imperative checks in component or server code (`isAllowed` and `is_allowed`)**:
   ```csharp
   bool canManage = isAllowed("board.manage_columns");
   if (!is_allowed("tasks.view")) return rawHtml("");
   ```
4. **Inline reactive JSX conditionals (`isAllowed` / `is_allowed`)**:
   ```csharp
   {isAllowed("tasks.create") ? <button onClick={() => { openForm = true; }}>New Task</button> : null}
   {is_allowed("tasks.export") ? <a href="/api/export">Export CSV</a> : <span>Read-only</span>}
   ```

### Wildcard & Combinator Syntax

| Pattern | Meaning |
| --- | --- |
| `*` | Superadmin wildcard — grants every permission |
| `tasks.*` or `tasks:*` | Prefix wildcard — grants `tasks.create`, `tasks.edit`, `tasks.delete`, etc. |
| OR expression (`tasks.edit` or `tasks.manage` separated by pipe) | Matches if the user holds **any** listed permission key |

> **What Reaches the Browser (Security):**
> When `Permissions.IsActive()` is true, Lyn evaluates the signed-in user's effective permission grants on the server and writes them once into `<meta name="lyn-permissions" content='["tasks.*","analytics.view"]' />` in pages whose browser code asks for one (other pages don't ask the database for them). Browser-rendered blocks use `__pe.cs.is_allowed(...)` against that list so UI state stays 100% consistent with SSR — while server-side `[Permission]` attributes always re-verify grants on the server before executing any RPC or endpoint.

### Programmatic RBAC API (`Lyn.Permissions`)

When `LynDb` is connected, `Permissions.EnsureTables()` automatically manages 7 normalized SQL tables: `lyn_permission_objects`, `lyn_roles`, `lyn_role_permissions`, `lyn_user_groups`, `lyn_user_group_members`, `lyn_group_roles`, and `lyn_user_roles`. Without a database, it falls back seamlessly to a thread-safe in-memory store.

```csharp
using Lyn;

// 1. Define custom Permission Objects
Permissions.Define(
    key: "tasks.export",
    label: "Export Tasks CSV",
    category: "Tasks",
    description: "Download task lists as CSV files."
);

// 2. Create Roles with exact keys or wildcards
var leadRole = Permissions.CreateRole(
    name: "Board Lead",
    slug: "lead",
    description: "Full task management and analytics.",
    permissions: new[] { "tasks.*", "analytics.view" }
);

// 3. Create User Groups linking Roles and User IDs
Permissions.CreateUserGroup(
    name: "Engineering Leads",
    slug: "engineering-leads",
    roleIds: new[] { (int)leadRole["id"]! },
    memberIds: new[] { "2", "5" }
);

// 4. Evaluate and inspect effective permissions
bool canDelete = Permissions.Allowed("tasks.delete", user);      // true (matched by tasks.*)
bool canAll = Permissions.AllowedAll(new[] { "tasks.create", "analytics.view" }, user);
Dictionary<string, object?> report = Permissions.InspectUser("2");
```

`LynAuth.Can(ability, user)` checks explicit `LynAuth.DefineGate` callbacks first and falls back to `Permissions.Allowed(ability, user)` automatically.

---

## Common Mistakes & Troubleshooting

**`Unguarded Lyn Admin ... is refused in production`**
In production mode (`LYN_ENV=production` or `--prod`), `app.Admin()` intentionally refuses to start without an auth guard. Pass `Ability`, `Guard`, or `Authenticate` in `AdminPanel.Config`, or set `LYN_ADMIN_PASSWORD_HASH`.

**`app.Admin(cfg => { ... })` fails to compile**
`app.Admin(...)` takes an `AdminPanel.Config` instance (`app.Admin(new AdminPanel.Config { Title = "Acme Admin", Ability = "admin" })`) or `(string ability, string title)`.

**`AdminGroups.Define(...)` fails to compile**
The method name is `AdminGroups.Group("Billing", icon: "layers", order: 2, description: "...")`.

**Calling `/_lyn/admin/api/schema` from `curl` returns `403 Missing X-Lyn-Admin: 1 header`**
Include `-H "X-Lyn-Admin: 1"` (or use `LynAppTester.AdminGet("/api/schema")` in tests, which adds it automatically).

**Hiding a button with `permission="tasks.delete"` without `[Permission]` on the RPC**
JSX `permission="..."` controls visibility in the UI, but a malicious user could still POST directly to `/_lyn/rpc`. Always pair `<button permission="tasks.delete">` with `[Permission("tasks.delete")]` on the `deleteTask` server method!

---

## Practice Exercise (Try It Yourself)

1. Run `./bin/lyncs serve --dir examples/taskboard --admin --port 8080` and open `http://127.0.0.1:8080/_lyn/admin`.
2. Explore the **Tasks** tab (KPI stats, searchable table, and CSV Import with **Dry run** checked), then open **Access Control (RBAC)** to inspect the auto-discovered `tasks.delete` Permission Object.
3. Add a new `[Admin(Group = "Tasks", Type = AdminType.Chart, Title = "Tasks by Column")]` method returning a `List<Dict>` of `dict("label", ..., "value", ..., "color", ...)` and watch the chart appear automatically.

---

## Next Steps

- [Auth, OAuth 2.0 PKCE, Validation & Middleware](auth-and-middleware.md) — set up users, sessions, and gates behind Admin.
- [Lyn Studio, Hot Reload, LSP 3.17 & Testing](studio-lsp-testing.md) — test Admin & RBAC APIs with `LynAppTester.AdminGet` / `AdminPost`.
- [ASP.NET Core & Razor Integration](aspnetcore.md) — mount `/_lyn/admin` inside an existing ASP.NET Core app.
