# Database, Migrations & ActiveRecord ORM (`LynDb`)

`Lyn.Db.LynDb` ships a zero-NuGet-dependency SQLite3 driver (with optional WAL mode), a pluggable ADO.NET `DbConnection` adapter (for SQL Server, PostgreSQL via Npgsql, MySQL, Oracle, or Microsoft.Data.Sqlite), a SQL-injection-hardened `Query` builder, `Schema` builder, `Migrator`, and an ActiveRecord `Model` ORM with eager loading and automatic `LiveHub` tracking.

---

## 1. Connecting & Multiple Connections

```csharp
using Lyn.Db;

// SQLite (built-in, zero NuGet dependencies)
LynDb.Connect("storage/app.sqlite", name: "default", wal: true);

// Lazy registration (connects only when first queried)
LynDb.Register(() => new LynDb.Conn("storage/analytics.sqlite", wal: true, ado: null), name: "analytics");

// Any ADO.NET DbConnection (PostgreSQL, SQL Server, MySQL, etc.)
// LynDb.ConnectAdo(new NpgsqlConnection(connStr), name: "default");
```

---

## 2. Hardened Query Builder

All table and column identifiers pass through `LynDb.QuoteIdent()` (which rejects SQL-injection characters with `ArgumentException`), and all values are parameterized / safely escaped:

```csharp
// SELECT with filters, ordering, and pagination
var openTasks = LynDb.Table("tasks")
    .Select("id", "title", "status", "assignee_id")
    .Where("status", "todo")
    .WhereNotNull("assignee_id")
    .OrderBy("id", "DESC")
    .Limit(20)
    .Offset(0)
    .Get();

// First row, Count, Exists, Pluck
var first = LynDb.Table("tasks").Where("id", 42).First();
long total = LynDb.Table("tasks").Where("status", "done").Count();

// JOIN & WHERE IN
var rows = LynDb.Table("tasks")
    .Join("users", "tasks.user_id", "users.id", kind: "LEFT")
    .WhereIn("tasks.status", new object?[] { "todo", "doing" })
    .Get();

// INSERT (returns new row ID), UPDATE, DELETE
long id = LynDb.Table("tasks").Insert(new Dictionary<string, object?>
{
    ["title"] = "Ship Lyn C#",
    ["status"] = "todo"
});

LynDb.Table("tasks").Where("id", id).Update(new Dictionary<string, object?> { ["status"] = "done" });
LynDb.Table("tasks").Where("id", id).Delete();
```

### Automatic `LiveHub` Tracking

When a `Query` runs inside `live(listTasks())`, `LynDb` automatically calls `LiveHub.TrackTable(table)` (and `LiveHub.TrackRow(table, id)` for `Where("id", id)` lookups) so `live()` subscribes to exact table and row channels with zero manual channel strings!

---

## 3. Transactions

```csharp
LynDb.Transaction(conn =>
{
    long orderId = conn.Table("orders").Insert(new Dictionary<string, object?> { ["total"] = 4900 });
    conn.Table("audit_logs").Insert(new Dictionary<string, object?> { ["order_id"] = orderId });
}, immediate: true); // BEGIN IMMEDIATE on SQLite to avoid write lock contention
```

---

## 4. Schema Builder & Migrator

```csharp
LynDb.Schema.Create("users", t =>
{
    t.Id();
    t.String("name");
    t.String("email");
    t.String("password_hash");
    t.Boolean("is_admin", defaultVal: false);
    t.Timestamps();
    t.SoftDeletes();
    t.Unique("email");
});

var migrator = new LynDb.Migrator()
    .Add("001_create_tasks",
        up: conn => LynDb.Schema.Create("tasks", t =>
        {
            t.Id();
            t.Integer("user_id");
            t.String("title");
            t.String("status", defaultVal: "todo");
            t.Timestamps();
            t.SoftDeletes();
        }),
        down: conn => LynDb.Schema.DropIfExists("tasks"));

migrator.Up();        // runs pending migrations
migrator.Status();    // list applied/pending state
migrator.Down(1);     // roll back last migration
```

---

## 5. ActiveRecord ORM (`LynDb.Model`)

`LynDb.Model` is **fail-closed for mass assignment**: you must declare `Fillable(...)` or `Guarded(...)` before calling `Create()` or `Update()`.

```csharp
var Users = new LynDb.Model("users")
    .Fillable("name", "email", "password_hash", "meta")
    .Hidden("password_hash")     // stripped automatically from query results
    .Cast("meta", "json")        // int | float | bool | json
    .SoftDeletes();

var Posts = new LynDb.Model("posts")
    .Fillable("user_id", "title", "body")
    .LiveChannel("posts")        // notifies LiveHub automatically on Create/Update/Delete!
    .BelongsTo("author", Users, foreignKey: "user_id");

Users.HasMany("posts", Posts, foreignKey: "user_id");

// CRUD
var alice = Users.Create(new Dictionary<string, object?>
{
    ["name"] = "Alice",
    ["email"] = "alice@example.com",
    ["password_hash"] = LynAuth.HashPassword("secret"),
    ["meta"] = new Dictionary<string, object?> { ["plan"] = "pro" }
});

// N+1-free batched eager loading
var usersWithPosts = Users.All("posts");
var post = Posts.FindOrFail(1, "author"); // throws HttpError(404) if missing
Users.Delete(alice["id"]!);               // sets deleted_at (SoftDeletes)
```
