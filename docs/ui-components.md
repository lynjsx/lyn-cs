# Pre-Built UI Components (`lyncs ui:add`)

**What You'll Learn:** How Lyn C#'s zero-JavaScript-framework UI Kit works, how to install and render `DataTable`, `VirtualList`, `Pagination`, and `CrudPanel` in 3 steps, how to inspect and customize their `.lyncs` source code (including wiring `CrudPanel` directly to `LynDb`), and how to package and share your own team component bundles with `ui:export` and `ui:install`.

---

## Mental Model: Own Your Components (No Opaque Packages)

Instead of hiding complex widgets inside `node_modules` where you cannot easily tweak markup, styles, or server calls, `lyncs ui:add` copies clean, readable `.lyncs` source files directly into your project's `ui/components/` folder:

- **Zero external JS libraries**: Every component is written in plain `.lyncs` using `state()`, derived locals, and tree-shaken `__pe.cs.*` helpers.
- **Full ownership**: Swap inline styles for your own CSS classes, add permission attributes (`permission="items.delete"`), or connect server RPCs in seconds.
- **Automatic discovery**: Any `.lyncs` file placed in `ui/components/` is available across every page in `ui/pages/` with no import boilerplate.

---

## Quick Start (3 Steps)

### Step 1: List Available UI Kit Components

```bash
./bin/lyncs ui:list
```

Expected output:

```text
Available Lyn C# UI Kit components:
  DataTable      Live search, column sorting, row selection, per-page selector & pagination
  VirtualList    Windowed viewport list for 10,000+ rows at 60fps
  Pagination     Reactive numbered page navigation bar
  CrudPanel      Search, create, inline edit & delete panel with zero custom JS
```

### Step 2: Copy Components into Your Project

Run inside your project directory (or pass the project path as a positional argument):

```bash
./bin/lyncs ui:add DataTable
./bin/lyncs ui:add VirtualList
./bin/lyncs ui:add Pagination
./bin/lyncs ui:add CrudPanel

# Or target a specific project directory (and optionally overwrite existing files):
./bin/lyncs ui:add DataTable ./my-app --force
```

Each command writes `ui/components/<Name>.lyncs`. You can also add components visually with one click from **Lyn Studio -> UI & Generator** (`/_lyn/studio`).

### Step 3: Render Them in Any Page

```csharp
// ui/pages/directory.lyncs
public LynNode DirectoryPage() {
    Page.title("Team Directory");

    var rows = new List<Dict> {
        dict("id", 1, "name", "Alice Chen", "role", "Engineer", "team", "Core"),
        dict("id", 2, "name", "Bob Patel", "role", "Designer", "team", "Product"),
        dict("id", 3, "name", "Clara Gomez", "role", "PM", "team", "Growth"),
        dict("id", 4, "name", "Devon Brooks", "role", "Engineer", "team", "Infra")
    };

    var columns = new List<Dict> {
        dict("key", "id", "label", "ID"),
        dict("key", "name", "label", "Name"),
        dict("key", "role", "label", "Role"),
        dict("key", "team", "label", "Team")
    };

    return (
        <main style="max-width:960px;margin:2rem auto;padding:0 1rem">
            <h1>Team Directory</h1>
            <DataTable
                rows={rows}
                columns={columns}
                title="Active Members"
                perPage={15}
                searchPlaceholder="Filter by name, role, or team..."
            />
        </main>
    );
}
```

---

## Complete Component Reference

### 1. `<DataTable />`

Searchable across all declared columns, click-to-sort ascending/descending (numeric-aware via `sortBy`), row checkboxes with a live `N selected` pill, per-page dropdown (`10`, `15`, `25`, `50`), and `Prev`/`Next` pagination.

