# Common Snippets & Cookbook

**What You'll Learn:** Twelve complete, copy-paste-ready recipes covering the most common patterns students and C# developers build in real apps — validated forms, live search, modal dialogs, upload progress bars, realtime `live()` feeds, cross-island `context()`, Drag-and-Drop boards, background jobs, RBAC permissions, database transactions, guarded REST endpoints, and interactive data tables.

Every snippet below is verified against the `Lyn.Cs` compiler and runtime. Each `.lyncs` example starts with a comment showing where to place the file inside your project.

---

## 1. Interactive Form with Server Validation (HTTP 422)

When `validate(...)` fails on the server, Lyn returns HTTP `422 Unprocessable Entity` with structured per-field errors. Catch the exception in your event handler and call `fieldErrors(ex)` to show messages right under each input.

```csharp
// ui/pages/new_project.lyncs

public Dict createProject(string name, string email) {
    var clean = validate(
        dict("name", trim(name), "email", lower(trim(email))),
        stringMap(
            "name", "required|string|min:3|max:80",
            "email", "required|email"
        )
    );
    return dict("ok", true, "name", clean["name"], "email", clean["email"]);
}

public LynNode NewProjectForm() {
    Page.title("Create Project");
    string name = state("");
    string email = state("");
    string status = state("");
    var errors = state(dict());
    bool saving = state(false);

    return (
        <section class="card">
            <h1>New Project</h1>
            <form onSubmit={e => {
                e.preventDefault();
                saving = true;
                try {
                    var res = createProject(name, email);
                    status = $"Created project '{get(res, "name")}'!";
                    name = "";
                    email = "";
                    errors = dict();
                } catch (Exception ex) {
                    errors = fieldErrors(ex);
                    status = ex.Message;
                }
                saving = false;
            }}>
                <div>
                    <label htmlFor="proj-name">Project Name</label>
                    <input
                        id="proj-name"
                        value={name}
                        placeholder="Acme Portal"
                        onInput={e => { name = e.target.value; }}
                    />
                    {truthy(get(errors, "name")) ? <small style="color:#dc2626">{get(errors, "name")}</small> : null}
                </div>
                <div>
                    <label htmlFor="proj-email">Owner Email</label>
                    <input
                        id="proj-email"
                        type="email"
                        value={email}
                        placeholder="ada@example.com"
                        onInput={e => { email = e.target.value; }}
                    />
                    {truthy(get(errors, "email")) ? <small style="color:#dc2626">{get(errors, "email")}</small> : null}
                </div>
                <button type="submit" disabled={saving}>
                    {saving ? "Creating..." : "Create Project"}
                </button>
                {truthy(status) ? <p>{status}</p> : null}
            </form>
        </section>
    );
}
```

---

## 2. Live Search & Category Filter (Zero Server Round-Trips)

Derived locals (`needle`, `filtered`) recompute instantly in the browser whenever `query` or `category` changes.

```csharp
// ui/pages/catalog.lyncs

public LynNode CourseCatalog() {
    Page.title("Course Catalog");
    var courses = state(new List<Dict> {
        dict("id", 1, "title", "Data Structures in C#", "track", "core"),
        dict("id", 2, "title", "Relational Databases", "track", "backend"),
        dict("id", 3, "title", "Web Security Basics", "track", "backend"),
        dict("id", 4, "title", "Algorithms & Complexity", "track", "core")
    });
    string query = state("");
    string track = state("all");

    string needle = lower(trim(query));
    var filtered = filter(courses, c =>
        (eq(track, "all") || eq(get(c, "track"), track))
        && (eq(needle, "") || contains(lower(get(c, "title")), needle))
    );

    return (
        <section class="card">
            <h1>Courses ({size(filtered)} of {size(courses)})</h1>
            <div style="display:flex;gap:8px;margin-bottom:12px">
                <input
                    type="search"
                    value={query}
                    placeholder="Search courses..."
                    onInput={e => { query = e.target.value; }}
                />
                <select value={track} onChange={e => { track = e.target.value; }}>
                    <option value="all">All tracks</option>
                    <option value="core">Core CS</option>
                    <option value="backend">Backend</option>
                </select>
            </div>
            {size(filtered) == 0 ? (
                <p>No courses match your filter.</p>
            ) : (
                <ul>
                    {map(filtered, c => (
                        <li key={get(c, "id")}>
                            <strong>{get(c, "title")}</strong> ({get(c, "track")})
                        </li>
                    ))}
                </ul>
            )}
        </section>
    );
}
```

---

## 3. Tabs & Modal Dialog with Semantic `zIndexNext`

Use `zIndexNext("modal")` and `zIndexRelease("modal", z)` so stacked dialogs never collide with sticky headers or dropdowns.

