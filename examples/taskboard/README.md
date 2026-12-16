# TaskBoard Showcase (`examples/taskboard`)

A full-stack, **zero-custom-JavaScript** interactive Kanban board built 100% in `.lyncs` (C# + JSX).

## Features Demonstrated

- **HTML5 Drag-and-Drop** (`onDragStart`, `onDragOver`, `onDrop`, `onDragEnd`) moving task cards across `todo` → `doing` → `done` columns with optimistic updates and server RPC sync (`moveTask`).
- **Realtime `live("tasks", listTasks())`** syncing card creation, moves, and deletion automatically across connected browsers.
- **Reactive `Page.title($"TaskBoard ({totalTasks})")`** updating the browser tab title live.
- **Server Validation (HTTP `422`)** via `Validator.Validate(...)` with structured inline error rendering (`fieldErrors(ex)`).
- **Reactive `call()` Multipart Upload** (`POST /api/upload`) with magic-byte MIME checking (`UploadedFile.Validate`) and live `upload.progress` bar.
- **Granular RBAC Permission Objects** (`<button permission="tasks.delete">` + `[Permission("tasks.delete")]`).
- **Auto-Discovered Admin Console Tabs** (`[Admin]` `AdminType.Stats`, `AdminType.Table`, and `AdminType.Import` CSV bulk uploader).

## Run Locally

```bash
# From the lyn-cs repository root
./bin/lyncs check examples/taskboard
./bin/lyncs serve --dir examples/taskboard --admin --port 8080
```

Then visit:
- **Kanban App**: http://127.0.0.1:8080
- **Lyn Studio**: http://127.0.0.1:8080/_lyn/studio
- **Admin Console**: http://127.0.0.1:8080/_lyn/admin
