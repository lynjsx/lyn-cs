using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Lyn;
using Dict = System.Collections.Generic.Dictionary<string, object?>;

namespace Lyn.Compiled;

/// <summary>
/// Thread-safe in-memory store backing the SprintFlow Drag-and-Drop Kanban showcase.
/// Seeds 3 projects (SFL, API, MOB), 6 workspace members, 5 sprints, 20 realistic tasks
/// with checklists & comments, plus CSV exports, digest previews, and scheduled cron audits.
/// </summary>
public static class KanbanStore
{
    public sealed class Project
    {
        public int Id { get; set; }
        public string Code { get; set; } = "";
        public string Name { get; set; } = "";
        public string Color { get; set; } = "#4f46e5";
        public int NextSeq { get; set; } = 101;
    }

    public sealed class Column
    {
        public int Id { get; set; }
        public int ProjectId { get; set; }
        public string Name { get; set; } = "";
        public string Color { get; set; } = "#6366f1";
        public int WipLimit { get; set; }
        public int Position { get; set; }
        public bool IsDone { get; set; }
    }

    public sealed class Sprint
    {
        public int Id { get; set; }
        public int ProjectId { get; set; }
        public string Name { get; set; } = "";
        public string Goal { get; set; } = "";
        public string Status { get; set; } = "planned"; // planned | active | completed
        public string StartDate { get; set; } = "";
        public string EndDate { get; set; } = "";
    }

    public sealed class Member
    {
        public int Id { get; set; }
        public string Name { get; set; } = "";
        public string Email { get; set; } = "";
        public string Role { get; set; } = "member"; // admin | lead | member
        public string Title { get; set; } = "Engineer";
        public string AvatarColor { get; set; } = "#4f46e5";
        public int CapacityPts { get; set; } = 16;
    }

    public sealed class CheckItem
    {
        public string Text { get; set; } = "";
        public bool Done { get; set; }
    }

    public sealed class Comment
    {
        public int Id { get; set; }
        public string Author { get; set; } = "";
        public string Body { get; set; } = "";
        public string At { get; set; } = "";
    }

    public sealed class Attachment
    {
        public int Id { get; set; }
        public int TaskId { get; set; }
        public string FileName { get; set; } = "";
        public string ContentType { get; set; } = "application/octet-stream";
        public byte[] Bytes { get; set; } = Array.Empty<byte>();
    }

    public sealed class TaskItem
    {
        public int Id { get; set; }
        public int ProjectId { get; set; }
        public int ColumnId { get; set; }
        public int SprintId { get; set; }
        public string Code { get; set; } = "";
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public string Priority { get; set; } = "medium"; // urgent | high | medium | low
        public string Type { get; set; } = "feature"; // feature | bug | chore | spike
        public int StoryPoints { get; set; } = 3;
        public int AssigneeId { get; set; }
        public string DueDate { get; set; } = "";
        public List<string> Labels { get; set; } = new();
        public int Position { get; set; }
        public List<CheckItem> Checklist { get; set; } = new();
        public List<Comment> Comments { get; set; } = new();
    }

    public sealed class Activity
    {
        public int Id { get; set; }
        public string Actor { get; set; } = "";
        public string Action { get; set; } = "";
        public string Summary { get; set; } = "";
        public string At { get; set; } = "";
    }

    public sealed class JobRecord
    {
        public int Id { get; set; }
        public string Kind { get; set; } = "";
        public string Step { get; set; } = "";
        public string Status { get; set; } = "completed";
        public int Progress { get; set; } = 100;
        public string? CsvContent { get; set; }
        public string? CsvFileName { get; set; }
        public string Summary { get; set; } = "";
    }

    private static readonly object Gate = new();
    private static readonly List<Project> _projects = new();
    private static readonly List<Column> _columns = new();
    private static readonly List<Sprint> _sprints = new();
    private static readonly List<Member> _members = new();
    private static readonly List<TaskItem> _tasks = new();
    private static readonly List<Attachment> _attachments = new();
    private static readonly List<Activity> _activities = new();
    private static readonly List<JobRecord> _jobs = new();

    private static int _activeUserId = 1;
    private static int _nextColId = 100;
    private static int _nextSprintId = 100;
    private static int _nextTaskId = 100;
    private static int _nextUserId = 100;
    private static int _nextCommentId = 100;
    private static int _nextAttId = 100;
    private static int _nextActId = 100;
    private static int _nextJobId = 1;
    private static int _sentDigests = 0;
    private static string _lastDigest = "";
    private static bool _seeded;

    static KanbanStore()
    {
        EnsureSeeded();
    }

