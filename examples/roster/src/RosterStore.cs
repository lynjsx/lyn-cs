using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace Lyn.Compiled;

/// <summary>
/// Thread-safe in-memory store for ShiftGrid Hospital Roster.
/// </summary>
public static class RosterStore
{
    private static readonly object _sync = new();
    private static readonly List<Dictionary<string, object?>> _departments = new();
    private static readonly List<Dictionary<string, object?>> _staff = new();
    private static readonly List<Dictionary<string, object?>> _shifts = new();
    private static readonly List<Dictionary<string, object?>> _swaps = new();
    private static readonly List<Dictionary<string, object?>> _timeOff = new();
    private static int _shiftSeq = 100;
    private static int _swapSeq = 200;
    private static int _offSeq = 300;
    private static string _activePersonaId = "e1";

    static RosterStore() => Reset();

    public static void Reset()
    {
        lock (_sync)
        {
            _departments.Clear();
            _staff.Clear();
            _shifts.Clear();
            _swaps.Clear();
            _timeOff.Clear();
            _shiftSeq = 100;
            _swapSeq = 200;
            _offSeq = 300;
            _activePersonaId = "e1";

            _departments.Add(D("code", "ER", "name", "Emergency Room", "color", "#dc2626", "minDaily", 2));
            _departments.Add(D("code", "ICU", "name", "Intensive Care", "color", "#4f46e5", "minDaily", 2));
            _departments.Add(D("code", "PEDS", "name", "Pediatrics", "color", "#059669", "minDaily", 1));
            _departments.Add(D("code", "SURG", "name", "Surgery & OR", "color", "#d97706", "minDaily", 1));

            AddStaff("e1", "Dr. Elena Reyes", "ER", "manager", "ER Operations Chief", 92, 40, "Trauma,ACLS,Triage");
            AddStaff("e2", "Maya Santos, RN", "ER", "staff", "Senior ER Nurse", 54, 40, "ACLS,PALS,Triage");
            AddStaff("e3", "Dr. Marcus Vance", "ICU", "lead", "ICU Charge Physician", 96, 40, "Ventilator,ECMO,ACLS");
            AddStaff("e4", "Priya Nair, RN", "ICU", "staff", "Critical Care Nurse", 56, 40, "ICU,CRRT,ACLS");
            AddStaff("e5", "Dr. Hannah Cho", "PEDS", "lead", "Pediatrics Attending", 88, 40, "PALS,NICU,Pediatrics");
            AddStaff("e6", "Liam O'Connor, RN", "PEDS", "staff", "Pediatric Ward RN", 49, 40, "PALS,IV-Therapy,Family-Care");
            AddStaff("e7", "Dr. David Okafor", "SURG", "lead", "Lead Surgical Specialist", 104, 40, "OR-Lead,Trauma,ATLS");
            AddStaff("e8", "Sofia Alvarez, RN", "SURG", "staff", "Scrub & Recovery RN", 52, 40, "OR-Scrub,PACU,BLS");

            SeedShift("e1", "ER", "mon", "07:00-15:00", 8, "day", "Trauma lead");
            SeedShift("e1", "ER", "tue", "07:00-15:00", 8, "day", "ED rounds");
            SeedShift("e1", "ER", "thu", "07:00-15:00", 8, "day", "Triage oversight");
            SeedShift("e1", "ER", "fri", "07:00-15:00", 8, "day", "Handover review");

            SeedShift("e2", "ER", "mon", "07:00-19:00", 12, "long", "Bay 1-4 triage");
            SeedShift("e2", "ER", "tue", "07:00-19:00", 12, "long", "Trauma bay");
            SeedShift("e2", "ER", "thu", "07:00-19:00", 12, "long", "Rapid assessment");
            SeedShift("e2", "ER", "sat", "15:00-23:00", 8, "evening", "Weekend coverage");

            SeedShift("e3", "ICU", "mon", "07:00-15:00", 8, "day", "Ventilator rounds");
            SeedShift("e3", "ICU", "wed", "07:00-19:00", 12, "long", "ECMO unit lead");
            SeedShift("e3", "ICU", "fri", "07:00-19:00", 12, "long", "Critical consults");

            SeedShift("e4", "ICU", "tue", "23:00-07:00", 8, "night", "Night telemetry");
            SeedShift("e4", "ICU", "wed", "23:00-07:00", 8, "night", "CRRT monitoring");
            SeedShift("e4", "ICU", "fri", "15:00-23:00", 8, "evening", "Step-down care");
            SeedShift("e4", "ICU", "sun", "07:00-19:00", 12, "long", "Sunday ICU cover");

            SeedShift("e5", "PEDS", "mon", "07:00-15:00", 8, "day", "PICU rounds");
            SeedShift("e5", "PEDS", "wed", "07:00-15:00", 8, "day", "Clinic consults");
            SeedShift("e5", "PEDS", "thu", "07:00-15:00", 8, "day", "NICU handover");

            SeedShift("e6", "PEDS", "tue", "07:00-15:00", 8, "day", "Ward B");
            SeedShift("e6", "PEDS", "thu", "15:00-23:00", 8, "evening", "Evening admissions");
            SeedShift("e6", "PEDS", "sat", "07:00-15:00", 8, "day", "Weekend ward");

            SeedShift("e7", "SURG", "mon", "07:00-19:00", 12, "long", "OR Suite 1");
            SeedShift("e7", "SURG", "wed", "07:00-19:00", 12, "long", "OR Suite 2");
            SeedShift("e7", "SURG", "fri", "07:00-15:00", 8, "day", "Post-op consult");

            SeedShift("e8", "SURG", "tue", "07:00-15:00", 8, "day", "OR Scrub 1");
            SeedShift("e8", "SURG", "thu", "07:00-15:00", 8, "day", "PACU recovery");
            SeedShift("e8", "SURG", "sun", "07:00-15:00", 8, "day", "On-call trauma OR");

            SeedShift("", "ER", "wed", "15:00-23:00", 8, "evening", "Open ER surge shift");
            SeedShift("", "ICU", "thu", "23:00-07:00", 8, "night", "Open ICU night coverage");
            SeedShift("", "PEDS", "fri", "07:00-15:00", 8, "day", "Open Pediatrics ward");
            SeedShift("", "SURG", "sat", "07:00-19:00", 12, "long", "Open Weekend OR suite");

            _swaps.Add(D("id", "sw1", "shiftId", "sh108", "requesterId", "e2", "requesterName", "Maya Santos, RN",
                "targetId", "e1", "targetName", "Dr. Elena Reyes", "deptCode", "ER", "deptColor", "#dc2626",
                "dayLabel", "Sat 15:00-23:00 (8h)", "reason", "Approaching 44h weekly overtime cap; requesting weekend relief.",
                "status", "pending", "reviewedBy", ""));
            _swaps.Add(D("id", "sw2", "shiftId", "sh115", "requesterId", "e4", "requesterName", "Priya Nair, RN",
                "targetId", "e3", "targetName", "Dr. Marcus Vance", "deptCode", "ICU", "deptColor", "#4f46e5",
                "dayLabel", "Sun 07:00-19:00 (12h)", "reason", "Attending ACLS recertification workshop Sunday morning.",
                "status", "pending", "reviewedBy", ""));
            _swaps.Add(D("id", "sw3", "shiftId", "sh120", "requesterId", "e6", "requesterName", "Liam O'Connor, RN",
                "targetId", "e5", "targetName", "Dr. Hannah Cho", "deptCode", "PEDS", "deptColor", "#059669",
                "dayLabel", "Thu 15:00-23:00 (8h)", "reason", "Childcare schedule overlap on Thursday evening.",
                "status", "approved", "reviewedBy", "Dr. Elena Reyes"));

            _timeOff.Add(D("id", "to1", "employeeId", "e8", "employeeName", "Sofia Alvarez, RN", "deptCode", "SURG",
                "deptColor", "#d97706", "type", "PTO", "dates", "Next Mon - Tue (2 days)",
                "reason", "Family travel out of town.", "status", "pending", "reviewedBy", ""));
            _timeOff.Add(D("id", "to2", "employeeId", "e6", "employeeName", "Liam O'Connor, RN", "deptCode", "PEDS",
                "deptColor", "#059669", "type", "CME", "dates", "Next Thu (1 day)",
                "reason", "Pediatric emergency nursing symposium.", "status", "pending", "reviewedBy", ""));
            _timeOff.Add(D("id", "to3", "employeeId", "e4", "employeeName", "Priya Nair, RN", "deptCode", "ICU",
                "deptColor", "#4f46e5", "type", "Sick", "dates", "Last Fri (1 day)",
                "reason", "Dental procedure recovery.", "status", "approved", "reviewedBy", "Dr. Marcus Vance"));
        }
    }

