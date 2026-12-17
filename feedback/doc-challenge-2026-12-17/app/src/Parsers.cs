using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace App;

public static class Csv {
    // RFC 4180-ish: quoted fields, "" escapes, embedded CR/LF inside quotes.
    public static List<List<string>> Parse(string text) {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false, fieldStarted = false;
        int i = 0;
        while (i < text.Length) {
            char c = text[i];
            if (inQuotes) {
                if (c == '"') {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i += 2; continue; }
                    inQuotes = false; i++; continue;
                }
                field.Append(c); i++; continue;
            }
            if (c == '"') {
                if (field.Length > 0) throw new FormatException($"Unexpected quote at offset {i}");
                inQuotes = true; fieldStarted = true; i++; continue;
            }
            if (c == ',') { row.Add(field.ToString()); field.Clear(); fieldStarted = false; i++; continue; }
            if (c == '\r' || c == '\n') {
                row.Add(field.ToString()); field.Clear(); fieldStarted = false;
                rows.Add(row); row = new List<string>();
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                i++; continue;
            }
            field.Append(c); fieldStarted = true; i++;
        }
        if (inQuotes) throw new FormatException("Unterminated quoted field");
        if (fieldStarted || field.Length > 0 || row.Count > 0) { row.Add(field.ToString()); rows.Add(row); }
        return rows;
    }
}

// Recursive-descent expression evaluator: + - * / % ^ (right assoc), unary -, parens, functions min/max/abs.
public sealed class Expr {
    readonly string s; int p;
    Expr(string s) { this.s = s; }
    public static double Eval(string src) {
        var e = new Expr(src);
        double v = e.ParseAdd();
        e.Ws();
        if (e.p != e.s.Length) throw new FormatException($"Unexpected '{e.s[e.p]}' at {e.p}");
        return v;
    }
    void Ws() { while (p < s.Length && char.IsWhiteSpace(s[p])) p++; }
    bool Eat(char c) { Ws(); if (p < s.Length && s[p] == c) { p++; return true; } return false; }
    double ParseAdd() {
        double v = ParseMul();
        while (true) {
            if (Eat('+')) v += ParseMul();
            else if (Eat('-')) v -= ParseMul();
            else return v;
        }
    }
    double ParseMul() {
        double v = ParseUnary();
        while (true) {
            if (Eat('*')) v *= ParseUnary();
            else if (Eat('/')) { double d = ParseUnary(); if (d == 0) throw new DivideByZeroException("division by zero"); v /= d; }
            else if (Eat('%')) v %= ParseUnary();
            else return v;
        }
    }
    double ParseUnary() {
        if (Eat('-')) return -ParseUnary();
        if (Eat('+')) return ParseUnary();
        return ParsePow();
    }
    double ParsePow() {
        double b = ParseAtom();
        if (Eat('^')) return Math.Pow(b, ParseUnary());
        return b;
    }
    double ParseAtom() {
        Ws();
        if (Eat('(')) { double v = ParseAdd(); if (!Eat(')')) throw new FormatException($"Expected ')' at {p}"); return v; }
        int st = p;
        if (p < s.Length && char.IsLetter(s[p])) {
            while (p < s.Length && char.IsLetter(s[p])) p++;
            string name = s[st..p];
            if (!Eat('(')) throw new FormatException($"Expected '(' after {name}");
            var args = new List<double> { ParseAdd() };
            while (Eat(',')) args.Add(ParseAdd());
            if (!Eat(')')) throw new FormatException($"Expected ')' at {p}");
            return name switch {
                "min" => args.Min(), "max" => args.Max(), "abs" => Math.Abs(args[0]),
                _ => throw new FormatException($"Unknown function {name}")
            };
        }
        while (p < s.Length && (char.IsDigit(s[p]) || s[p] == '.')) p++;
        if (st == p) throw new FormatException(p < s.Length ? $"Unexpected '{s[p]}' at {p}" : "Unexpected end of input");
        return double.Parse(s[st..p], CultureInfo.InvariantCulture);
    }
}

// Markdown-lite: #..###### headings, - lists, **bold**, *em*, `code`, nested emphasis. Returns HTML (escaped).
public static class Md {
    public static string Esc(string t) => t.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;").Replace("'", "&#39;");
    public static string Render(string src) {
        var sb = new StringBuilder();
        bool inList = false;
        foreach (var raw in src.Replace("\r\n", "\n").Split('\n')) {
            var line = raw.TrimEnd();
            if (line.StartsWith("- ")) {
                if (!inList) { sb.Append("<ul>"); inList = true; }
                sb.Append("<li>").Append(Inline(line[2..])).Append("</li>");
                continue;
            }
            if (inList) { sb.Append("</ul>"); inList = false; }
            if (line.Length == 0) continue;
            int h = 0; while (h < line.Length && h < 6 && line[h] == '#') h++;
            if (h > 0 && h < line.Length && line[h] == ' ') sb.Append($"<h{h}>").Append(Inline(line[(h + 1)..])).Append($"</h{h}>");
            else sb.Append("<p>").Append(Inline(line)).Append("</p>");
        }
        if (inList) sb.Append("</ul>");
        return sb.ToString();
    }
    public static string Inline(string t) {
        var sb = new StringBuilder();
        int i = 0;
        while (i < t.Length) {
            if (t[i] == '`') { int e = t.IndexOf('`', i + 1); if (e > i) { sb.Append("<code>").Append(Esc(t[(i + 1)..e])).Append("</code>"); i = e + 1; continue; } }
            if (i + 1 < t.Length && t[i] == '*' && t[i + 1] == '*') { int e = t.IndexOf("**", i + 2, StringComparison.Ordinal); if (e > i) { sb.Append("<strong>").Append(Inline(t[(i + 2)..e])).Append("</strong>"); i = e + 2; continue; } }
            if (t[i] == '*') { int e = t.IndexOf('*', i + 1); if (e > i) { sb.Append("<em>").Append(Inline(t[(i + 1)..e])).Append("</em>"); i = e + 1; continue; } }
            sb.Append(Esc(t[i].ToString())); i++;
        }
        return sb.ToString();
    }
}

public static class Data {
    static List<Dictionary<string, object?>>? _rows;
    static readonly string[] Cities = { "Manila", "Cebu", "Davao", "Zürich", "København", "東京", "القاهرة", "São Paulo" };
    public static List<Dictionary<string, object?>> Rows() {
        if (_rows != null) return _rows;
        var r = new List<Dictionary<string, object?>>(10000);
        var rng = new Random(42);
        for (int i = 1; i <= 10000; i++) {
            r.Add(new Dictionary<string, object?> {
                ["id"] = i,
                ["name"] = $"User {i:D5}",
                ["city"] = Cities[i % Cities.Length],
                ["score"] = Math.Round(rng.NextDouble() * 1000 - 500, 2),
                ["active"] = i % 3 != 0,
            });
        }
        return _rows = r;
    }

    public static Dictionary<string, object?> Tree(int depth, int fan) {
        // spine of `depth` nodes, each spine node also has `fan` leaves => depth*(fan+1) nodes
        Dictionary<string, object?>? child = null;
        for (int d = depth; d >= 1; d--) {
            var kids = new List<object?>();
            for (int k = 0; k < fan; k++) kids.Add(new Dictionary<string, object?> { ["label"] = $"leaf {d}.{k}", ["children"] = new List<object?>() });
            if (child != null) kids.Add(child);
            child = new Dictionary<string, object?> { ["label"] = $"node {d}", ["children"] = kids };
        }
        return child!;
    }
}