    private static void EnsureSeeded()
    {
        if (_seeded) return;
        _seeded = true;

        _members.AddRange(new[]
        {
            new Member { Id = 1, Name = "Maya Lin", Email = "maya@sprintflow.io", Role = "admin", Title = "VP Engineering", AvatarColor = "#4f46e5", CapacityPts = 16 },
            new Member { Id = 2, Name = "Liam Reyes", Email = "liam@sprintflow.io", Role = "lead", Title = "Tech Lead", AvatarColor = "#0ea5e9", CapacityPts = 16 },
            new Member { Id = 3, Name = "Priya Nair", Email = "priya@sprintflow.io", Role = "member", Title = "Staff Backend", AvatarColor = "#10b981", CapacityPts = 16 },
            new Member { Id = 4, Name = "Noah Kim", Email = "noah@sprintflow.io", Role = "member", Title = "Frontend Engineer", AvatarColor = "#f59e0b", CapacityPts = 14 },
            new Member { Id = 5, Name = "Sofia Cruz", Email = "sofia@sprintflow.io", Role = "member", Title = "QA & Reliability", AvatarColor = "#ec4899", CapacityPts = 14 },
            new Member { Id = 6, Name = "Ethan Park", Email = "ethan@sprintflow.io", Role = "member", Title = "DevOps Engineer", AvatarColor = "#8b5cf6", CapacityPts = 12 }
        });

        _projects.AddRange(new[]
        {
            new Project { Id = 1, Code = "SFL", Name = "SprintFlow Core", Color = "#4f46e5", NextSeq = 113 },
            new Project { Id = 2, Code = "API", Name = "Platform API v2", Color = "#0ea5e9", NextSeq = 207 },
            new Project { Id = 3, Code = "MOB", Name = "Mobile Companion", Color = "#10b981", NextSeq = 306 }
        });

        // 4 columns per project
        int cid = 1;
        foreach (var p in _projects)
        {
            _columns.Add(new Column { Id = cid++, ProjectId = p.Id, Name = "Backlog", Color = "#64748b", WipLimit = 0, Position = 0 });
            _columns.Add(new Column { Id = cid++, ProjectId = p.Id, Name = "Ready", Color = "#0ea5e9", WipLimit = 5, Position = 1 });
            _columns.Add(new Column { Id = cid++, ProjectId = p.Id, Name = "In Progress", Color = "#4f46e5", WipLimit = 3, Position = 2 });
            _columns.Add(new Column { Id = cid++, ProjectId = p.Id, Name = "Done", Color = "#059669", WipLimit = 0, Position = 3, IsDone = true });
        }

        string today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        string pastDue = DateTime.UtcNow.AddDays(-2).ToString("yyyy-MM-dd");
        string soon = DateTime.UtcNow.AddDays(4).ToString("yyyy-MM-dd");
        string nextWeek = DateTime.UtcNow.AddDays(9).ToString("yyyy-MM-dd");

        _sprints.AddRange(new[]
        {
            new Sprint { Id = 1, ProjectId = 1, Name = "Sprint 14 · Zero-JS DnD", Goal = "Ship HTML5 drag-and-drop Kanban with WIP alerts and drawer checklists", Status = "active", StartDate = DateTime.UtcNow.AddDays(-5).ToString("yyyy-MM-dd"), EndDate = DateTime.UtcNow.AddDays(9).ToString("yyyy-MM-dd") },
            new Sprint { Id = 2, ProjectId = 1, Name = "Sprint 15 · Analytics & Export", Goal = "Velocity charts, scheduled cron audits, and CSV export queue", Status = "planned", StartDate = DateTime.UtcNow.AddDays(10).ToString("yyyy-MM-dd"), EndDate = DateTime.UtcNow.AddDays(24).ToString("yyyy-MM-dd") },
            new Sprint { Id = 3, ProjectId = 2, Name = "API Sprint 8 · Rate Limiter", Goal = "Sliding window rate limits and webhook signing", Status = "active", StartDate = DateTime.UtcNow.AddDays(-4).ToString("yyyy-MM-dd"), EndDate = DateTime.UtcNow.AddDays(10).ToString("yyyy-MM-dd") },
            new Sprint { Id = 4, ProjectId = 2, Name = "API Sprint 9 · GraphQL Edge", Goal = "Persisted query cache and schema diffing", Status = "planned", StartDate = DateTime.UtcNow.AddDays(11).ToString("yyyy-MM-dd"), EndDate = DateTime.UtcNow.AddDays(25).ToString("yyyy-MM-dd") },
            new Sprint { Id = 5, ProjectId = 3, Name = "Mobile Sprint 4 · Offline Sync", Goal = "Conflict-free delta queue for mobile boards", Status = "active", StartDate = DateTime.UtcNow.AddDays(-3).ToString("yyyy-MM-dd"), EndDate = DateTime.UtcNow.AddDays(11).ToString("yyyy-MM-dd") }
        });

        // Columns for SFL are 1(Backlog), 2(Ready), 3(In Progress), 4(Done)
        // Columns for API are 5, 6, 7, 8
        // Columns for MOB are 9, 10, 11, 12
        int tid = 1;
        void AddTask(int projId, int colId, int sprintId, string code, string title, string desc, string prio, string type, int pts, int assignee, string due, string[] labels, (string, bool)[] checks, (string, string)[] comments, int pos)
        {
            var t = new TaskItem
            {
                Id = tid++, ProjectId = projId, ColumnId = colId, SprintId = sprintId,
                Code = code, Title = title, Description = desc, Priority = prio, Type = type,
                StoryPoints = pts, AssigneeId = assignee, DueDate = due, Position = pos,
                Labels = labels.ToList(),
                Checklist = checks.Select(c => new CheckItem { Text = c.Item1, Done = c.Item2 }).ToList(),
                Comments = comments.Select(c => new Comment { Id = _nextCommentId++, Author = c.Item1, Body = c.Item2, At = "Today 09:15" }).ToList()
            };
            _tasks.Add(t);
        }

        // SFL tasks (12)
        AddTask(1, 1, 0, "SFL-101", "Bulk CSV import dry-run validator", "Allow admins to preview CSV rows and validation issues before writing.", "medium", "feature", 5, 0, nextWeek, new[] { "admin", "csv" }, new[] { ("Parse header columns", true), ("Highlight duplicate emails", false) }, new[] { ("Maya Lin", "Make sure UTF-8 BOM is stripped automatically.") }, 0);
        AddTask(1, 1, 2, "SFL-102", "Burndown chart export to SVG", "Render crisp vector burndown snapshots for sprint retros.", "low", "feature", 3, 4, nextWeek, new[] { "insights", "svg" }, Array.Empty<(string, bool)>(), Array.Empty<(string, string)>(), 1);
        AddTask(1, 1, 0, "SFL-103", "Keyboard shortcuts for quick card triage", "Add j/k navigation and e to open card drawer.", "low", "chore", 2, 0, "", new[] { "ux" }, Array.Empty<(string, bool)>(), Array.Empty<(string, string)>(), 2);

        AddTask(1, 2, 1, "SFL-104", "Enforce WIP limit warning banner on drop", "Highlight column border and toast when a column exceeds its WIP threshold.", "high", "feature", 3, 4, soon, new[] { "kanban", "ux" }, new[] { ("Detect count > wipLimit", true), ("Render red pill count", true), ("Emit toast warning", false) }, new[] { ("Liam Reyes", "Keep the drop non-blocking so teams can still triage emergencies.") }, 0);
        AddTask(1, 2, 1, "SFL-105", "Attachment multipart upload handler", "Support uploading specs and screenshots straight from the task drawer.", "high", "feature", 5, 3, soon, new[] { "storage", "api" }, new[] { ("POST /api/tasks/{id}/attachments", true), ("GET /api/attachments/{id}", false) }, Array.Empty<(string, string)>(), 1);
        AddTask(1, 2, 1, "SFL-106", "Fix Safari drag ghost clipping on rounded cards", "Ensure translucent card ghost preserves border radius during drag.", "medium", "bug", 2, 0, pastDue, new[] { "css", "bug" }, Array.Empty<(string, bool)>(), new[] { ("Sofia Cruz", "Reproduced on macOS Safari 18.") }, 2);

        AddTask(1, 3, 1, "SFL-107", "HTML5 Drag-and-Drop card reorder engine", "Drop onto column tail or directly before any card for exact vertical order.", "urgent", "feature", 5, 2, pastDue, new[] { "kanban", "zero-js" }, new[] { ("Wire onDragStart / onDragOver / onDrop", true), ("Atomic position re-index", true), ("Highlight drop-before indicator", true) }, new[] { ("Maya Lin", "Feels super snappy with fine-grained islands!") }, 0);
        AddTask(1, 3, 1, "SFL-108", "Role-based persona switcher & permissions", "Support Admin, Tech Lead, and Member personas with RBAC controls.", "high", "feature", 3, 1, soon, new[] { "auth", "rbac" }, new[] { ("Sidebar role picker", true), ("Gate column modal to admin/lead", true) }, Array.Empty<(string, string)>(), 1);
        AddTask(1, 3, 1, "SFL-109", "Sprint auto-balancer capacity heuristic", "Distribute unassigned sprint items to members with lowest story-point load.", "urgent", "spike", 5, 3, soon, new[] { "queue", "sprints" }, new[] { ("Compute active open points per member", true), ("Assign unassigned tasks", false) }, Array.Empty<(string, string)>(), 2);

        AddTask(1, 4, 1, "SFL-110", "Dark theme CSS variable palette", "Instant client-side dark/light toggle persisted in reactive context.", "medium", "feature", 2, 4, today, new[] { "theme", "css" }, new[] { ("Define --surface tokens", true), ("Verify AA contrast", true) }, Array.Empty<(string, string)>(), 0);
        AddTask(1, 4, 1, "SFL-111", "Slide-over task detail drawer & checklists", "Edit task metadata, toggle subtasks, and post discussion comments.", "high", "feature", 5, 2, today, new[] { "drawer", "ux" }, new[] { ("Form fields", true), ("Subtask toggle", true), ("Comments feed", true) }, new[] { ("Noah Kim", "Shipped with zIndex('modal') stacking.") }, 1);
        AddTask(1, 4, 1, "SFL-112", "Zero-dependency .NET 8 server bootstrap", "Keep entire runtime and Roslyn compiler free of external NuGet packages.", "high", "chore", 3, 6, today, new[] { "runtime", "dotnet" }, new[] { ("Zero NuGet audit", true) }, Array.Empty<(string, string)>(), 2);

        // API tasks (6)
        AddTask(2, 5, 4, "API-201", "GraphQL persisted query registry", "Pre-register allow-listed query hashes for edge caching.", "medium", "spike", 5, 0, nextWeek, new[] { "graphql", "edge" }, Array.Empty<(string, bool)>(), Array.Empty<(string, string)>(), 0);
        AddTask(2, 6, 3, "API-202", "HMAC-SHA256 webhook signature rotation", "Support dual-key verification window during secret rollover.", "urgent", "feature", 5, 3, soon, new[] { "security", "webhooks" }, new[] { ("Sign X-SprintFlow-Sig", true), ("Rotate secret grace window", false) }, Array.Empty<(string, string)>(), 0);
        AddTask(2, 6, 3, "API-203", "OpenAPI 3.1 route schema exporter", "Auto-emit OpenAPI spec from [Route] attributes.", "medium", "feature", 3, 0, soon, new[] { "openapi" }, Array.Empty<(string, bool)>(), Array.Empty<(string, string)>(), 1);
        AddTask(2, 7, 3, "API-204", "Token-bucket per-tenant rate limiter", "Return Retry-After headers when burst quota is exceeded.", "urgent", "feature", 8, 3, pastDue, new[] { "perf", "security" }, new[] { ("Sliding counter", true), ("429 Retry-After header", false) }, new[] { ("Ethan Park", "Load test passed 14k req/s on single node.") }, 0);
        AddTask(2, 7, 3, "API-205", "Audit log streaming endpoint", "Expose cursor-paginated audit feed for SIEM ingestion.", "high", "feature", 3, 6, soon, new[] { "audit" }, Array.Empty<(string, bool)>(), Array.Empty<(string, string)>(), 1);
        AddTask(2, 8, 3, "API-206", "Idempotency key middleware", "Prevent duplicate writes on network retries.", "high", "chore", 3, 2, today, new[] { "reliability" }, new[] { ("Cache 24h responses", true) }, Array.Empty<(string, string)>(), 0);

        // MOB tasks (5)
        AddTask(3, 9, 0, "MOB-301", "Biometric workspace unlock", "FaceID / TouchID gate for switching enterprise workspaces.", "low", "feature", 3, 0, nextWeek, new[] { "ios", "auth" }, Array.Empty<(string, bool)>(), Array.Empty<(string, string)>(), 0);
        AddTask(3, 10, 5, "MOB-302", "Swipe card gestures for Done/Blocked", "One-handed quick triage on iOS and Android.", "medium", "feature", 5, 4, soon, new[] { "gestures", "ux" }, Array.Empty<(string, bool)>(), Array.Empty<(string, string)>(), 0);
        AddTask(3, 11, 5, "MOB-303", "Offline mutation outbox replay", "Queue card moves locally and flush on reconnect.", "urgent", "feature", 8, 5, soon, new[] { "offline", "sync" }, new[] { ("Indexed storage", true), ("Optimistic rollback", false) }, Array.Empty<(string, string)>(), 0);
        AddTask(3, 11, 5, "MOB-304", "Fix push notification deep link to drawer", "Open card drawer directly when tapping assignment push.", "high", "bug", 2, 4, pastDue, new[] { "push", "bug" }, Array.Empty<(string, bool)>(), Array.Empty<(string, string)>(), 1);
        AddTask(3, 12, 5, "MOB-305", "Adaptive dark mode status bar styling", "Match system theme chrome on iOS 18.", "low", "chore", 2, 5, today, new[] { "theme" }, new[] { ("Verify status bar contrast", true) }, Array.Empty<(string, string)>(), 0);

        _attachments.Add(new Attachment
        {
            Id = _nextAttId++,
            TaskId = 7,
            FileName = "dnd-spec.txt",
            ContentType = "text/plain",
            Bytes = Encoding.UTF8.GetBytes("SprintFlow HTML5 Drag-and-Drop Spec\n- Column drop appends to tail\n- Card drop inserts before target card\n- Atomic position re-index + WIP check\n")
        });

        LogActivityLocked("Maya Lin", "workspace_seed", "Initialized SprintFlow workspace (3 projects, 6 members, 23 tasks)");
        LogActivityLocked("Liam Reyes", "task_moved", "Moved SFL-107 into In Progress (3/3 WIP)");
        LogActivityLocked("Noah Kim", "task_completed", "Completed SFL-110 Dark theme CSS variable palette");
        LogActivityLocked("Ethan Park", "cron_audit", "Scheduled overdue audit scanned 3 projects");
    }