    private static Dictionary<string, object?> D(params object?[] kv)
    {
        var m = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (int i = 0; i + 1 < kv.Length; i += 2) m[kv[i]?.ToString() ?? ""] = kv[i + 1];
        return m;
    }

    private static void AddStaff(string id, string name, string deptCode, string role, string title, int hourlyRate, int maxHours, string skills)
    {
        _staff.Add(D("id", id, "name", name, "initials", ComputeInitials(name), "deptCode", deptCode,
            "deptName", DeptName(deptCode), "deptColor", DeptColor(deptCode), "role", role,
            "title", title, "hourlyRate", hourlyRate, "maxHours", maxHours, "skills", skills));
    }

    private static void SeedShift(string empId, string deptCode, string dayKey, string timeRange, int hours, string shiftType, string notes)
    {
        string id = "sh" + Interlocked.Increment(ref _shiftSeq);
        _shifts.Add(D("id", id, "employeeId", empId, "employeeName", string.IsNullOrEmpty(empId) ? "Open Shift" : StaffName(empId),
            "deptCode", deptCode, "deptColor", DeptColor(deptCode), "dayKey", dayKey, "dayLabel", DayLabel(dayKey),
            "timeRange", timeRange, "hours", hours, "shiftType", shiftType, "notes", notes));
    }