```csharp
// ui/pages/dialog_demo.lyncs

public LynNode DialogDemo() {
    Page.title("Modal Example");
    bool open = state(false);
    int modalZ = state(0);
    string tab = state("general");

    return (
        <section class="card">
            <h1>Workspace Settings</h1>
            <div style="display:flex;gap:8px;margin-bottom:12px">
                <button onClick={() => { tab = "general"; }}>General</button>
                <button onClick={() => { tab = "danger"; }}>Danger Zone</button>
            </div>

            {eq(tab, "general") ? (
                <p>General preferences go here.</p>
            ) : (
                <button onClick={() => {
                    modalZ = zIndexNext("modal");
                    open = true;
                }}>Delete Workspace</button>
            )}

            {open ? (
                <div
                    style={$"position:fixed;inset:0;background:rgba(15,23,42,0.5);display:grid;place-items:center;z-index:{modalZ}"}
                    onMount={el => () => { zIndexRelease("modal", modalZ); }}
                >
                    <div class="card" style="max-width:420px;width:90%">
                        <h2>Confirm Deletion</h2>
                        <p>This action cannot be undone.</p>
                        <button onClick={() => {
                            zIndexRelease("modal", modalZ);
                            open = false;
                        }}>Cancel</button>
                    </div>
                </div>
            ) : null}
        </section>
    );
}
```

---

## 4. Multipart File Upload with Live 0–100% Progress Bar

Combine a `POST` `[Route]` endpoint accepting `UploadedFile` with reactive `call()` on the client. `UploadedFile.Validate` sniffs actual file magic bytes instead of trusting client headers.

```csharp
// ui/pages/upload.lyncs

[Route("/api/upload", Methods = new[] { "POST" })]
public Dict uploadFile(UploadedFile? file) {
    if (file is null) throw new LynErrors.HttpError("Please choose a file", 400);
    file.Validate(5_000_000, "image/png", "image/jpeg", "image/webp", "application/pdf");
    string key = "uploads/" + file.SafeFilename();
    LynStorage.Disk("local").Put(key, file.Bytes);
    return dict("ok", true, "path", key, "type", file.DetectedType(), "size", file.Size);
}

public LynNode FileUploader() {
    Page.title("Upload Document");
    var upload = call("/api/upload", dict("method", "POST", "lazy", true));

    return (
        <section class="card">
            <h1>Upload Attachment</h1>
            <input type="file" onChange={e => {
                var f = e.target.files[0];
                if (f != null) {
                    var fd = new FormData();
                    fd.append("file", f);
                    upload.run(fd);
                }
            }} />
            {upload.loading ? (
                <div>
                    <progress value={upload.progress} max="100"></progress>
                    <span> {upload.progress}%</span>
                </div>
            ) : null}
            {upload.error != null ? <p style="color:#dc2626">{upload.error}</p> : null}
            {upload.data != null ? (
                <p>Saved {get(upload.data, "path")} ({get(upload.data, "type")}, {get(upload.data, "size")} bytes)</p>
            ) : null}
        </section>
    );
}
```

---

## 5. Realtime `live()` Database Feed

Whenever any user updates an order, every connected browser refreshes automatically over ETag `304` or SSE without writing WebSocket code.

```csharp
// ui/pages/orders.lyncs

public List<Dict> listOrders() =>
    LynDb.Table("orders").OrderBy("id", "DESC").Limit(50).Get();

public Dict markShipped(int id) {
    LynDb.Table("orders").Where("id", id).Update(dict("status", "shipped"));
    liveNotify("orders", dict("id", id, "status", "shipped"));
    return dict("ok", true);
}

public LynNode OrderFeed() {
    Page.title("Live Orders");
    // 2-arg explicit channel, or use live(listOrders()) for automatic "table:orders" tracking
    var orders = live("orders", listOrders());

    return (
        <section class="card">
            <h1>Live Orders ({size(orders)})</h1>
            <ul>
                {map(orders, o => (
                    <li key={get(o, "id")}>
                        Order #{get(o, "id")} — <strong>{get(o, "status")}</strong>
                        {ne(get(o, "status"), "shipped") ? (
                            <button onClick={() => { markShipped(toInt(get(o, "id"))); }}>
                                Mark Shipped
                            </button>
                        ) : null}
                    </li>
                ))}
            </ul>
        </section>
    );
}
```

---

## 6. Shared Cross-Island `context()` (Theme Switcher)

Two completely separate islands on the same page stay in sync via `context("theme", "light")`.