| Prop | Type | Default | Description |
| --- | --- | --- | --- |
| `rows` | `List<Dict>` | *(required)* | List of row dictionaries (include an `"id"` key for stable keys and row selection) |
| `columns` | `List<Dict>` | *(required)* | List of `dict("key", "fieldName", "label", "Header Text")` |
| `perPage` | `int` | `15` | Initial rows shown per page (minimum `1`) |
| `title` | `string` | `""` | Optional header heading |
| `searchPlaceholder` | `string` | `"Search..."` | Search input placeholder text |

### 2. `<VirtualList />`

Renders only the visible viewport slice plus `overscan` buffer rows above and below (`ceilDiv(viewH, rowH) + overscan * 2`), keeping the DOM tiny and smooth at 60fps even with 10,000+ rows.

```csharp
// ui/pages/logs.lyncs
public LynNode AuditLogsPage() {
    Page.title("Audit Log Viewer");
    var items = new List<Dict>();
    for (int i = 1; i <= 10000; i++) {
        items.Add(dict(
            "id", i,
            "title", $"Event #{i} — Job completed",
            "meta", $"2026-12-16 12:{i % 60:D2}"
        ));
    }

    return (
        <main style="max-width:760px;margin:2rem auto;padding:0 1rem">
            <h1>10,000 Audit Events (Windowed)</h1>
            <VirtualList
                items={items}
                itemHeight={40}
                height={420}
                overscan={5}
                labelKey="title"
                subKey="meta"
            />
        </main>
    );
}
```

| Prop | Type | Default | Description |
| --- | --- | --- | --- |
| `items` | `List<Dict>` | *(required)* | Full list of item dictionaries (include `"id"` for stable keys) |
| `itemHeight` | `int` | `40` | Fixed row height in pixels (clamped to minimum `20`) |
| `height` | `int` | `360` | Scrollable viewport height in pixels |
| `overscan` | `int` | `4` | Extra buffer rows rendered above and below the viewport |
| `labelKey` | `string` | `"title"` | Primary left-aligned display key |
| `subKey` | `string` | `""` | Optional right-aligned secondary metadata key |

### 3. `<Pagination />`

Accessible numbered page bar with `Prev`, a sliding 5-page button window (`aria-current="page"` on the active button), and `Next`.

```csharp
<Pagination total={142} perPage={15} initialPage={1} />
```

| Prop | Type | Default | Description |
| --- | --- | --- | --- |
| `total` | `int` | *(required)* | Total number of records |
| `perPage` | `int` | `15` | Records per page |
| `initialPage` | `int` | `1` | Starting 1-based page number |

### 4. `<CrudPanel />`

Out-of-the-box list manager with instant filter input, add bar, inline edit/save mode, and delete buttons.

```csharp
// ui/pages/tags.lyncs
public LynNode TagsPage() {
    Page.title("Tags");
    var initial = LynDb.Table("tags").OrderBy("id").Get();
    return <CrudPanel initialRows={initial} title="Tags" namePlaceholder="Add a new tag..." />;
}
```

| Prop | Type | Default | Description |
| --- | --- | --- | --- |
| `initialRows` | `List<Dict>` | *(required)* | Initial rows containing `"id"` and `"name"` keys |
| `title` | `string` | `"Items"` | Panel heading (automatically shows filtered count) |
| `namePlaceholder` | `string` | `"Item name..."` | Placeholder text for the create input |

---

## Step-by-Step: Wiring `CrudPanel` to `LynDb` Persistence

Out of the box, `CrudPanel` updates browser state in memory so you can prototype immediately. To save every add, rename, and delete to your database, open `ui/components/CrudPanel.lyncs` and add 3 lowercase server functions at the top of the file:

```csharp
// Top of ui/components/CrudPanel.lyncs
[Auth]
public Dict dbAddItem(string name) {
    var clean = validate(dict("name", trim(name)), stringMap("name", "required|min:2|max:80"));
    long id = LynDb.Table("tags").Insert(dict("name", clean["name"]));
    return dict("id", id, "name", clean["name"]);
}

[Auth]
public Dict dbRenameItem(int id, string name) {
    var clean = validate(dict("name", trim(name)), stringMap("name", "required|min:2|max:80"));
    LynDb.Table("tags").Where("id", id).Update(dict("name", clean["name"]));
    return dict("ok", true, "name", clean["name"]);
}

[Auth]
public Dict dbDeleteItem(int id) {
    LynDb.Table("tags").Where("id", id).Delete();
    return dict("ok", true);
}
```