    private static string ComputeInitials(string name)
    {
        string cleaned = name.Replace("Dr. ", "").Replace(", RN", "").Trim();
        var parts = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2) return $"{char.ToUpperInvariant(parts[0][0])}{char.ToUpperInvariant(parts[1][0])}";
        return cleaned.Length >= 2 ? cleaned[..2].ToUpperInvariant() : cleaned.ToUpperInvariant();
    }

    private static string DeptColor(string code) => _departments.FirstOrDefault(d => Equals(d["code"], code))?["color"]?.ToString() ?? "#4f46e5";
    private static string DeptName(string code) => _departments.FirstOrDefault(d => Equals(d["code"], code))?["name"]?.ToString() ?? code;
    private static string StaffName(string id) => _staff.FirstOrDefault(s => Equals(s["id"], id))?["name"]?.ToString() ?? "Unassigned";

    private static string DayLabel(string key) => key switch
    {
        "mon" => "Mon", "tue" => "Tue", "wed" => "Wed", "thu" => "Thu", "fri" => "Fri", "sat" => "Sat", _ => "Sun"
    };

    private static DateTime MondayOf(DateTime d)
    {
        int diff = (7 + (d.DayOfWeek - DayOfWeek.Monday)) % 7;
        return d.Date.AddDays(-diff);
    }

    public static string WeekLabel()
    {
        var mon = MondayOf(DateTime.Today);
        var sun = mon.AddDays(6);
        return $"{mon.ToString("MMM d", CultureInfo.InvariantCulture)} - {sun.ToString("MMM d", CultureInfo.InvariantCulture)}, {mon.Year}";
    }

    public static List<Dictionary<string, object?>> Days()
    {
        var today = DateTime.Today;
        var mon = MondayOf(today);
        string[] keys = { "mon", "tue", "wed", "thu", "fri", "sat", "sun" };
        string[] dows = { "Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun" };
        var outList = new List<Dictionary<string, object?>>(7);
        for (int i = 0; i < 7; i++)
        {
            var d = mon.AddDays(i);
            outList.Add(D("key", keys[i], "dow", dows[i], "dateLabel", d.ToString("MMM d", CultureInfo.InvariantCulture),
                "isToday", d == today, "isWeekend", i >= 5));
        }
        return outList;
    }

    public static List<Dictionary<string, object?>> Departments() { lock (_sync) return _departments.Select(d => new Dictionary<string, object?>(d, StringComparer.Ordinal)).ToList(); }
    public static List<Dictionary<string, object?>> Shifts() { lock (_sync) return _shifts.Select(s => new Dictionary<string, object?>(s, StringComparer.Ordinal)).ToList(); }
    public static List<Dictionary<string, object?>> Swaps() { lock (_sync) return _swaps.Select(s => new Dictionary<string, object?>(s, StringComparer.Ordinal)).ToList(); }
    public static List<Dictionary<string, object?>> TimeOff() { lock (_sync) return _timeOff.Select(t => new Dictionary<string, object?>(t, StringComparer.Ordinal)).ToList(); }

    public static List<Dictionary<string, object?>> Employees()
    {
        lock (_sync)
        {
            var outList = new List<Dictionary<string, object?>>(_staff.Count);
            foreach (var st in _staff)
            {
                var copy = new Dictionary<string, object?>(st, StringComparer.Ordinal);
                string id = st["id"]?.ToString() ?? "";
                int hrs = _shifts.Where(sh => Equals(sh["employeeId"], id)).Sum(sh => Convert.ToInt32(sh["hours"]));
                int cnt = _shifts.Count(sh => Equals(sh["employeeId"], id));
                int maxH = Convert.ToInt32(st["maxHours"]);
                copy["weekHours"] = hrs;
                copy["shiftCount"] = cnt;
                copy["overtimeHours"] = Math.Max(0, hrs - maxH);
                copy["isOvertime"] = hrs > 40;
                copy["utilPct"] = maxH > 0 ? Math.Min(150, (int)Math.Round((hrs * 100.0) / maxH)) : 0;
                outList.Add(copy);
            }
            return outList;
        }
    }

    public static int PendingRequestsCount() { lock (_sync) return _swaps.Count(s => Equals(s["status"], "pending")) + _timeOff.Count(t => Equals(t["status"], "pending")); }

    public static Dictionary<string, object?> ActivePersona()
    {
        lock (_sync)
        {
            var st = _staff.FirstOrDefault(s => Equals(s["id"], _activePersonaId)) ?? _staff[0];
            var copy = new Dictionary<string, object?>(st, StringComparer.Ordinal);
            string role = st["role"]?.ToString() ?? "";
            copy["canManage"] = role is "manager" or "lead";
            return copy;
        }
    }

    public static List<Dictionary<string, object?>> SwitcherPersonas()
    {
        lock (_sync)
        {
            var outList = new List<Dictionary<string, object?>>();
            foreach (string id in new[] { "e1", "e3", "e2", "e4" })
            {
                var st = _staff.FirstOrDefault(s => Equals(s["id"], id));
                if (st is null) continue;
                var copy = new Dictionary<string, object?>(st, StringComparer.Ordinal);
                string role = st["role"]?.ToString() ?? "";
                copy["canManage"] = role is "manager" or "lead";
                outList.Add(copy);
            }
            return outList;
        }
    }

    public static Dictionary<string, object?> SwitchPersona(string empId)
    {
        lock (_sync)
        {
            if (!_staff.Any(s => Equals(s["id"], empId))) throw new Lyn.LynErrors.HttpError("Unknown staff persona: " + empId, 404);
            _activePersonaId = empId;
            return ActivePersona();
        }
    }

    public static List<Dictionary<string, object?>> ClaimOpenShift(string shiftId)
    {
        lock (_sync)
        {
            var actor = ActivePersona();
            var sh = _shifts.FirstOrDefault(s => Equals(s["id"], shiftId))
                ?? throw new Lyn.LynErrors.HttpError("Shift not found: " + shiftId, 404);
            if (!string.IsNullOrEmpty(sh["employeeId"]?.ToString()))
                throw new Lyn.LynErrors.HttpError("Shift is already assigned.", 409);
            sh["employeeId"] = actor["id"];
            sh["employeeName"] = actor["name"];
            return Shifts();
        }
    }

    public static List<Dictionary<string, object?>> AddShift(string employeeId, string deptCode, string dayKey, string preset, string notes)
    {
        lock (_sync)
        {
            if (ActivePersona()["canManage"] is not true)
                throw new Lyn.LynErrors.HttpError("Only Managers or Charge Leads can schedule new shifts.", 403);
            string dept = string.IsNullOrWhiteSpace(deptCode) ? "ER" : deptCode.Trim().ToUpperInvariant();
            string day = string.IsNullOrWhiteSpace(dayKey) ? "mon" : dayKey.Trim().ToLowerInvariant();
            string emp = string.IsNullOrWhiteSpace(employeeId) || employeeId == "OPEN" ? "" : employeeId.Trim();
            (string range, int hrs, string kind) = preset switch
            {
                "evening" => ("15:00-23:00", 8, "evening"),
                "night" => ("23:00-07:00", 8, "night"),
                "long" => ("07:00-19:00", 12, "long"),
                _ => ("07:00-15:00", 8, "day")
            };
            SeedShift(emp, dept, day, range, hrs, kind, (notes ?? "").Trim());
            return Shifts();
        }
    }

    public static List<Dictionary<string, object?>> UnassignShift(string shiftId)
    {
        lock (_sync)
        {
            if (ActivePersona()["canManage"] is not true)
                throw new Lyn.LynErrors.HttpError("Only Managers or Charge Leads can unassign shifts.", 403);
            var sh = _shifts.FirstOrDefault(s => Equals(s["id"], shiftId))
                ?? throw new Lyn.LynErrors.HttpError("Shift not found: " + shiftId, 404);
            sh["employeeId"] = "";
            sh["employeeName"] = "Open Shift";
            return Shifts();
        }
    }

    public static List<Dictionary<string, object?>> DeleteShift(string shiftId)
    {
        lock (_sync)
        {
            if (ActivePersona()["canManage"] is not true)
                throw new Lyn.LynErrors.HttpError("Only Managers or Charge Leads can delete shifts.", 403);
            int removed = _shifts.RemoveAll(s => Equals(s["id"], shiftId));
            if (removed == 0) throw new Lyn.LynErrors.HttpError("Shift not found: " + shiftId, 404);
            return Shifts();
        }
    }

    public static List<Dictionary<string, object?>> ReviewSwap(string swapId, string decision)
    {
        lock (_sync)
        {
            var actor = ActivePersona();
            if (actor["canManage"] is not true)
                throw new Lyn.LynErrors.HttpError("Only Managers or Charge Leads can review swap requests.", 403);
            string dec = decision == "approved" ? "approved" : "rejected";
            var sw = _swaps.FirstOrDefault(s => Equals(s["id"], swapId))
                ?? throw new Lyn.LynErrors.HttpError("Swap request not found: " + swapId, 404);
            sw["status"] = dec;
            sw["reviewedBy"] = actor["name"];
            if (dec == "approved")
            {
                string shId = sw["shiftId"]?.ToString() ?? "";
                string targetId = sw["targetId"]?.ToString() ?? "";
                var sh = _shifts.FirstOrDefault(s => Equals(s["id"], shId));
                if (sh is not null)
                {
                    sh["employeeId"] = targetId;
                    sh["employeeName"] = string.IsNullOrEmpty(targetId) ? "Open Shift" : StaffName(targetId);
                }
            }
            return Swaps();
        }
    }

    public static List<Dictionary<string, object?>> ReviewTimeOff(string reqId, string decision)
    {
        lock (_sync)
        {
            var actor = ActivePersona();
            if (actor["canManage"] is not true)
                throw new Lyn.LynErrors.HttpError("Only Managers or Charge Leads can review time-off requests.", 403);
            string dec = decision == "approved" ? "approved" : "rejected";
            var to = _timeOff.FirstOrDefault(t => Equals(t["id"], reqId))
                ?? throw new Lyn.LynErrors.HttpError("Time-off request not found: " + reqId, 404);
            to["status"] = dec;
            to["reviewedBy"] = actor["name"];
            return TimeOff();
        }
    }

    public static List<Dictionary<string, object?>> CreateSwap(string shiftId, string targetId, string reason)
    {
        lock (_sync)
        {
            var actor = ActivePersona();
            string cleanReason = (reason ?? "").Trim();
            if (cleanReason.Length < 3) throw new Lyn.LynErrors.HttpError("Please enter a short reason (at least 3 characters).", 422);
            var chosen = _shifts.FirstOrDefault(s => Equals(s["id"], shiftId))
                ?? throw new Lyn.LynErrors.HttpError("Please select an assigned shift to swap.", 422);
            string cleanTarget = string.IsNullOrWhiteSpace(targetId) || targetId == "OPEN" ? "" : targetId.Trim();
            string id = "sw" + Interlocked.Increment(ref _swapSeq);
            _swaps.Insert(0, D("id", id, "shiftId", chosen["id"], "requesterId", actor["id"], "requesterName", actor["name"],
                "targetId", cleanTarget, "targetName", string.IsNullOrEmpty(cleanTarget) ? "Open Pool" : StaffName(cleanTarget),
                "deptCode", chosen["deptCode"], "deptColor", chosen["deptColor"],
                "dayLabel", $"{chosen["dayLabel"]} {chosen["timeRange"]} ({chosen["hours"]}h)",
                "reason", cleanReason, "status", "pending", "reviewedBy", ""));
            return Swaps();
        }
    }

    public static List<Dictionary<string, object?>> CreateTimeOff(string dates, string type, string reason)
    {
        lock (_sync)
        {
            var actor = ActivePersona();
            string cleanDates = (dates ?? "").Trim();
            string cleanReason = (reason ?? "").Trim();
            if (cleanDates.Length < 3) throw new Lyn.LynErrors.HttpError("Please enter requested dates.", 422);
            if (cleanReason.Length < 3) throw new Lyn.LynErrors.HttpError("Please enter a short reason for your leave.", 422);
            string id = "to" + Interlocked.Increment(ref _offSeq);
            _timeOff.Insert(0, D("id", id, "employeeId", actor["id"], "employeeName", actor["name"],
                "deptCode", actor["deptCode"], "deptColor", actor["deptColor"],
                "type", string.IsNullOrWhiteSpace(type) ? "PTO" : type.Trim(),
                "dates", cleanDates, "reason", cleanReason, "status", "pending", "reviewedBy", ""));
            return TimeOff();
        }
    }

    public static Dictionary<string, object?> ApiSummary()
    {
        lock (_sync)
        {
            int open = _shifts.Count(s => string.IsNullOrEmpty(s["employeeId"]?.ToString()));
            int assigned = _shifts.Count - open;
            int totalHours = _shifts.Sum(s => Convert.ToInt32(s["hours"]));
            int otCount = Employees().Count(e => e["isOvertime"] is true);
            return D("weekLabel", WeekLabel(), "assignedShifts", assigned, "openShifts", open,
                "totalHours", totalHours, "overtimeStaff", otCount,
                "pendingRequests", PendingRequestsCount(), "persona", ActivePersona());
        }
    }
}