    private static string Initials(string name)
    {
        var parts = (name ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "?";
        if (parts.Length == 1) return parts[0].Length >= 2 ? parts[0][..2].ToUpperInvariant() : parts[0].ToUpperInvariant();
        return (parts[0][0].ToString() + parts[^1][0].ToString()).ToUpperInvariant();
    }

    private static void LogActivityLocked(string actor, string action, string summary)
    {
        _activities.Insert(0, new Activity
        {
            Id = _nextActId++,
            Actor = string.IsNullOrWhiteSpace(actor) ? "System" : actor,
            Action = action,
            Summary = summary,
            At = DateTime.UtcNow.ToString("HH:mm:ss") + " UTC"
        });
        if (_activities.Count > 60) _activities.RemoveRange(60, _activities.Count - 60);
    }

    private static Project ResolveProjectLocked(string? code)
    {
        string c = (code ?? "").Trim().ToUpperInvariant();
        return _projects.FirstOrDefault(p => p.Code == c) ?? _projects[0];
    }

    private static Member ActiveUserLocked()
    {
        return _members.FirstOrDefault(m => m.Id == _activeUserId) ?? _members[0];
    }

    private static Dict MemberDict(Member m) => new()
    {
        ["id"] = m.Id,
        ["name"] = m.Name,
        ["email"] = m.Email,
        ["role"] = m.Role,
        ["title"] = m.Title,
        ["avatarColor"] = m.AvatarColor,
        ["initials"] = Initials(m.Name),
        ["capacityPts"] = m.CapacityPts
    };

    private static Dict TaskDictLocked(TaskItem t, string today)
    {
        var asg = _members.FirstOrDefault(m => m.Id == t.AssigneeId);
        int checkDone = t.Checklist.Count(c => c.Done);
        int attCount = _attachments.Count(a => a.TaskId == t.Id);
        bool overdue = !string.IsNullOrEmpty(t.DueDate) && string.CompareOrdinal(t.DueDate, today) < 0;
        var col = _columns.FirstOrDefault(c => c.Id == t.ColumnId);
        bool isDone = col?.IsDone ?? false;

        return new Dict
        {
            ["id"] = t.Id,
            ["projectId"] = t.ProjectId,
            ["columnId"] = t.ColumnId,
            ["sprintId"] = t.SprintId,
            ["code"] = t.Code,
            ["title"] = t.Title,
            ["description"] = t.Description,
            ["priority"] = t.Priority,
            ["type"] = t.Type,
            ["storyPoints"] = t.StoryPoints,
            ["assigneeId"] = t.AssigneeId,
            ["assigneeName"] = asg?.Name ?? "Unassigned",
            ["assigneeInitials"] = asg != null ? Initials(asg.Name) : "?",
            ["assigneeColor"] = asg?.AvatarColor ?? "#94a3b8",
            ["dueDate"] = t.DueDate,
            ["dueShort"] = t.DueDate.Length >= 10 ? t.DueDate[5..] : t.DueDate,
            ["isOverdue"] = overdue && !isDone,
            ["isDone"] = isDone,
            ["labels"] = t.Labels.Select(l => (object?)l).ToList(),
            ["labelsCsv"] = string.Join(", ", t.Labels),
            ["checkDone"] = checkDone,
            ["checkTotal"] = t.Checklist.Count,
            ["commentsCount"] = t.Comments.Count,
            ["attachmentsCount"] = attCount,
            ["position"] = t.Position
        };
    }

    public static Dict CurrentUser()
    {
        lock (Gate) return MemberDict(ActiveUserLocked());
    }

    public static List<Dict> DemoUsers()
    {
        lock (Gate) return _members.Select(MemberDict).ToList();
    }

    public static Dict SwitchUser(int userId)
    {
        lock (Gate)
        {
            var found = _members.FirstOrDefault(m => m.Id == userId);
            if (found != null)
            {
                _activeUserId = found.Id;
                LogActivityLocked(found.Name, "role_switch", $"Switched active persona to {found.Name} ({found.Role})");
            }
            return MemberDict(ActiveUserLocked());
        }
    }

    public static List<Dict> ListProjects()
    {
        lock (Gate)
        {
            var doneColIds = _columns.Where(c => c.IsDone).Select(c => c.Id).ToHashSet();
            return _projects.Select(p => new Dict
            {
                ["id"] = p.Id,
                ["code"] = p.Code,
                ["name"] = p.Name,
                ["color"] = p.Color,
                ["openCount"] = _tasks.Count(t => t.ProjectId == p.Id && !doneColIds.Contains(t.ColumnId))
            }).ToList();
        }
    }

    public static Dict LoadBoard(string? projectCode)
    {
        lock (Gate)
        {
            var proj = ResolveProjectLocked(projectCode);
            var cols = _columns.Where(c => c.ProjectId == proj.Id).OrderBy(c => c.Position).ThenBy(c => c.Id).ToList();
            var sprints = _sprints.Where(s => s.ProjectId == proj.Id).OrderBy(s => s.Id).ToList();
            var activeSprint = sprints.FirstOrDefault(s => s.Status == "active");
            string today = DateTime.UtcNow.ToString("yyyy-MM-dd");

            var colDicts = new List<Dict>();
            for (int i = 0; i < cols.Count; i++)
            {
                var c = cols[i];
                colDicts.Add(new Dict
                {
                    ["id"] = c.Id,
                    ["name"] = c.Name,
                    ["color"] = c.Color,
                    ["wipLimit"] = c.WipLimit,
                    ["isDone"] = c.IsDone,
                    ["prevColId"] = i > 0 ? cols[i - 1].Id : 0,
                    ["nextColId"] = i < cols.Count - 1 ? cols[i + 1].Id : 0
                });
            }

            var tasks = _tasks
                .Where(t => t.ProjectId == proj.Id)
                .OrderBy(t => t.ColumnId).ThenBy(t => t.Position).ThenBy(t => t.Id)
                .Select(t => TaskDictLocked(t, today))
                .ToList();

            var metrics = ComputeMetricsLocked(proj);

            return new Dict
            {
                ["project"] = new Dict { ["id"] = proj.Id, ["code"] = proj.Code, ["name"] = proj.Name, ["color"] = proj.Color },
                ["columns"] = colDicts,
                ["sprints"] = sprints.Select(s => new Dict
                {
                    ["id"] = s.Id, ["name"] = s.Name, ["status"] = s.Status, ["goal"] = s.Goal,
                    ["startDate"] = s.StartDate, ["endDate"] = s.EndDate
                }).ToList(),
                ["users"] = _members.Select(MemberDict).ToList(),
                ["tasks"] = tasks,
                ["activeSprintId"] = activeSprint?.Id ?? 0,
                ["metrics"] = metrics
            };
        }
    }

    public static Dict ProjectMetrics(string? projectCode)
    {
        lock (Gate) return ComputeMetricsLocked(ResolveProjectLocked(projectCode));
    }

    private static Dict ComputeMetricsLocked(Project proj)
    {
        string today = DateTime.UtcNow.ToString("yyyy-MM-dd");
        var cols = _columns.Where(c => c.ProjectId == proj.Id).ToList();
        var doneIds = cols.Where(c => c.IsDone).Select(c => c.Id).ToHashSet();
        var pTasks = _tasks.Where(t => t.ProjectId == proj.Id).ToList();

        int totalTasks = pTasks.Count;
        int doneTasks = pTasks.Count(t => doneIds.Contains(t.ColumnId));
        int openTasks = totalTasks - doneTasks;
        int totalPts = pTasks.Sum(t => t.StoryPoints);
        int donePts = pTasks.Where(t => doneIds.Contains(t.ColumnId)).Sum(t => t.StoryPoints);
        int pct = totalPts > 0 ? (int)Math.Round(donePts * 100.0 / totalPts) : 0;
        int unassigned = pTasks.Count(t => t.AssigneeId == 0 && !doneIds.Contains(t.ColumnId));
        int overdue = pTasks.Count(t => !doneIds.Contains(t.ColumnId) && !string.IsNullOrEmpty(t.DueDate) && string.CompareOrdinal(t.DueDate, today) < 0);
        int wipAlerts = cols.Count(c => c.WipLimit > 0 && pTasks.Count(t => t.ColumnId == c.Id) > c.WipLimit);

        return new Dict
        {
            ["project"] = proj.Code,
            ["totalTasks"] = totalTasks,
            ["openTasks"] = openTasks,
            ["doneTasks"] = doneTasks,
            ["totalPoints"] = totalPts,
            ["donePoints"] = donePts,
            ["completionPct"] = pct,
            ["unassignedTasks"] = unassigned,
            ["overdueTasks"] = overdue,
            ["wipAlerts"] = wipAlerts,
            ["totalAlerts"] = wipAlerts + overdue
        };
    }

    public static Dict MoveTask(int taskId, int targetColId, int beforeTaskId)
    {
        lock (Gate)
        {
            var task = _tasks.FirstOrDefault(t => t.Id == taskId)
                ?? throw new LynErrors.HttpError($"Task #{taskId} not found.", 404);
            var targetCol = _columns.FirstOrDefault(c => c.Id == targetColId)
                ?? throw new LynErrors.HttpError($"Column #{targetColId} not found.", 404);

            task.ColumnId = targetCol.Id;
            var colTasks = _tasks
                .Where(t => t.ColumnId == targetCol.Id && t.Id != task.Id)
                .OrderBy(t => t.Position).ThenBy(t => t.Id)
                .ToList();

            if (beforeTaskId > 0)
            {
                int idx = colTasks.FindIndex(t => t.Id == beforeTaskId);
                if (idx >= 0) colTasks.Insert(idx, task);
                else colTasks.Add(task);
            }
            else
            {
                colTasks.Add(task);
            }

            for (int i = 0; i < colTasks.Count; i++) colTasks[i].Position = i;

            int count = colTasks.Count;
            bool wipExceeded = targetCol.WipLimit > 0 && count > targetCol.WipLimit;
            LogActivityLocked(ActiveUserLocked().Name, "task_moved", $"Moved {task.Code} to {targetCol.Name}" + (wipExceeded ? $" (WIP {count}/{targetCol.WipLimit})" : ""));

            return new Dict
            {
                ["ok"] = true,
                ["columnName"] = targetCol.Name,
                ["columnCount"] = count,
                ["wipLimit"] = targetCol.WipLimit,
                ["wipExceeded"] = wipExceeded
            };
        }
    }

    public static Dict QuickCreateTask(int projectId, int columnId, string title, int sprintId)
    {
        lock (Gate)
        {
            string clean = (title ?? "").Trim();
            if (clean.Length < 2) throw new LynErrors.HttpError("Task title must be at least 2 characters.", 422);
            var proj = _projects.FirstOrDefault(p => p.Id == projectId) ?? _projects[0];
            var col = _columns.FirstOrDefault(c => c.Id == columnId && c.ProjectId == proj.Id)
                ?? _columns.First(c => c.ProjectId == proj.Id);

            int pos = _tasks.Count(t => t.ColumnId == col.Id);
            string code = $"{proj.Code}-{proj.NextSeq++}";
            var task = new TaskItem
            {
                Id = _nextTaskId++,
                ProjectId = proj.Id,
                ColumnId = col.Id,
                SprintId = sprintId,
                Code = code,
                Title = clean,
                Priority = "medium",
                Type = "feature",
                StoryPoints = 3,
                AssigneeId = ActiveUserLocked().Id,
                Position = pos
            };
            _tasks.Add(task);
            LogActivityLocked(ActiveUserLocked().Name, "task_created", $"Created {code}: {clean}");
            return new Dict { ["id"] = task.Id, ["code"] = code, ["title"] = clean };
        }
    }

    public static Dict GetTaskDetail(int taskId)
    {
        lock (Gate)
        {
            var t = _tasks.FirstOrDefault(x => x.Id == taskId)
                ?? throw new LynErrors.HttpError($"Task #{taskId} not found.", 404);
            var d = TaskDictLocked(t, DateTime.UtcNow.ToString("yyyy-MM-dd"));
            d["checklist"] = t.Checklist.Select((c, i) => new Dict { ["idx"] = i, ["text"] = c.Text, ["done"] = c.Done }).ToList();
            d["comments"] = t.Comments.Select(c => new Dict { ["id"] = c.Id, ["author"] = c.Author, ["body"] = c.Body, ["at"] = c.At }).ToList();
            d["attachments"] = _attachments.Where(a => a.TaskId == t.Id).Select(a => new Dict
            {
                ["id"] = a.Id,
                ["fileName"] = a.FileName,
                ["sizeKb"] = Math.Max(1, (int)Math.Round(a.Bytes.Length / 1024.0)),
                ["downloadUrl"] = $"/api/attachments/{a.Id}"
            }).ToList();
            return d;
        }
    }

    public static Dict SaveTaskDetail(int taskId, string title, string desc, int colId, int sprintId, string priority, string type, int pts, int assigneeId, string dueDate, string labelsCsv)
    {
        lock (Gate)
        {
            var t = _tasks.FirstOrDefault(x => x.Id == taskId)
                ?? throw new LynErrors.HttpError($"Task #{taskId} not found.", 404);
            string cleanTitle = (title ?? "").Trim();
            if (cleanTitle.Length < 2) throw new LynErrors.HttpError("Title is required.", 422);

            t.Title = cleanTitle;
            t.Description = (desc ?? "").Trim();
            if (_columns.Any(c => c.Id == colId)) t.ColumnId = colId;
            t.SprintId = sprintId;
            t.Priority = priority is "urgent" or "high" or "medium" or "low" ? priority : "medium";
            t.Type = type is "feature" or "bug" or "chore" or "spike" ? type : "feature";
            t.StoryPoints = Math.Clamp(pts, 0, 40);
            t.AssigneeId = assigneeId;
            t.DueDate = (dueDate ?? "").Trim();
            t.Labels = (labelsCsv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct().Take(6).ToList();

            LogActivityLocked(ActiveUserLocked().Name, "task_updated", $"Updated {t.Code} ({t.Priority}, {t.StoryPoints}pt)");
            return GetTaskDetail(t.Id);
        }
    }

    public static Dict DeleteTask(int taskId)
    {
        lock (Gate)
        {
            var t = _tasks.FirstOrDefault(x => x.Id == taskId)
                ?? throw new LynErrors.HttpError($"Task #{taskId} not found.", 404);
            _tasks.Remove(t);
            LogActivityLocked(ActiveUserLocked().Name, "task_deleted", $"Deleted {t.Code}: {t.Title}");
            return new Dict { ["ok"] = true, ["code"] = t.Code };
        }
    }

    public static List<Dict> AddChecklistItem(int taskId, string text)
    {
        lock (Gate)
        {
            var t = _tasks.FirstOrDefault(x => x.Id == taskId)
                ?? throw new LynErrors.HttpError($"Task #{taskId} not found.", 404);
            string clean = (text ?? "").Trim();
            if (clean.Length == 0) throw new LynErrors.HttpError("Subtask text is required.", 422);
            t.Checklist.Add(new CheckItem { Text = clean, Done = false });
            LogActivityLocked(ActiveUserLocked().Name, "checklist_add", $"Added subtask on {t.Code}");
            return t.Checklist.Select((c, i) => new Dict { ["idx"] = i, ["text"] = c.Text, ["done"] = c.Done }).ToList();
        }
    }

    public static List<Dict> ToggleChecklistItem(int taskId, int idx)
    {
        lock (Gate)
        {
            var t = _tasks.FirstOrDefault(x => x.Id == taskId)
                ?? throw new LynErrors.HttpError($"Task #{taskId} not found.", 404);
            if (idx >= 0 && idx < t.Checklist.Count) t.Checklist[idx].Done = !t.Checklist[idx].Done;
            return t.Checklist.Select((c, i) => new Dict { ["idx"] = i, ["text"] = c.Text, ["done"] = c.Done }).ToList();
        }
    }

    public static List<Dict> AddComment(int taskId, string body)
    {
        lock (Gate)
        {
            var t = _tasks.FirstOrDefault(x => x.Id == taskId)
                ?? throw new LynErrors.HttpError($"Task #{taskId} not found.", 404);
            string clean = (body ?? "").Trim();
            if (clean.Length == 0) throw new LynErrors.HttpError("Comment cannot be empty.", 422);
            var user = ActiveUserLocked();
            t.Comments.Add(new Comment
            {
                Id = _nextCommentId++,
                Author = user.Name,
                Body = clean,
                At = DateTime.UtcNow.ToString("HH:mm") + " UTC"
            });
            LogActivityLocked(user.Name, "comment_posted", $"Commented on {t.Code}");
            return t.Comments.Select(c => new Dict { ["id"] = c.Id, ["author"] = c.Author, ["body"] = c.Body, ["at"] = c.At }).ToList();
        }
    }

    public static Dict SaveColumn(int projectId, int colId, string name, string color, int wipLimit)
    {
        lock (Gate)
        {
            var user = ActiveUserLocked();
            if (user.Role is not ("admin" or "lead"))
                throw new LynErrors.HttpError("Only Admin or Tech Lead can modify board columns.", 403);

            string clean = (name ?? "").Trim();
            if (clean.Length < 2) throw new LynErrors.HttpError("Column name is required.", 422);
            string safeColor = string.IsNullOrWhiteSpace(color) ? "#6366f1" : color.Trim();
            int safeWip = Math.Clamp(wipLimit, 0, 50);

            if (colId > 0)
            {
                var col = _columns.FirstOrDefault(c => c.Id == colId)
                    ?? throw new LynErrors.HttpError($"Column #{colId} not found.", 404);
                col.Name = clean;
                col.Color = safeColor;
                col.WipLimit = safeWip;
                LogActivityLocked(user.Name, "column_updated", $"Updated column '{clean}' (WIP: {safeWip})");
                return new Dict { ["id"] = col.Id, ["name"] = col.Name };
            }
            else
            {
                int pos = _columns.Count(c => c.ProjectId == projectId);
                var col = new Column { Id = _nextColId++, ProjectId = projectId, Name = clean, Color = safeColor, WipLimit = safeWip, Position = pos };
                _columns.Add(col);
                LogActivityLocked(user.Name, "column_created", $"Added column '{clean}'");
                return new Dict { ["id"] = col.Id, ["name"] = col.Name };
            }
        }
    }

    public static Dict AddAttachment(int taskId, string fileName, string contentType, byte[] bytes)
    {
        lock (Gate)
        {
            var t = _tasks.FirstOrDefault(x => x.Id == taskId)
                ?? throw new LynErrors.HttpError($"Task #{taskId} not found.", 404);
            var att = new Attachment
            {
                Id = _nextAttId++,
                TaskId = taskId,
                FileName = string.IsNullOrWhiteSpace(fileName) ? "attachment.bin" : fileName,
                ContentType = string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType,
                Bytes = bytes ?? Array.Empty<byte>()
            };
            _attachments.Add(att);
            LogActivityLocked(ActiveUserLocked().Name, "attachment_uploaded", $"Attached '{att.FileName}' to {t.Code}");
            return new Dict
            {
                ["id"] = att.Id,
                ["fileName"] = att.FileName,
                ["sizeKb"] = Math.Max(1, (int)Math.Round(att.Bytes.Length / 1024.0)),
                ["downloadUrl"] = $"/api/attachments/{att.Id}"
            };
        }
    }

    public static Attachment? FindAttachment(int attId)
    {
        lock (Gate) return _attachments.FirstOrDefault(a => a.Id == attId);
    }

    // ── Sprints & Backlog ────────────────────────────────────────────────────

    public static Dict LoadSprintsOverview(string? projectCode)
    {
        lock (Gate)
        {
            var proj = ResolveProjectLocked(projectCode);
            string today = DateTime.UtcNow.ToString("yyyy-MM-dd");
            var doneIds = _columns.Where(c => c.ProjectId == proj.Id && c.IsDone).Select(c => c.Id).ToHashSet();
            var sprints = _sprints.Where(s => s.ProjectId == proj.Id).OrderBy(s => s.Id).ToList();
            var active = sprints.FirstOrDefault(s => s.Status == "active");

            var sprintList = sprints.Select(s =>
            {
                var stasks = _tasks.Where(t => t.ProjectId == proj.Id && t.SprintId == s.Id).OrderBy(t => t.Position).ToList();
                int totalPts = stasks.Sum(t => t.StoryPoints);
                int donePts = stasks.Where(t => doneIds.Contains(t.ColumnId)).Sum(t => t.StoryPoints);
                int pct = totalPts > 0 ? (int)Math.Round(donePts * 100.0 / totalPts) : 0;
                return new Dict
                {
                    ["id"] = s.Id,
                    ["name"] = s.Name,
                    ["goal"] = s.Goal,
                    ["status"] = s.Status,
                    ["startDate"] = s.StartDate,
                    ["endDate"] = s.EndDate,
                    ["totalPts"] = totalPts,
                    ["donePts"] = donePts,
                    ["pct"] = pct,
                    ["tasks"] = stasks.Select(t => TaskDictLocked(t, today)).ToList()
                };
            }).ToList();

            var backlog = _tasks
                .Where(t => t.ProjectId == proj.Id && t.SprintId == 0)
                .OrderBy(t => t.Position)
                .Select(t => TaskDictLocked(t, today))
                .ToList();

            return new Dict
            {
                ["project"] = new Dict { ["id"] = proj.Id, ["code"] = proj.Code, ["name"] = proj.Name, ["color"] = proj.Color },
                ["projects"] = ListProjects(),
                ["activeSprintId"] = active?.Id ?? 0,
                ["sprints"] = sprintList,
                ["backlog"] = backlog
            };
        }
    }

    public static Dict AssignTaskSprint(int taskId, int targetSprintId)
    {
        lock (Gate)
        {
            var t = _tasks.FirstOrDefault(x => x.Id == taskId)
                ?? throw new LynErrors.HttpError($"Task #{taskId} not found.", 404);
            t.SprintId = Math.Max(0, targetSprintId);
            var sp = _sprints.FirstOrDefault(s => s.Id == targetSprintId);
            LogActivityLocked(ActiveUserLocked().Name, "sprint_assign", sp != null ? $"Scheduled {t.Code} into {sp.Name}" : $"Moved {t.Code} back to Product Backlog");
            return new Dict { ["ok"] = true };
        }
    }

    public static Dict TransitionSprint(int sprintId, string status)
    {
        lock (Gate)
        {
            var user = ActiveUserLocked();
            if (user.Role is not ("admin" or "lead"))
                throw new LynErrors.HttpError("Only Admin or Tech Lead can start or complete sprints.", 403);
            var sp = _sprints.FirstOrDefault(s => s.Id == sprintId)
                ?? throw new LynErrors.HttpError($"Sprint #{sprintId} not found.", 404);

            int rolledOver = 0;
            if (status == "active")
            {
                foreach (var other in _sprints.Where(s => s.ProjectId == sp.ProjectId && s.Status == "active"))
                    other.Status = "planned";
                sp.Status = "active";
            }
            else if (status == "completed")
            {
                sp.Status = "completed";
                var doneIds = _columns.Where(c => c.ProjectId == sp.ProjectId && c.IsDone).Select(c => c.Id).ToHashSet();
                foreach (var t in _tasks.Where(t => t.SprintId == sp.Id && !doneIds.Contains(t.ColumnId)))
                {
                    t.SprintId = 0;
                    rolledOver++;
                }
            }
            LogActivityLocked(user.Name, "sprint_transition", $"Marked {sp.Name} as {status}" + (rolledOver > 0 ? $" ({rolledOver} rolled over)" : ""));
            return new Dict { ["ok"] = true, ["status"] = sp.Status, ["rolledOver"] = rolledOver };
        }
    }

    public static Dict CreateSprint(int projectId, string name, string goal, string startDate, string endDate)
    {
        lock (Gate)
        {
            var user = ActiveUserLocked();
            if (user.Role is not ("admin" or "lead"))
                throw new LynErrors.HttpError("Only Admin or Tech Lead can plan sprints.", 403);
            string clean = (name ?? "").Trim();
            if (clean.Length < 2) throw new LynErrors.HttpError("Sprint name is required.", 422);
            var sp = new Sprint
            {
                Id = _nextSprintId++,
                ProjectId = projectId,
                Name = clean,
                Goal = (goal ?? "").Trim(),
                Status = "planned",
                StartDate = string.IsNullOrWhiteSpace(startDate) ? DateTime.UtcNow.ToString("yyyy-MM-dd") : startDate.Trim(),
                EndDate = string.IsNullOrWhiteSpace(endDate) ? DateTime.UtcNow.AddDays(14).ToString("yyyy-MM-dd") : endDate.Trim()
            };
            _sprints.Add(sp);
            LogActivityLocked(user.Name, "sprint_created", $"Planned sprint '{clean}'");
            return new Dict { ["id"] = sp.Id, ["name"] = sp.Name };
        }
    }

    public static Dict AutoBalanceProject(int projectId)
    {
        lock (Gate)
        {
            var proj = _projects.FirstOrDefault(p => p.Id == projectId) ?? _projects[0];
            var doneIds = _columns.Where(c => c.IsDone).Select(c => c.Id).ToHashSet();
            var unassigned = _tasks.Where(t => t.ProjectId == proj.Id && t.AssigneeId == 0 && !doneIds.Contains(t.ColumnId)).ToList();

            int assigned = 0;
            foreach (var t in unassigned)
            {
                var best = _members
                    .OrderBy(m => _tasks.Where(x => x.AssigneeId == m.Id && !doneIds.Contains(x.ColumnId)).Sum(x => x.StoryPoints) / (double)Math.Max(1, m.CapacityPts))
                    .First();
                t.AssigneeId = best.Id;
                assigned++;
            }

            var job = new JobRecord
            {
                Id = _nextJobId++,
                Kind = "auto_balance_sprint",
                Step = $"Balanced {assigned} unassigned task(s) in {proj.Code}",
                Status = "completed",
                Progress = 100,
                Summary = $"Assigned {assigned} task(s) across {_members.Count} team members"
            };
            _jobs.Insert(0, job);
            LogActivityLocked(ActiveUserLocked().Name, "queue_balance", $"Auto-balance job #{job.Id}: {job.Step}");
            return new Dict { ["jobId"] = job.Id, ["assigned"] = assigned, ["summary"] = job.Step };
        }
    }

    // ── Team & Digest ────────────────────────────────────────────────────────

    public static Dict LoadTeamWorkload()
    {
        lock (Gate)
        {
            var doneIds = _columns.Where(c => c.IsDone).Select(c => c.Id).ToHashSet();
            var members = _members.Select(m =>
            {
                var open = _tasks.Where(t => t.AssigneeId == m.Id && !doneIds.Contains(t.ColumnId)).ToList();
                int openPts = open.Sum(t => t.StoryPoints);
                int donePts = _tasks.Where(t => t.AssigneeId == m.Id && doneIds.Contains(t.ColumnId)).Sum(t => t.StoryPoints);
                int util = (int)Math.Round(openPts * 100.0 / Math.Max(1, m.CapacityPts));
                string status = util > 100 ? "overloaded" : (util >= 60 ? "optimal" : "available");
                return new Dict
                {
                    ["id"] = m.Id,
                    ["name"] = m.Name,
                    ["email"] = m.Email,
                    ["title"] = m.Title,
                    ["role"] = m.Role,
                    ["avatarColor"] = m.AvatarColor,
                    ["initials"] = Initials(m.Name),
                    ["capacityPts"] = m.CapacityPts,
                    ["openPts"] = openPts,
                    ["donePts"] = donePts,
                    ["openTasks"] = open.Count,
                    ["urgent"] = open.Count(t => t.Priority == "urgent"),
                    ["bugs"] = open.Count(t => t.Type == "bug"),
                    ["utilizationPct"] = util,
                    ["barPct"] = Math.Min(100, util),
                    ["status"] = status
                };
            }).ToList();

            var unassigned = _tasks.Where(t => t.AssigneeId == 0 && !doneIds.Contains(t.ColumnId)).ToList();
            return new Dict
            {
                ["members"] = members,
                ["unassignedCount"] = unassigned.Count,
                ["unassignedPts"] = unassigned.Sum(t => t.StoryPoints),
                ["sentDigestsCount"] = _sentDigests,
                ["lastDigest"] = _lastDigest
            };
        }
    }

    public static Dict SendSprintDigest(string recipient)
    {
        lock (Gate)
        {
            var user = ActiveUserLocked();
            if (user.Role is not ("admin" or "lead"))
                throw new LynErrors.HttpError("Only Admin or Tech Lead can send digest emails.", 403);
            string to = (recipient ?? "").Trim();
            if (string.IsNullOrEmpty(to) || !to.Contains('@'))
                throw new LynErrors.HttpError("Please enter a valid recipient email.", 422);

            var team = LoadTeamWorkload();
            var sb = new StringBuilder();
            sb.AppendLine($"To: {to}");
            sb.AppendLine($"Subject: SprintFlow Weekly Workload Digest — {DateTime.UtcNow:yyyy-MM-dd}");
            sb.AppendLine($"From: digest@sprintflow.io (Queued via Lyn Mailer)");
            sb.AppendLine(new string('-', 60));
            sb.AppendLine($"Unassigned Tasks: {team["unassignedCount"]} ({team["unassignedPts"]} pts)");
            sb.AppendLine();
            foreach (var m in (List<Dict>)team["members"]!)
            {
                sb.AppendLine($"  • {m["name"],-14} ({m["role"],-6}) — {m["openPts"],2}/{m["capacityPts"]} pts ({m["utilizationPct"]}%) [{m["status"].ToString()!.ToUpperInvariant()}]");
            }
            _sentDigests++;
            _lastDigest = sb.ToString();

            var job = new JobRecord
            {
                Id = _nextJobId++,
                Kind = "mail_digest",
                Step = $"Delivered workload digest to {to}",
                Status = "completed",
                Progress = 100
            };
            _jobs.Insert(0, job);
            LogActivityLocked(user.Name, "mail_digest", $"Queued & delivered Sprint Digest email #{job.Id} to {to}");
            return new Dict { ["jobId"] = job.Id, ["to"] = to, ["preview"] = _lastDigest };
        }
    }

    // ── Insights, CSV Export & Scheduled Cron ────────────────────────────────

    public static Dict LoadInsights(string? projectCode)
    {
        lock (Gate)
        {
            var proj = ResolveProjectLocked(projectCode);
            var pTasks = _tasks.Where(t => t.ProjectId == proj.Id).ToList();
            int total = Math.Max(1, pTasks.Count);
            var prios = new[] { "urgent", "high", "medium", "low" }.Select(pr =>
            {
                int cnt = pTasks.Count(t => t.Priority == pr);
                return new Dict
                {
                    ["key"] = pr,
                    ["label"] = char.ToUpperInvariant(pr[0]) + pr[1..],
                    ["count"] = cnt,
                    ["pct"] = (int)Math.Round(cnt * 100.0 / total)
                };
            }).ToList();

            var scheduled = new List<Dict>
            {
                new() { ["name"] = "kanban:overdue-audit", ["expression"] = "0 8 * * *", ["description"] = "Scan all projects for overdue cards & notify leads", ["nextRun"] = "Tomorrow 08:00 UTC" },
                new() { ["name"] = "kanban:wip-watchdog", ["expression"] = "*/30 * * * *", ["description"] = "Flag columns exceeding WIP limits in activity log", ["nextRun"] = "In 18 min" },
                new() { ["name"] = "kanban:weekly-digest", ["expression"] = "0 9 * * 1", ["description"] = "Queue story-point utilization digest email", ["nextRun"] = "Monday 09:00 UTC" }
            };

            return new Dict
            {
                ["project"] = new Dict { ["id"] = proj.Id, ["code"] = proj.Code, ["name"] = proj.Name, ["color"] = proj.Color },
                ["projects"] = ListProjects(),
                ["totalTasks"] = pTasks.Count,
                ["priorities"] = prios,
                ["scheduledTasks"] = scheduled,
                ["activities"] = _activities.Take(12).Select(a => new Dict { ["id"] = a.Id, ["actor"] = a.Actor, ["action"] = a.Action, ["summary"] = a.Summary, ["at"] = a.At }).ToList(),
                ["recentJobs"] = _jobs.Take(8).Select(j => new Dict { ["jobId"] = j.Id, ["kind"] = j.Kind, ["step"] = j.Step, ["status"] = j.Status, ["progress"] = j.Progress, ["hasCsv"] = !string.IsNullOrEmpty(j.CsvContent) }).ToList()
            };
        }
    }

    public static Dict ExportProjectCsv(int projectId)
    {
        lock (Gate)
        {
            var proj = _projects.FirstOrDefault(p => p.Id == projectId) ?? _projects[0];
            var colNames = _columns.ToDictionary(c => c.Id, c => c.Name);
            var memNames = _members.ToDictionary(m => m.Id, m => m.Name);
            var sb = new StringBuilder();
            sb.AppendLine("code,title,column,priority,type,story_points,assignee,due_date");
            foreach (var t in _tasks.Where(x => x.ProjectId == proj.Id).OrderBy(x => x.Id))
            {
                string col = colNames.GetValueOrDefault(t.ColumnId, "");
                string asg = memNames.GetValueOrDefault(t.AssigneeId, "Unassigned");
                sb.AppendLine($"\"{t.Code}\",\"{t.Title.Replace("\"", "\"\"")}\",\"{col}\",\"{t.Priority}\",\"{t.Type}\",{t.StoryPoints},\"{asg}\",\"{t.DueDate}\"");
            }
            var job = new JobRecord
            {
                Id = _nextJobId++,
                Kind = "export_project_csv",
                Step = $"Exported {_tasks.Count(x => x.ProjectId == proj.Id)} tasks from {proj.Code}",
                Status = "completed",
                Progress = 100,
                CsvContent = sb.ToString(),
                CsvFileName = $"{proj.Code.ToLowerInvariant()}-tasks.csv"
            };
            _jobs.Insert(0, job);
            LogActivityLocked(ActiveUserLocked().Name, "csv_export", $"CSV export job #{job.Id} ready for {proj.Code}");
            return new Dict { ["jobId"] = job.Id, ["fileName"] = job.CsvFileName, ["downloadUrl"] = $"/api/exports/{job.Id}/download" };
        }
    }

