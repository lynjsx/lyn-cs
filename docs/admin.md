# Application Admin Console (`/_lyn/admin`) & Granular RBAC

Lyn C# includes a zero-boilerplate **Application Admin Console** (`/_lyn/admin`) and an end-to-end **Granular RBAC Permission Objects** engine spanning JSX markup, server endpoints, database persistence, and live admin management.

---

## 1. Enabling `/_lyn/admin` (Fail-Closed in Production)

```csharp
using Lyn.Admin;
using Lyn.Http;

var app = LynApp.FromDir(Directory.GetCurrentDirectory());

app.Admin(cfg =>
{
    cfg.Title = "Acme Admin";
    cfg.Prefix = "/_lyn/admin";
    cfg.Ability = "admin.access"; // or cfg.Guard = req => ... or cfg.Authenticate = (id, pw, req) => ...
    // Dev convenience: shows one-click Quick Admin Sign-In ONLY on localhost when Dev == true
    cfg.DevQuickLogin = app.Config.Dev;
});
```

> **Fail-Closed Production Guard:** When `app.Config.Dev == false`, calling `app.Admin()` **throws `InvalidOperationException`** unless at least one authentication guard is configured (`Guard`, `Ability`, `Authenticate`, `LYN_ADMIN_PASSWORD`, or `LYN_ADMIN_PASSWORD_HASH`).

Built-in admin login accepts credentials via `cfg.Authenticate`, `LynAuth.Attempt(...)`, or environment variables `LYN_ADMIN_USER` + `LYN_ADMIN_PASSWORD` / `LYN_ADMIN_PASSWORD_HASH`, protected by per-IP rate limiting.

---

## 2. Auto-Discovered `[Admin]` Tabs & 9 Typed Renderers

Annotate any `.lyncs` endpoint or server function with `[Admin(...)]` (and optional `[AdminField(...)]` attributes):

```csharp
/// <summary>Live board metrics shown at the top of the Workspace group.</summary>
[Admin(Group = "Workspace", Type = AdminType.Stats, Title = "Overview", Order = 1, GroupOrder = 1)]
public Dict boardStats() => dict(
    "cards", list(
        dict("label", "Open Tasks", "value", 14, "trend", "+2 today"),
        dict("label", "Completed", "value", 48, "tone", "ok")
    )
);

[Admin(Group = "Workspace", Type = AdminType.Table, Title = "All Tasks", Order = 2,
       Columns = new[] { "id", "title", "col", "assignee" })]
public List<Dict> listAllTasks() => LynDb.Table("tasks").OrderBy("id", "DESC").Get();

[Admin(Group = "Workspace", Type = AdminType.Import, Title = "Import CSV", Order = 3)]
[Route("/api/admin/tasks/import", Methods = new[] { "POST" })]
public Dict importTasksCsv(List<Dict> rows) {
    foreach (var r in rows) LynDb.Table("tasks").Insert(r);
    return dict("imported", rows.Count);
}

[Admin(Group = "Maintenance", Type = AdminType.Form, Title = "Broadcast Notice", Danger = false, SubmitLabel = "Send")]
[AdminField("message", Type = "textarea", Label = "Announcement", Required = true, Rows = 3)]
[AdminField("channel", Type = "select", Label = "Channel", Options = new[] { "all=All Users", "staff=Staff Only" })]
public Dict sendNotice(string message, string channel) => dict("sent", true, "channel", channel);
```

### All 9 Built-In Admin Renderers (`AdminType.*`)

| Renderer | Expected Return Shape | UI Behavior |
|----------|-----------------------|-------------|
| `AdminType.Table` | `List<Dict>` or `dict("rows", ..., "columns", ...)` | Searchable, sortable data grid + one-click **CSV Export** |
| `AdminType.Stats` | `dict("cards", list(dict("label", ..., "value", ..., "trend", ...)))` | KPI metric cards grid |
| `AdminType.Chart` | `dict("type", "bar"\|"line", "labels", [...], "series", [...])` | Pure SVG bar/line charts |
| `AdminType.Log` | `List<Dict>` (`level`, `time`, `message`) | Color-coded searchable log stream |
| `AdminType.Detail` | `Dict` key-value map | Structured key/value inspector card |
| `AdminType.Form` | Any `Dict` result | Auto-generated form from parameters + `[AdminField]` metadata |
| `AdminType.Import` | `dict("imported", n, "errors", [...])` | Drag-and-drop CSV parser + preview table + column mapper + batch submit |
| `AdminType.Action` | `Dict` result | One-click action card (supports `Danger = true` + `Confirm = "..."` dialog) |
| `AdminType.Custom` | `dict("html", "...")` | Custom panel output |

You can also register C# callables directly outside `.lyncs` via `AdminGroups.Define("Billing", order: 2, icon: "credit-card")` and `AdminRegistry.Register(...)`.

---

## 3. Granular RBAC Permission Objects, Roles & User Groups

Define permissions **where you use them** — Lyn C# discovers every single permission across your entire codebase automatically and lists them in `/_lyn/admin` under **Access Control (RBAC)**:

### 1) Inline JSX Attribute (Stripped in SSR & Enforced in Browser!)

```csharp
<button permission="tasks.delete" onClick={() => { deleteTask(id); }}>Delete</button>
<AdminBanner permission="billing.*|support.view" />
```

- Unauthorized elements are **stripped completely during SSR** (never sent to the browser).
- The `permission="..."` attribute is **never emitted** into rendered HTML.
- Effective user grants are emitted once in `<meta name="lyn-permissions" content='["tasks.*"]' />` so browser-rendered blocks evaluate `isAllowed("tasks.delete")` identically.

### 2) Server Function / Endpoint Attribute

```csharp
[Permission("tasks.delete", Label = "Delete tasks", Group = "Tasks", Description = "Remove cards permanently")]
public Dict deleteTask(int id) { ... }
```

### 3) Imperative Checks & Startup Definitions

```csharp
// In .lyncs components or server functions
if (isAllowed("tasks.export")) { ... }

// In C# startup code
Permissions.Define("reports.financial", label: "Financial Reports", category: "Finance");

// Roles, User Groups & Memberships (persisted to 7 lyn_* SQL tables when LynDb is connected, or thread-safe in-memory)
var editor = Permissions.CreateRole("Editor", permissions: new[] { "tasks.*", "comments.create" });
var team = Permissions.CreateUserGroup("Product Team", roleIds: new[] { (int)editor["id"]! }, memberIds: new[] { "42" });

bool ok = Permissions.Allowed("tasks.delete", user);      // true (matches "tasks.*")
var report = Permissions.InspectUser("42");               // effective grants, roles, groups, and matched objects
```

### Wildcard & Combinator Syntax

- `*` — superadmin wildcard (matches every permission)
- `tasks.*` or `tasks:*` — prefix wildcard (matches `tasks.create`, `tasks.delete`, etc.)
- `tasks.edit|tasks.admin` — OR combinator (matches if the user holds **any** listed key)

### Persistent RBAC Tables

When `LynDb` is connected, `Permissions.EnsureTables()` automatically manages 7 normalized tables:
`lyn_permissions`, `lyn_roles`, `lyn_role_permissions`, `lyn_user_groups`, `lyn_group_roles`, `lyn_user_group_members`, and `lyn_user_roles`.
