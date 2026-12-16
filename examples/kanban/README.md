# SprintFlow — Zero-JS Drag-and-Drop Kanban & Project Management

A full-stack project management, sprint planning, and **HTML5 Drag-and-Drop Kanban** showcase built **100% in pure C# (`.lyncs`) and CSS** — zero hand-written JavaScript, zero external NuGet packages, zero Node.js build step.

## Quick Start

```bash
./bin/lyncs serve --dir examples/kanban --admin --port 8081
```

Open:
- `http://127.0.0.1:8081/` — Drag-and-Drop Kanban Board (`SFL`, `API`, `MOB` projects)
- `http://127.0.0.1:8081/sprints` — Sprints & Backlog Drag-and-Drop + Capacity Auto-Balancer
- `http://127.0.0.1:8081/team` — Team Story-Point Utilization & Email Digest Preview
- `http://127.0.0.1:8081/insights` — Priority Breakdown, CSV Exports, Cron Audit & Live Activity
- `http://127.0.0.1:8081/_lyn/studio` — Lyn Studio
- `http://127.0.0.1:8081/_lyn/admin` — Auto-Generated Admin Console (4 groups, 8 panels)

## Capabilities Demonstrated

- **HTML5 Drag-and-Drop Kanban (Zero JS)**: `draggable="true"`, `onDragStart`, `onDragOver`, `onDrop`, and `onDragEnd` compiled directly from `.lyncs` — drag cards across columns or drop onto any card to reorder with live WIP limit alerts.
- **Multi-Facet Filtering**: Priority chips, sprint selector, assignee filter, and instant search across 3 pre-seeded projects (`SFL`, `API`, `MOB`).
- **Slide-Over Task Drawer (`zIndex("modal")`)**: Edit fields, toggle/add subtask checklists, post comments, and upload/download attachments via `POST /api/tasks/{taskId}/attachments`.
- **Sprints & Backlog Planning**: Drag tasks between sprints and backlog, start/complete cycles with automatic rollover of unfinished cards, and run the capacity auto-balancer.
- **Team Capacity & Digest + Insights & Cron**: Live workload utilization bars, digest email preview, CSV export download, scheduled cron runner, and role switcher (`admin` / `lead` / `member`).