    public static JobRecord? FindJob(int jobId)
    {
        lock (Gate) return _jobs.FirstOrDefault(j => j.Id == jobId);
    }

    public static Dict RunScheduledTasks()
    {
        lock (Gate)
        {
            string today = DateTime.UtcNow.ToString("yyyy-MM-dd");
            var doneIds = _columns.Where(c => c.IsDone).Select(c => c.Id).ToHashSet();
            int overdue = _tasks.Count(t => !doneIds.Contains(t.ColumnId) && !string.IsNullOrEmpty(t.DueDate) && string.CompareOrdinal(t.DueDate, today) < 0);
            int wip = _columns.Count(c => c.WipLimit > 0 && _tasks.Count(t => t.ColumnId == c.Id) > c.WipLimit);
            LogActivityLocked("Cron Scheduler", "cron_run", $"Ran overdue-audit ({overdue} overdue) & wip-watchdog ({wip} WIP alerts)");
            return new Dict { ["ok"] = true, ["overdueTasks"] = overdue, ["wipAlerts"] = wip, ["summary"] = $"kanban:overdue-audit ({overdue} overdue), kanban:wip-watchdog ({wip} WIP)" };
        }
    }

    // ── Admin Console Helpers ────────────────────────────────────────────────

    public static List<Dict> AdminColumnChart(string project = "SFL")
    {
        lock (Gate)
        {
            var proj = ResolveProjectLocked(project);
            return _columns.Where(c => c.ProjectId == proj.Id).OrderBy(c => c.Position).Select(c => new Dict
            {
                ["label"] = c.Name,
                ["value"] = _tasks.Count(t => t.ColumnId == c.Id),
                ["color"] = c.Color
            }).ToList();
        }
    }