```csharp
// ui/components/ThemeControls.lyncs

public LynNode ThemeToggle() {
    string theme = context("theme", "light");
    return (
        <button onClick={() => { theme = eq(theme, "light") ? "dark" : "light"; }}>
            Switch to {eq(theme, "light") ? "dark" : "light"} mode
        </button>
    );
}

public LynNode HeaderBanner() {
    string theme = context("theme", "light");
    return (
        <header style={eq(theme, "dark")
            ? "background:#0f172a;color:#f8fafc;padding:12px 16px"
            : "background:#f8fafc;color:#0f172a;padding:12px 16px"}>
            Active theme: <strong>{theme}</strong>
        </header>
    );
}
```

---

## 7. HTML5 Drag-and-Drop Between Columns

Standard HTML5 `draggable="true"`, `onDragStart`, `onDragOver` (with `e.preventDefault()`), and `onDrop` compile cleanly to browser JS.

```csharp
// ui/pages/board.lyncs

public LynNode MiniBoard() {
    Page.title("Mini Kanban");
    var cards = state(new List<Dict> {
        dict("id", 1, "title", "Write API spec", "col", "todo"),
        dict("id", 2, "title", "Build UI components", "col", "doing"),
        dict("id", 3, "title", "Deploy staging", "col", "done")
    });
    string draggingId = state("");

    return (
        <div style="display:grid;grid-template-columns:repeat(3,1fr);gap:12px">
            {map(list("todo", "doing", "done"), col => (
                <section
                    key={col}
                    class="card"
                    onDragOver={e => { e.preventDefault(); }}
                    onDrop={e => {
                        e.preventDefault();
                        var rawId = e.dataTransfer ? e.dataTransfer.getData("text/plain") : draggingId;
                        string idStr = truthy(rawId) ? str(rawId) : draggingId;
                        if (truthy(idStr)) {
                            cards = map(cards, c => eq(get(c, "id"), idStr) ? withKey(c, "col", col) : c);
                        }
                        draggingId = "";
                    }}
                >
                    <h3>{upper(col)} ({count(cards, c => eq(get(c, "col"), col))})</h3>
                    {map(filter(cards, c => eq(get(c, "col"), col)), c => (
                        <article
                            key={get(c, "id")}
                            draggable="true"
                            style="padding:10px;margin-bottom:8px;border:1px solid #cbd5e1;border-radius:8px;cursor:grab"
                            onDragStart={e => {
                                draggingId = str(get(c, "id"));
                                if (e.dataTransfer) e.dataTransfer.setData("text/plain", str(get(c, "id")));
                            }}
                            onDragEnd={() => { draggingId = ""; }}
                        >
                            {get(c, "title")}
                        </article>
                    ))}
                </section>
            ))}
        </div>
    );
}
```

---

## 8. Durable Background Job with Live Progress

Register a handler at startup with `LynQueue.Define`, dispatch it from a server function, and subscribe to progress updates in the UI.

```csharp
// Startup C# (Program.cs or bootstrap)
LynQueue.Configure("storage/queue");
LynQueue.Define("export_csv", maxAttempts: 3, (payload, job) => {
    job.Progress(20, "Querying orders");
    var rows = LynDb.Table("orders").Get();
    job.Progress(75, $"Writing {rows.Count} rows");
    LynStorage.Disk("local").Put("exports/orders.csv", $"count={rows.Count}\n");
    job.Progress(100, "Export complete", new Dictionary<string, object?> { ["count"] = rows.Count });
    return new Dictionary<string, object?> { ["count"] = rows.Count };
});
// Allow clients to subscribe to the reserved "jobs" live channel:
app.Project.LiveHub.Allow("jobs");
```

```csharp
// ui/pages/exports.lyncs

public string startExport() => dispatch("export_csv", dict("requestedBy", "admin"));

public LynNode ExportRunner() {
    Page.title("CSV Export");
    string jobId = state("");
    var prog = live("jobs", jobProgress(jobId));

    return (
        <section class="card">
            <h1>Order Export</h1>
            <button onClick={() => { jobId = startExport(); }}>Start CSV Export</button>
            {truthy(jobId) ? (
                <div style="margin-top:12px">
                    <progress value={toInt(get(prog, "percent", 0))} max="100"></progress>
                    <p>{get(prog, "percent", 0)}% — {get(prog, "message", "Queued")}</p>
                </div>
            ) : null}
        </section>
    );
}
```

---

## 9. Granular RBAC Permission Objects + `[Admin]` Panel

Declare permissions inline on buttons and on server methods. Unauthorized buttons are stripped during SSR (never sent to HTML) and `[Permission]` enforces HTTP `401`/`403` on direct RPC calls.

