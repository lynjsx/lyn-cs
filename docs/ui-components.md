# Pre-Built UI Components (`lyncs ui:add`)

Lyn C# ships a built-in, zero-JavaScript-framework **UI Kit** that installs clean, readable `.lyncs` source files directly into your project's `ui/components/` folder. Because you own the source code (shadcn-style), you can customize styles, wire database RPCs, or package your own team kit with `ui:export` and `ui:install`.

## Quick Start (3 Steps)

### 1. List Available Components

```bash
./bin/lyncs ui:list
```

| Component | Description |
|-----------|-------------|
| `DataTable` | Live search, column sorting (ASC/DESC), row checkbox selection with counter badge, per-page selector (`10`/`15`/`25`/`50`), and pagination |
| `VirtualList` | Windowed viewport list for 10,000+ rows at 60fps with configurable `itemHeight`, `height`, and `overscan` |
| `Pagination` | Reactive numbered page navigation bar (`Prev`, sliding 5-page window, `Next`, `aria-current="page"`) |
| `CrudPanel` | Complete search, create, inline edit, and delete list panel with zero custom JavaScript |

### 2. Add Components to Your Project

```bash
./bin/lyncs ui:add DataTable
./bin/lyncs ui:add VirtualList
./bin/lyncs ui:add Pagination
./bin/lyncs ui:add CrudPanel
```

Each command copies the `.lyncs` file into `ui/components/<Name>.lyncs` (pass `--dir <project>` for another directory, or `--force` to overwrite an existing file).

### 3. Render Them in Any `.lyncs` Page

No `import` or `using` needed — Lyn C# discovers every component inside `ui/components/` automatically:

```csharp
// ui/pages/directory.lyncs
public LynNode DirectoryPage() {
    Page.title("Team Directory");

    var rows = new List<Dict> {
        dict("id", 1, "name", "Alice Chen", "role", "Engineer", "team", "Core"),
        dict("id", 2, "name", "Bob Patel", "role", "Designer", "team", "Product"),
        dict("id", 3, "name", "Clara Gomez", "role", "PM", "team", "Growth")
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

## Component Reference

### `<DataTable />`

| Prop | Type | Default | Description |
|------|------|---------|-------------|
| `rows` | `List<Dict>` | *(required)* | Array of row dictionaries (each row should have an `"id"` key for stable keys & selection) |
| `columns` | `List<Dict>` | *(required)* | Array of `dict("key", "colKey", "label", "Column Header")` |
| `perPage` | `int` | `15` | Initial page size |
| `title` | `string` | `""` | Optional header title |
| `searchPlaceholder` | `string` | `"Search..."` | Search input placeholder text |

### `<VirtualList />`

Renders only the visible viewport slice (+ `overscan` buffer rows above and below), keeping DOM size constant even for 50,000 rows:

```csharp
public LynNode LogsPage() {
    var items = new List<Dict>();
    for (int i = 1; i <= 10000; i++) {
        items.Add(dict("id", i, "title", $"Event #{i}", "meta", $"2026-12-16 12:{i % 60:D2}"));
    }
    return <VirtualList items={items} itemHeight={40} height={420} overscan={5} labelKey="title" subKey="meta" />;
}
```

| Prop | Type | Default | Description |
|------|------|---------|-------------|
| `items` | `List<Dict>` | *(required)* | Full list of item dictionaries |
| `itemHeight` | `int` | `40` | Fixed row height in pixels (min `20`) |
| `height` | `int` | `360` | Scroll viewport height in pixels |
| `overscan` | `int` | `4` | Extra rows rendered above/below viewport |
| `labelKey` | `string` | `"title"` | Primary display key |
| `subKey` | `string` | `""` | Optional right-aligned secondary key |

### `<Pagination />`

```csharp
<Pagination total={142} perPage={15} initialPage={1} />
```

| Prop | Type | Default | Description |
|------|------|---------|-------------|
| `total` | `int` | *(required)* | Total item count |
| `perPage` | `int` | `15` | Items per page |
| `initialPage` | `int` | `1` | Starting 1-based page number |

### `<CrudPanel />`

```csharp
public LynNode TagsPage() {
    var initial = LynDb.Table("tags").OrderBy("id").Get();
    return <CrudPanel initialRows={initial} title="Tags" namePlaceholder="Add a new tag..." />;
}
```

| Prop | Type | Default | Description |
|------|------|---------|-------------|
| `initialRows` | `List<Dict>` | *(required)* | Initial items (`id` and `name` keys) |
| `title` | `string` | `"Items"` | Panel heading |
| `namePlaceholder` | `string` | `"Item name..."` | New item input placeholder |

---

## Wiring Database Persistence to `CrudPanel`

Because `lyncs ui:add CrudPanel` copies `CrudPanel.lyncs` straight into your `ui/components/` folder, persisting edits to SQLite / PostgreSQL / SQL Server takes 3 tiny server functions:

```csharp
// ui/components/CrudPanel.lyncs (customized with LynDb)
public Dict dbAddTag(string name) {
    long id = LynDb.Table("tags").Insert(dict("name", name));
    return dict("id", id, "name", name);
}

public Dict dbRenameTag(int id, string name) {
    LynDb.Table("tags").Where("id", id).Update(dict("name", name));
    return dict("ok", true);
}

public Dict dbDeleteTag(int id) {
    LynDb.Table("tags").Where("id", id).Delete();
    return dict("ok", true);
}
```

Then inside `CrudPanel`'s `Add`, `Save`, and `Delete` `onClick` handlers, call `var created = dbAddTag(clean); rows = concat(rows, created);`, `dbRenameTag(toInt(targetId), trim(editText));`, and `dbDeleteTag(toInt(targetId));`.

---

## Exporting & Sharing Portable UI Bundles

Share your customized team components across repos as a single JSON bundle:

```bash
# Export all ui/components/*.lyncs into a bundle
./bin/lyncs ui:export acme-ui-kit.json

# Install into another Lyn C# project
./bin/lyncs ui:install acme-ui-kit.json --dir ../other-app
```

## Troubleshooting

- **"Unknown component `<DataTable>`"**: run `./bin/lyncs ui:add DataTable` inside your project root so `ui/components/DataTable.lyncs` exists, then run `./bin/lyncs check`.
- **Sorting numbers alphabetically**: `sortBy` compares numerically when both values are numeric (`int`, `double`, or numeric strings) and falls back to case-insensitive string comparison automatically.
- **Custom styling**: edit `ui/components/<Name>.lyncs` directly — replace inline `style="..."` with your CSS classes or Tailwind utilities freely.
