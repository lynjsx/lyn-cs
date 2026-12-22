using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace Lyn.Compiled;

/// <summary>
/// Thread-safe in-memory store for BayaniCoop Member Portal.
/// </summary>
public static class CoopStore
{
    private const double DividendRate = 0.085;
    private static readonly object _sync = new();
    private static readonly List<Dictionary<string, object?>> _members = new();
    private static readonly List<Dictionary<string, object?>> _ledger = new();
    private static readonly List<Dictionary<string, object?>> _loans = new();
    private static readonly List<Dictionary<string, object?>> _requests = new();
    private static readonly List<Dictionary<string, object?>> _history = new();
    private static int _txSeq = 1000;
    private static int _loanSeq = 25;
    private static int _reqSeq = 105;
    private static string _activeMemberId = "elena";

    static CoopStore() => Reset();

    public static void Reset()
    {
        lock (_sync)
        {
            _members.Clear();
            _ledger.Clear();
            _loans.Clear();
            _requests.Clear();
            _history.Clear();
            _txSeq = 1000;
            _loanSeq = 25;
            _reqSeq = 105;
            _activeMemberId = "elena";

            AddMember("elena", "COOP-001", "Elena Cruz", "EC", "elena@bayanicoop.ph", "director", "Board Chair", true, 85000.0, 42500.0, "Full officer approvals, board governance, and member treasury.");
            AddMember("marco", "COOP-002", "Marco Villanueva", "MV", "marco@bayanicoop.ph", "officer", "Loan Officer", true, 48000.0, 28400.0, "Reviews member loan applications, co-maker eligibility, and releases.");
            AddMember("carla", "COOP-003", "Carla Mendoza", "CM", "carla@bayanicoop.ph", "member", "Regular Member", false, 24000.0, 16800.0, "Standard member account for savings deposits, loans, and dividends.");
            AddMember("david", "COOP-004", "David Bautista", "DB", "david@bayanicoop.ph", "treasurer", "Cooperative Treasurer", true, 62000.0, 35200.0, "Oversees cooperative liquidity, share capital ledgers, and approvals.");

            SeedLoan("LN-2026-014", "elena", "Salary Loan", 30000.0, 18500.0, 12, "david", "Home office solar upgrade", "active", "David Bautista");
            SeedLoan("LN-2026-019", "carla", "Emergency Loan", 15000.0, 11250.0, 6, "marco", "Medical clinic coverage", "active", "Elena Cruz");
            SeedLoan("LN-2026-024", "carla", "Appliance & Solar Loan", 25000.0, 25000.0, 12, "marco", "Hybrid inverter backup kit", "pending", "");
            SeedLoan("LN-2026-025", "marco", "Education Assistance", 40000.0, 40000.0, 18, "elena", "Postgraduate tuition fee", "pending", "");

            _requests.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = "APR-101", ["category"] = "Membership Signup", ["memberId"] = "prospect-1",
                ["applicantName"] = "Mateo Lim", ["detail"] = "IT Operations · Initial CBU Pledge " + Peso(5000.0),
                ["amount"] = 5000.0, ["amountFmt"] = Peso(5000.0), ["status"] = "pending", ["reviewedBy"] = "", ["remarks"] = ""
            });
            _requests.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = "APR-102", ["category"] = "CBU Subscription", ["memberId"] = "carla",
                ["applicantName"] = "Carla Mendoza", ["detail"] = "Additional Share Capital (CBU) subscription",
                ["amount"] = 5000.0, ["amountFmt"] = Peso(5000.0), ["status"] = "pending", ["reviewedBy"] = "", ["remarks"] = ""
            });

            SeedLedger("2026-05-12", "elena", "Regular Savings", "deposit", 6500.0, 42500.0, "Payroll savings allotment");
            SeedLedger("2026-05-05", "elena", "Share Capital (CBU)", "deposit", 5000.0, 85000.0, "Monthly CBU share build-up");
            SeedLedger("2026-04-28", "elena", "Loan Repayment", "loan", -2800.0, 18500.0, "LN-2026-014 monthly amortization");
            SeedLedger("2026-04-15", "elena", "Regular Savings", "withdrawal", -3000.0, 36000.0, "ATM cash transfer");

            SeedLedger("2026-05-11", "marco", "Regular Savings", "deposit", 4200.0, 28400.0, "Payroll savings allotment");
            SeedLedger("2026-05-01", "marco", "Share Capital (CBU)", "deposit", 3000.0, 48000.0, "Quarterly CBU contribution");

            SeedLedger("2026-05-10", "carla", "Regular Savings", "deposit", 2500.0, 16800.0, "Bi-weekly savings deposit");
            SeedLedger("2026-05-02", "carla", "Loan Repayment", "loan", -2650.0, 11250.0, "LN-2026-019 installment");
            SeedLedger("2026-04-20", "carla", "Share Capital (CBU)", "deposit", 2000.0, 24000.0, "Share capital top-up");

            SeedLedger("2026-05-12", "david", "Regular Savings", "deposit", 8000.0, 35200.0, "Treasury deposit transfer");
            SeedLedger("2026-05-03", "david", "Share Capital (CBU)", "deposit", 4000.0, 62000.0, "Monthly CBU contribution");

            _history.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = "HIS-1", ["itemRef"] = "LN-2026-019", ["title"] = "Emergency Loan (Carla Mendoza)",
                ["decision"] = "approved", ["reviewer"] = "Elena Cruz", ["remarks"] = "Co-maker verified and CBU ratio healthy."
            });
        }
    }

    private static void AddMember(string id, string code, string name, string initials, string email,
        string role, string roleTitle, bool isOfficer, double shareCapital, double savings, string bio)
    {
        _members.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = id, ["code"] = code, ["name"] = name, ["initials"] = initials, ["email"] = email,
            ["role"] = role, ["roleTitle"] = roleTitle, ["isOfficer"] = isOfficer,
            ["shareCapital"] = shareCapital, ["savings"] = savings, ["bio"] = bio
        });
    }

    private static void SeedLoan(string loanNo, string borrowerId, string loanType, double principal, double balance,
        int termMonths, string coMakerId, string purpose, string status, string reviewedBy)
    {
        double monthly = CalcMonthly(principal, termMonths);
        _loans.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = loanNo, ["borrowerId"] = borrowerId, ["borrowerName"] = MemberName(borrowerId),
            ["loanType"] = loanType, ["principal"] = principal, ["principalFmt"] = Peso(principal),
            ["balance"] = balance, ["balanceFmt"] = Peso(balance), ["termMonths"] = termMonths,
            ["monthlyFmt"] = Peso(monthly), ["coMakerId"] = coMakerId, ["coMakerName"] = MemberName(coMakerId),
            ["purpose"] = purpose, ["status"] = status, ["reviewedBy"] = reviewedBy, ["remarks"] = ""
        });
    }

    private static void SeedLedger(string date, string memberId, string account, string type, double amount, double balanceAfter, string note)
    {
        string refId = "TX-" + Interlocked.Increment(ref _txSeq);
        _ledger.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["id"] = refId, ["date"] = date, ["memberId"] = memberId, ["memberName"] = MemberName(memberId),
            ["account"] = account, ["type"] = type, ["amount"] = amount,
            ["amountFmt"] = (amount >= 0 ? "+" : "-") + Peso(Math.Abs(amount)),
            ["isCredit"] = amount >= 0, ["balanceAfterFmt"] = Peso(balanceAfter), ["note"] = note
        });
    }

    public static string Peso(double amount) =>
        string.Format(CultureInfo.InvariantCulture, "\u20B1{0:N2}", amount);

    private static double CalcMonthly(double principal, int months)
    {
        int m = Math.Max(1, months);
        return (principal + principal * 0.01 * m) / m;
    }

    private static Dictionary<string, object?> RawMember(string id) =>
        _members.FirstOrDefault(m => Equals(m["id"], id)) ?? _members[0];

    private static string MemberName(string id) =>
        _members.FirstOrDefault(m => Equals(m["id"], id))?["name"]?.ToString() ?? "Coop Member";

    private static Dictionary<string, object?> EnrichMember(Dictionary<string, object?> m)
    {
        var o = new Dictionary<string, object?>(m, StringComparer.Ordinal);
        string id = m["id"]?.ToString() ?? "";
        double cbu = Convert.ToDouble(m["shareCapital"]);
        double sav = Convert.ToDouble(m["savings"]);
        double loanBal = 0;
        int activeLoans = 0, pendingLoans = 0;
        foreach (var ln in _loans)
        {
            if (Equals(ln["borrowerId"], id))
            {
                if (Equals(ln["status"], "active")) { loanBal += Convert.ToDouble(ln["balance"]); activeLoans++; }
                else if (Equals(ln["status"], "pending")) pendingLoans++;
            }
        }
        double estDiv = cbu * DividendRate;
        double netEq = (cbu + sav) - loanBal;
        o["shareCapitalFmt"] = Peso(cbu);
        o["savingsFmt"] = Peso(sav);
        o["activeLoanBalance"] = loanBal;
        o["activeLoanBalanceFmt"] = Peso(loanBal);
        o["activeLoansCount"] = activeLoans;
        o["pendingLoansCount"] = pendingLoans;
        o["estimatedDividend"] = estDiv;
        o["estimatedDividendFmt"] = Peso(estDiv);
        o["netEquityFmt"] = Peso(netEq);
        o["dividendRateLabel"] = "8.5% est. p.a.";
        return o;
    }

    public static Dictionary<string, object?> CurrentMember() { lock (_sync) return EnrichMember(RawMember(_activeMemberId)); }
    public static List<Dictionary<string, object?>> Personas() { lock (_sync) return _members.Select(EnrichMember).ToList(); }
    public static List<Dictionary<string, object?>> CoMakerOptions() { lock (_sync) return _members.Where(m => !Equals(m["id"], _activeMemberId)).Select(EnrichMember).ToList(); }

    public static Dictionary<string, object?> SwitchPersona(string memberId)
    {
        lock (_sync)
        {
            var found = _members.FirstOrDefault(m => Equals(m["id"], memberId))
                ?? throw new Lyn.LynErrors.HttpError("Unknown demo persona: " + memberId, 404);
            _activeMemberId = memberId;
            return EnrichMember(found);
        }
    }

    public static List<Dictionary<string, object?>> MemberLedger() { lock (_sync) return _ledger.Where(tx => Equals(tx["memberId"], _activeMemberId)).Select(x => new Dictionary<string, object?>(x, StringComparer.Ordinal)).ToList(); }
    public static List<Dictionary<string, object?>> MemberLoans() { lock (_sync) return _loans.Where(ln => Equals(ln["borrowerId"], _activeMemberId)).Select(x => new Dictionary<string, object?>(x, StringComparer.Ordinal)).ToList(); }
    public static List<Dictionary<string, object?>> PendingLoans() { lock (_sync) return _loans.Where(ln => Equals(ln["status"], "pending")).Select(x => new Dictionary<string, object?>(x, StringComparer.Ordinal)).ToList(); }
    public static List<Dictionary<string, object?>> PendingRequests() { lock (_sync) return _requests.Where(r => Equals(r["status"], "pending")).Select(x => new Dictionary<string, object?>(x, StringComparer.Ordinal)).ToList(); }
    public static List<Dictionary<string, object?>> ReviewedHistory() { lock (_sync) return _history.Select(x => new Dictionary<string, object?>(x, StringComparer.Ordinal)).ToList(); }

    public static int PendingApprovalsCount()
    {
        lock (_sync)
            return _loans.Count(ln => Equals(ln["status"], "pending")) + _requests.Count(r => Equals(r["status"], "pending"));
    }

    public static Dictionary<string, object?> RecordSavingsTx(string account, string txType, double amount, string note)
    {
        lock (_sync)
        {
            if (double.IsNaN(amount) || double.IsInfinity(amount) || amount <= 0)
                throw new Lyn.LynErrors.HttpError("Amount must be greater than zero.", 422);
            if (amount > 500000.0)
                throw new Lyn.LynErrors.HttpError("Single transaction limit is " + Peso(500000.0) + ".", 422);

            var m = RawMember(_activeMemberId);
            string acct = account == "cbu" ? "Share Capital (CBU)" : "Regular Savings";
            bool isWithdrawal = txType == "withdrawal";
            if (isWithdrawal && account == "cbu")
                throw new Lyn.LynErrors.HttpError("Share Capital (CBU) cannot be withdrawn while membership is active. Choose Regular Savings.", 422);

            double newBal, signedAmt;
            if (account == "cbu")
            {
                double cur = Convert.ToDouble(m["shareCapital"]);
                newBal = cur + amount;
                m["shareCapital"] = newBal;
                signedAmt = amount;
            }
            else
            {
                double cur = Convert.ToDouble(m["savings"]);
                if (isWithdrawal)
                {
                    if (amount > cur) throw new Lyn.LynErrors.HttpError($"Insufficient Regular Savings balance ({Peso(cur)} available).", 422);
                    newBal = cur - amount;
                    signedAmt = -amount;
                }
                else
                {
                    newBal = cur + amount;
                    signedAmt = amount;
                }
                m["savings"] = newBal;
            }

            string refId = "TX-" + Interlocked.Increment(ref _txSeq);
            string cleanNote = string.IsNullOrWhiteSpace(note)
                ? (isWithdrawal ? "Member savings withdrawal" : $"Member {acct} deposit")
                : note.Trim();

            _ledger.Insert(0, new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = refId, ["date"] = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["memberId"] = _activeMemberId, ["memberName"] = m["name"], ["account"] = acct,
                ["type"] = isWithdrawal ? "withdrawal" : "deposit", ["amount"] = signedAmt,
                ["amountFmt"] = (signedAmt >= 0 ? "+" : "-") + Peso(Math.Abs(signedAmt)),
                ["isCredit"] = signedAmt >= 0, ["balanceAfterFmt"] = Peso(newBal), ["note"] = cleanNote
            });
            return EnrichMember(m);
        }
    }

    public static List<Dictionary<string, object?>> ApplyForLoan(string loanType, double principal, int termMonths, string coMakerId, string purpose)
    {
        lock (_sync)
        {
            if (double.IsNaN(principal) || principal < 1000.0 || principal > 250000.0)
                throw new Lyn.LynErrors.HttpError($"Loan principal must be between {Peso(1000.0)} and {Peso(250000.0)}.", 422);
            int term = termMonths is 6 or 12 or 18 or 24 ? termMonths : 12;
            string cm = (coMakerId ?? "").Trim();
            if (cm.Length == 0 || cm == _activeMemberId)
                throw new Lyn.LynErrors.HttpError("Please select a fellow cooperative member as your Co-Maker.", 422);
            string cleanPurpose = (purpose ?? "").Trim();
            if (cleanPurpose.Length < 4)
                throw new Lyn.LynErrors.HttpError("Please describe the loan purpose (at least 4 characters).", 422);

            string cleanType = string.IsNullOrWhiteSpace(loanType) ? "Salary Loan" : loanType.Trim();
            string loanNo = "LN-2026-0" + Interlocked.Increment(ref _loanSeq);
            double monthly = CalcMonthly(principal, term);
            _loans.Insert(0, new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = loanNo, ["borrowerId"] = _activeMemberId, ["borrowerName"] = MemberName(_activeMemberId),
                ["loanType"] = cleanType, ["principal"] = principal, ["principalFmt"] = Peso(principal),
                ["balance"] = principal, ["balanceFmt"] = Peso(principal), ["termMonths"] = term,
                ["monthlyFmt"] = Peso(monthly), ["coMakerId"] = cm, ["coMakerName"] = MemberName(cm),
                ["purpose"] = cleanPurpose, ["status"] = "pending", ["reviewedBy"] = "", ["remarks"] = ""
            });
            return MemberLoans();
        }
    }

    public static List<Dictionary<string, object?>> ReviewLoan(string loanId, string decision, string remarks)
    {
        lock (_sync)
        {
            var actor = RawMember(_activeMemberId);
            if (actor["isOfficer"] is not true)
                throw new Lyn.LynErrors.HttpError("Only cooperative officers (Elena, Marco, or David) can approve or decline loans.", 403);
            string cleanDec = decision == "approved" ? "approved" : "declined";
            string cleanRemarks = string.IsNullOrWhiteSpace(remarks)
                ? (cleanDec == "approved" ? "Verified CBU and co-maker backing." : "Declined after credit committee review.")
                : remarks.Trim();

            var ln = _loans.FirstOrDefault(l => Equals(l["id"], loanId))
                ?? throw new Lyn.LynErrors.HttpError("Loan application not found: " + loanId, 404);
            ln["status"] = cleanDec == "approved" ? "active" : "declined";
            ln["reviewedBy"] = actor["name"];
            ln["remarks"] = cleanRemarks;

            if (cleanDec == "approved")
            {
                string bId = ln["borrowerId"]?.ToString() ?? "";
                double amt = Convert.ToDouble(ln["principal"]);
                var borrower = RawMember(bId);
                double newSav = Convert.ToDouble(borrower["savings"]) + amt;
                borrower["savings"] = newSav;
                _ledger.Insert(0, new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = "TX-" + Interlocked.Increment(ref _txSeq),
                    ["date"] = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["memberId"] = bId, ["memberName"] = borrower["name"], ["account"] = "Loan Disbursement",
                    ["type"] = "deposit", ["amount"] = amt, ["amountFmt"] = "+" + Peso(amt),
                    ["isCredit"] = true, ["balanceAfterFmt"] = Peso(newSav),
                    ["note"] = $"{ln["id"]} ({ln["loanType"]}) credited to savings"
                });
            }
            _history.Insert(0, new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = "HIS-" + Interlocked.Increment(ref _reqSeq),
                ["itemRef"] = ln["id"],
                ["title"] = $"{ln["loanType"]} ({ln["borrowerName"]} · {ln["principalFmt"]})",
                ["decision"] = cleanDec, ["reviewer"] = actor["name"], ["remarks"] = cleanRemarks
            });
            return PendingLoans();
        }
    }

    public static List<Dictionary<string, object?>> ReviewRequest(string reqId, string decision, string remarks)
    {
        lock (_sync)
        {
            var actor = RawMember(_activeMemberId);
            if (actor["isOfficer"] is not true)
                throw new Lyn.LynErrors.HttpError("Only cooperative officers (Elena, Marco, or David) can review member requests.", 403);
            string cleanDec = decision == "approved" ? "approved" : "declined";
            string cleanRemarks = string.IsNullOrWhiteSpace(remarks)
                ? (cleanDec == "approved" ? "Approved by officer queue." : "Declined pending further documents.")
                : remarks.Trim();

            var req = _requests.FirstOrDefault(r => Equals(r["id"], reqId))
                ?? throw new Lyn.LynErrors.HttpError("Request not found: " + reqId, 404);
            req["status"] = cleanDec;
            req["reviewedBy"] = actor["name"];
            req["remarks"] = cleanRemarks;

            if (cleanDec == "approved" && Equals(req["category"], "CBU Subscription"))
            {
                string mId = req["memberId"]?.ToString() ?? "";
                double amt = Convert.ToDouble(req["amount"]);
                var target = RawMember(mId);
                double nextCbu = Convert.ToDouble(target["shareCapital"]) + amt;
                target["shareCapital"] = nextCbu;
                _ledger.Insert(0, new Dictionary<string, object?>(StringComparer.Ordinal)
                {
                    ["id"] = "TX-" + Interlocked.Increment(ref _txSeq),
                    ["date"] = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["memberId"] = mId, ["memberName"] = target["name"], ["account"] = "Share Capital (CBU)",
                    ["type"] = "deposit", ["amount"] = amt, ["amountFmt"] = "+" + Peso(amt),
                    ["isCredit"] = true, ["balanceAfterFmt"] = Peso(nextCbu),
                    ["note"] = $"{req["id"]} CBU subscription approved"
                });
            }
            _history.Insert(0, new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["id"] = "HIS-" + Interlocked.Increment(ref _reqSeq),
                ["itemRef"] = req["id"],
                ["title"] = $"{req["category"]} ({req["applicantName"]})",
                ["decision"] = cleanDec, ["reviewer"] = actor["name"], ["remarks"] = cleanRemarks
            });
            return PendingRequests();
        }
    }

    public static Dictionary<string, object?> ApiDashboard()
    {
        lock (_sync)
            return new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["member"] = CurrentMember(),
                ["pendingApprovals"] = PendingApprovalsCount(),
                ["loans"] = MemberLoans(),
                ["recentLedger"] = MemberLedger()
            };
    }
}