```csharp
// ui/pages/invoices.lyncs

[Permission("invoices.refund", Label = "Refund invoices", Group = "Billing")]
[Admin(Group = "Billing", Type = AdminType.Form, Title = "Refund Invoice", Danger = true, Confirm = "Issue this refund?")]
[AdminField("invoiceId", Type = "number", Label = "Invoice ID", Required = "true")]
[AdminField("reason", Type = "textarea", Label = "Reason", Required = "true")]
public Dict refundInvoice(int invoiceId, string reason) {
    validate(dict("reason", reason), stringMap("reason", "required|min:5"));
    return dict("ok", true, "invoiceId", invoiceId, "reason", reason);
}

public LynNode InvoiceRow(int id, string total) {
    return (
        <tr>
            <td>#{id}</td>
            <td>{total}</td>
            <td>
                <button
                    permission="invoices.refund"
                    onClick={() => { refundInvoice(id, "Customer requested"); }}
                >Refund</button>
            </td>
        </tr>
    );
}
```

---

## 10. Database Transaction + Fail-Closed ActiveRecord ORM

`LynDb.Model` refuses mass assignment unless `.Fillable(...)` or `.Guarded(...)` is declared explicitly.

```csharp
using Lyn.Db;

var Users = new LynDb.Model("users")
    .Fillable("name", "email")
    .Hidden("password_hash");

var Tasks = new LynDb.Model("tasks")
    .Fillable("title", "status", "user_id")
    .SoftDeletes()
    .BelongsTo("owner", Users, foreignKey: "user_id");

Users.HasMany("tasks", Tasks, foreignKey: "user_id");

LynDb.Transaction(conn => {
    var task = Tasks.Create(new Dictionary<string, object?> {
        ["title"] = "Launch v1",
        ["status"] = "todo",
        ["user_id"] = 1
    });
    conn.Table("audit_logs").Insert(new Dictionary<string, object?> {
        ["action"] = "task.created",
        ["target_id"] = task["id"]
    });
});

// N+1-free batched eager loading (2 SQL queries total, not N+1)
var usersWithTasks = Users.All("tasks");
```

---

## 11. Guarded REST API Endpoint (`[Auth]`, `[RateLimit]`, `[Middleware]`)

```csharp
// ui/api/billing.lyncs

[Route("/api/billing/charge", Methods = new[] { "POST" })]
[Auth("billing.manage")]
[RateLimit(Max = 30, Per = 60)]
public LynResponse chargeCustomer(int customerId, int amountCents) {
    validate(
        dict("customerId", customerId, "amountCents", amountCents),
        stringMap("customerId", "required|int|min:1", "amountCents", "required|int|min:50")
    );
    return LynResponse.Json(dict("ok", true, "customerId", customerId, "charged", amountCents), status: 201);
}
```

---

## 12. Drop-In `DataTable` Powered by `LynDb`

Install the zero-JS-framework `DataTable` into your project with one command:

```bash
./bin/lyncs ui:add DataTable
```

Then render it anywhere under `ui/pages/`:

```csharp
// ui/pages/users.lyncs

public LynNode UsersPage() {
    Page.title("Users");
    var rows = LynDb.Table("users").OrderBy("id", "DESC").Get();
    var cols = new List<Dict> {
        dict("key", "id", "label", "ID"),
        dict("key", "name", "label", "Name"),
        dict("key", "email", "label", "Email"),
        dict("key", "role", "label", "Role")
    };

    return (
        <main style="max-width:960px;margin:2rem auto;padding:0 1rem">
            <DataTable
                rows={rows}
                columns={cols}
                title="Directory"
                perPage={25}
                searchPlaceholder="Search users..."
            />
        </main>
    );
}
```

---

## Common Mistakes & Troubleshooting

- **Using `dict(...)` instead of `stringMap(...)` for validation rules**: `validate(data, rules)` requires `Dictionary<string, string>` for `rules`. Always write `stringMap("field", "required|min:2")`.
- **Writing `WindowSeconds` on `[RateLimit]`**: The parameter name in `RateLimitAttribute` is `Per` (in seconds): `[RateLimit(Max = 30, Per = 60)]` or `[RateLimit(30, 60)]`.
- **Forgetting `e.preventDefault()` in `onDragOver` or `onSubmit`**: Browsers refuse HTML5 drops unless `onDragOver` calls `e.preventDefault()`, and forms trigger full-page reloads unless `onSubmit` calls `e.preventDefault()`.
- **Mutating a list in place inside a handler**: Always reassign state variables (`cards = concat(cards, item)` or `cards = filter(...)`) instead of calling `.Add(...)` so Lyn's reactive runtime knows to update the DOM.

---

## Next Steps

- [Components, State & Server Functions](components.md) — understand the full reactivity model behind these snippets.
- [Database, Migrations & ORM](database.md) — build schemas, migrations, and models.
- [Admin Console (`/_lyn/admin`) & Granular RBAC](admin.md) — turn your endpoints into a full admin console.
