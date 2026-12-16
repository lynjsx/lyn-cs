# Common Snippets & Cookbook

Copy-paste recipes for everyday tasks in Lyn C# (`.lyncs` and C# startup code).

## 1. Interactive Form with Server Validation (HTTP 422)

```csharp
public Dict createProject(string name, string email) {
    var clean = Validator.Validate(
        dict("name", name, "email", email),
        dict("name", "required|string|min:3|max:80", "email", "required|email")
    );
    return dict("ok", true, "name", clean["name"]);
}

public LynNode NewProjectForm() {
    string name = state("");
    string email = state("");
    string status = state("");
    var errors = state(new Dict());

    return (
        <form onSubmit={e => {
            e.preventDefault();
            try {
                var res = createProject(name, email);
                status = $"Created {get(res, "name")}!";
                errors = dict();
            } catch (Exception ex) {
                errors = fieldErrors(ex);
                status = ex.Message;
            }
        }}>
            <input value={name} onInput={e => { name = e.target.value; }} placeholder="Project name" />
            {truthy(get(errors, "name")) ? <small class="err">{get(errors, "name")}</small> : null}
            <input value={email} onInput={e => { email = e.target.value; }} placeholder="Owner email" />
            {truthy(get(errors, "email")) ? <small class="err">{get(errors, "email")}</small> : null}
            <button type="submit">Create</button>
            {truthy(status) ? <p>{status}</p> : null}
        </form>
    );
}
```

## 2. Multipart File Upload with Live 0–100% Progress Bar

```csharp
[Route("/api/upload", Methods = new[] { "POST" })]
public Dict uploadFile(UploadedFile file) {
    file.Validate(maxBytes: 5_000_000, allowedMimes: new[] { "image/png", "image/jpeg", "application/pdf" });
    string stored = file.Store(LynStorage.Disk("local"), "uploads");
    return dict("ok", true, "path", stored, "size", file.Size);
}

public LynNode Uploader() {
    var upload = call("/api/upload", dict("method", "POST", "lazy", true));
    return (
        <div>
            <input type="file" onChange={e => {
                var f = e.target.files[0];
                if (f != null) {
                    var fd = new FormData();
                    fd.append("file", f);
                    upload.run(fd);
                }
            }} />
            {upload.loading ? <progress value={upload.progress} max="100">{upload.progress}%</progress> : null}
            {upload.data != null ? <p>Uploaded to {get(upload.data, "path")}</p> : null}
        </div>
    );
}
```

## 3. Realtime `live()` Database List

```csharp
public List<Dict> listOrders() =>
    LynDb.Table("orders").OrderBy("id", "DESC").Limit(50).Get();

public Dict markShipped(int id) {
    LynDb.Table("orders").Where("id", id).Update(dict("status", "shipped"));
    liveNotify("orders"); // pushes refresh to every connected browser!
    return dict("ok", true);
}

public LynNode OrderFeed() {
    var orders = live("orders", listOrders());
    return (
        <ul>
            {map(orders, o => (
                <li key={get(o, "id")}>
                    #{get(o, "id")} — {get(o, "status")}
                    <button onClick={() => { markShipped(toInt(get(o, "id"))); }}>Ship</button>
                </li>
            ))}
        </ul>
    );
}
```

## 4. Shared Cross-Island `context()` (Dark Mode Toggle)

```csharp
public LynNode ThemeToggle() {
    string theme = context("theme", "light");
    return (
        <button onClick={() => { theme = eq(theme, "light") ? "dark" : "light"; }}>
            Theme: {theme}
        </button>
    );
}

public LynNode HeaderBanner() {
    string theme = context("theme", "light");
    return <header class={eq(theme, "dark") ? "hdr-dark" : "hdr-light"}>Workspace</header>;
}
```

## 5. HTML5 Drag-and-Drop Between Columns