    public static List<Dict> AdminListUsers(string role = "", string search = "")
    {
        lock (Gate)
        {
            string rf = (role ?? "").Trim().ToLowerInvariant();
            string q = (search ?? "").Trim().ToLowerInvariant();
            return _members
                .Where(m => (rf == "" || m.Role == rf) && (q == "" || m.Name.ToLowerInvariant().Contains(q) || m.Email.ToLowerInvariant().Contains(q)))
                .Select(m => new Dict { ["id"] = m.Id, ["name"] = m.Name, ["email"] = m.Email, ["role"] = m.Role, ["title"] = m.Title, ["capacity"] = m.CapacityPts })
                .ToList();
        }
    }

    public static Dict AdminCreateMember(string name, string email, string role = "member", string title = "Engineer")
    {
        lock (Gate)
        {
            string cn = (name ?? "").Trim();
            string ce = (email ?? "").Trim().ToLowerInvariant();
            string cr = (role ?? "member").Trim().ToLowerInvariant();
            if (cn.Length < 2 || !ce.Contains('@')) throw new LynErrors.HttpError("Valid name and email are required.", 422);
            if (_members.Any(m => m.Email == ce)) throw new LynErrors.HttpError($"Account {ce} already exists.", 409);
            if (cr is not ("admin" or "lead" or "member")) cr = "member";
            string[] colors = { "#4f46e5", "#0ea5e9", "#10b981", "#f59e0b", "#ec4899" };
            var m = new Member
            {
                Id = _nextUserId++,
                Name = cn,
                Email = ce,
                Role = cr,
                Title = string.IsNullOrWhiteSpace(title) ? "Engineer" : title.Trim(),
                AvatarColor = colors[_members.Count % colors.Length],
                CapacityPts = 16
            };
            _members.Add(m);
            LogActivityLocked("Admin Console", "member_created", $"Provisioned {m.Name} ({m.Role})");
            return MemberDict(m);
        }
    }