Then update the three button handlers inside `CrudPanel`:
- **Add button**: `var created = dbAddItem(clean); rows = concat(rows, created); draft = "";`
- **Save button**: `dbRenameItem(toInt(targetId), trim(editText)); rows = map(rows, r => eq(get(r, "id"), targetId) ? withKey(r, "name", trim(editText)) : r); editingId = "";`
- **Delete button**: `dbDeleteItem(toInt(targetId)); rows = filter(rows, r => ne(get(r, "id"), targetId));`

Now every UI interaction persists durably to SQLite, PostgreSQL, or SQL Server with automatic CSRF protection and `[Auth]` enforcement.

---

## Exporting & Sharing Portable Team UI Bundles

Once your team customizes components in `ui/components/`, package all of them into a single JSON file (`format: "lyn-cs-ui-bundle/1"`) and install them into other projects:

```bash
# Export every ui/components/*.lyncs file from ./my-app
./bin/lyncs ui:export acme-ui-kit.json ./my-app

# Install the bundle into ./other-app (skips existing files unless --force is passed)
./bin/lyncs ui:install acme-ui-kit.json ./other-app

# One component, with who made it, in the format every Lyn port's Studio exports and installs
./bin/lyncs ui:export DataTable ./my-app --author="Acme" --version=1.2.0 --out=DataTable.lyn-ui.json

# A component from a public GitHub repository, pinned to its commit in lyn-ui.lock.json
./bin/lyncs ui:add acme/ui:components/Card.lyncs ./my-app
```

> **Security:** `UiKit.InstallBundle` validates every entry in the JSON bundle, rejecting `..` path traversal, non-`.lyncs` filenames, paths that escape `ui/components/` or go through a symbolic link, more than 500 files, and files over 1 MiB. One bad entry means nothing is installed.

---

## Common Mistakes & Troubleshooting

**Compile error: `Unknown component <DataTable>`**
You have not copied `DataTable.lyncs` into your project yet. Run `./bin/lyncs ui:add DataTable <projectDir>` so `ui/components/DataTable.lyncs` exists, then re-run `./bin/lyncs check`.

**`ui:add` says file already exists**
By design, `ui:add` refuses to overwrite your customized component files. Pass `--force` only when you intentionally want to reset the component back to the default template.

**Row checkboxes in `DataTable` select every row at once**
Every row dictionary in `rows` must have a unique `"id"` key (`dict("id", 1, ...)`). If `"id"` is missing, `get(row, "id")` returns `null` for all rows.

**Passing `--dir` to `ui:add` or `ui:install`**
`ui:add`, `ui:export`, and `ui:install` take the project directory as a **positional argument** (for example `./bin/lyncs ui:add DataTable ./my-app`), not `--dir`.

---

## Practice Exercise (Try It Yourself)

1. Run `./bin/lyncs ui:add DataTable my-app` and open `my-app/ui/components/DataTable.lyncs`.
2. Add a **"Clear Selection"** button next to the `{selectedCount} selected` pill that sets `selected = list();`.
3. Run `./bin/lyncs check my-app` to confirm your customized component compiles cleanly, then export it with `./bin/lyncs ui:export custom-kit.json my-app`.

---

## Next Steps

- [C# in the Browser (`__pe.cs.*` Stdlib)](browser-stdlib.md) — understand every helper used inside `DataTable` and `VirtualList`.
- [Database, Migrations & ORM](database.md) — back your UI components with real SQL tables.
- [Lyn Studio, Hot Reload, LSP 3.17 & Testing](studio-lsp-testing.md) — generate CRUD pages visually from `/_lyn/studio`.