```csharp
public LynNode MiniBoard() {
    var cards = state(new List<Dict> {
        dict("id", 1, "title", "Spec", "col", "todo"),
        dict("id", 2, "title", "Ship", "col", "done")
    });
    int draggingId = state(0);

    return (
        <div class="cols">
            {map(list("todo", "done"), col => (
                <section
                    key={col}
                    onDragOver={e => { e.preventDefault(); }}
                    onDrop={e => {
                        e.preventDefault();
                        int id = toInt(e.dataTransfer.getData("text/plain")) || draggingId;
                        if (id > 0) {
                            cards = map(cards, c => eq(get(c, "id"), id) ? withKey(c, "col", col) : c);
                        }
                        draggingId = 0;
                    }}
                >
                    <h3>{upper(col)}</h3>
                    {map(filter(cards, c => eq(get(c, "col"), col)), c => (
                        <article
                            key={get(c, "id")}
                            draggable="true"
                            onDragStart={e => {
                                draggingId = toInt(get(c, "id"));
                                e.dataTransfer.setData("text/plain", str(get(c, "id")));
                            }}
                            onDragEnd={() => { draggingId = 0; }}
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

## 6. Durable Background Job with Live Progress

```csharp
// Startup: register handler
LynQueue.Default().Define("export_csv", maxAttempts: 3, (payload, job) => {
    job.Progress(25, "Querying rows");
    var rows = LynDb.Table("orders").Get();
    job.Progress(80, "Writing file");
    LynStorage.Disk("local").Put("exports/orders.csv", $"rows={rows.Count}");
    job.Progress(100, "Done", dict("count", rows.Count));
    return dict("count", rows.Count);
});

// In .lyncs: dispatch + track live progress
public string startExport() => dispatch("export_csv", dict("requestedBy", "admin"));

public LynNode ExportButton() {
    string jobId = state("");
    var prog = live("jobs", jobProgress(jobId));
    return (
        <div>
            <button onClick={() => { jobId = startExport(); }}>Export CSV</button>
            {truthy(jobId) ? <p>{get(prog, "percent")}% — {get(prog, "message")}</p> : null}
        </div>
    );
}
```

## 7. Granular RBAC Permission Objects + Admin Tab

```csharp
[Permission("invoices.refund", Label = "Refund invoices", Group = "Billing")]
[Admin(Group = "Billing", Type = AdminType.Form, Title = "Refund Invoice", Danger = true, Confirm = "Issue refund?")]
[AdminField("invoiceId", Type = "number", Label = "Invoice ID", Required = true)]
[AdminField("reason", Type = "textarea", Label = "Reason", Required = true)]
public Dict refundInvoice(int invoiceId, string reason) {
    return dict("ok", true, "invoiceId", invoiceId, "reason", reason);
}

public LynNode InvoiceRow(int id, string total) {
    return (
        <tr>
            <td>#{id}</td>
            <td>{total}</td>
            <td>
                <button permission="invoices.refund" onClick={() => { refundInvoice(id, "Requested"); }}>
                    Refund
                </button>
            </td>
        </tr>
    );
}
```

## 8. Database Transaction + ActiveRecord Model

```csharp
var tasksModel = new LynDb.Model("tasks")
    .Fillable("title", "status", "user_id")
    .SoftDeletes();

LynDb.Transaction(conn => {
    var task = tasksModel.Create(dict("title", "Launch v1", "status", "todo", "user_id", 1));
    conn.Table("audit_logs").Insert(dict("action", "task.created", "target_id", task["id"]));
});
```

## 9. Protecting Routes with `[Auth]`, `[RateLimit]` & `[Middleware]`

```csharp
[Auth("billing.manage")]
[RateLimit(Max = 30, WindowSeconds = 60)]
[Route("/api/billing/charge", Methods = new[] { "POST" })]
public Dict chargeCustomer(int customerId, int amountCents) {
    return dict("charged", amountCents, "customerId", customerId);
}
```

## 10. Drop-In Pre-Built `DataTable`

```bash
./bin/lyncs ui:add DataTable
```

```csharp
public LynNode UsersPage() {
    var rows = LynDb.Table("users").Get();
    var cols = new List<Dict> {
        dict("key", "id", "label", "ID"),
        dict("key", "name", "label", "Name"),
        dict("key", "email", "label", "Email")
    };
    return <DataTable rows={rows} columns={cols} title="Users" perPage={25} />;
}
```