    public static List<Dict> AdminListTasks(string project = "SFL", string priority = "")
    {
        lock (Gate)
        {
            var proj = string.IsNullOrWhiteSpace(project) ? null : _projects.FirstOrDefault(p => p.Code == project.Trim().ToUpperInvariant());
            string pr = (priority ?? "").Trim().ToLowerInvariant();
            var colNames = _columns.ToDictionary(c => c.Id, c => c.Name);
            return _tasks
                .Where(t => (proj == null || t.ProjectId == proj.Id) && (pr == "" || t.Priority == pr))
                .OrderBy(t => t.Id)
                .Select(t => new Dict
                {
                    ["code"] = t.Code,
                    ["title"] = t.Title,
                    ["column"] = colNames.GetValueOrDefault(t.ColumnId, ""),
                    ["priority"] = t.Priority,
                    ["story_points"] = t.StoryPoints,
                    ["due_date"] = t.DueDate
                }).ToList();
        }
    }

    public static List<Dict> AdminActivityLog(int limit = 30)
    {
        lock (Gate)
        {
            int lim = Math.Clamp(limit, 1, 100);
            return _activities.Take(lim).Select(a => new Dict
            {
                ["id"] = a.Id,
                ["actor"] = a.Actor,
                ["action"] = a.Action,
                ["summary"] = a.Summary,
                ["created_at"] = a.At
            }).ToList();
        }
    }

    public static Dict AdminWorkspaceInfo()
    {
        lock (Gate)
        {
            return new Dict
            {
                ["application"] = "SprintFlow Kanban (Lyn C#)",
                ["dotnet_runtime"] = Environment.Version.ToString(),
                ["projects"] = _projects.Count,
                ["columns"] = _columns.Count,
                ["sprints"] = _sprints.Count,
                ["tasks"] = _tasks.Count,
                ["members"] = _members.Count,
                ["activities"] = _activities.Count,
                ["jobs_completed"] = _jobs.Count,
                ["sent_digests"] = _sentDigests
            };
        }
    }
}
