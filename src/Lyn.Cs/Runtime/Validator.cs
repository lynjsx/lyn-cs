using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Lyn.Runtime;

/// <summary>
/// Declarative input validator (`validate(data, rules)`) throwing HTTP 422 ValidationError with field errors.
/// </summary>
public static class Validator
{
    private static readonly Regex EmailRe = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled);

    public static Dictionary<string, object?> Validate(
        Dictionary<string, object?>? data,
        Dictionary<string, string>? rules)
    {
        var input = data ?? new Dictionary<string, object?>(StringComparer.Ordinal);
        var spec = rules ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var validated = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var kv in spec)
        {
            string field = kv.Key;
            string ruleStr = kv.Value ?? "";
            var ruleList = ruleStr.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            input.TryGetValue(field, out object? val);
            bool nullable = ruleList.Any(r => r.Equals("nullable", StringComparison.OrdinalIgnoreCase));
            bool missing = val is null || (val is string sv && string.IsNullOrWhiteSpace(sv));

            if (nullable && missing)
            {
                validated[field] = val;
                continue;
            }

            foreach (string rawRule in ruleList)
            {
                if (rawRule.Equals("nullable", StringComparison.OrdinalIgnoreCase)) continue;
                int colon = rawRule.IndexOf(':');
                string rName = (colon >= 0 ? rawRule[..colon] : rawRule).Trim().ToLowerInvariant();
                string rArg = colon >= 0 ? rawRule[(colon + 1)..].Trim() : "";

                string? err = CheckRule(field, val, missing, rName, rArg, input);
                if (err is not null)
                {
                    errors[field] = err;
                    break;
                }
            }

            if (!errors.ContainsKey(field) && input.ContainsKey(field))
            {
                validated[field] = val;
            }
        }

        if (errors.Count > 0)
            throw new LynErrors.ValidationError(errors);

        return validated;
    }

    private static string? CheckRule(
        string field,
        object? val,
        bool missing,
        string rule,
        string arg,
        Dictionary<string, object?> all)
    {
        if (rule == "required")
            return missing ? $"The {field} field is required." : null;

        if (missing) return null;

        string s = Convert.ToString(val, CultureInfo.InvariantCulture) ?? "";

        switch (rule)
        {
            case "string":
                return val is string ? null : $"The {field} must be a string.";
            case "int":
            case "integer":
                return TryInt(val, out _) ? null : $"The {field} must be an integer.";
            case "numeric":
            case "number":
            case "float":
            case "double":
                return TryDouble(val, out _) ? null : $"The {field} must be a number.";
            case "bool":
            case "boolean":
                return val is bool || s.ToLowerInvariant() is "true" or "false" or "1" or "0"
                    ? null : $"The {field} must be a boolean.";
            case "array":
            case "list":
                return val is IList ? null : $"The {field} must be a list.";
            case "email":
                return EmailRe.IsMatch(s.Trim()) ? null : $"The {field} must be a valid email address.";
            case "url":
                return Uri.TryCreate(s.Trim(), UriKind.Absolute, out var uri)
                    && (uri.Scheme is "http" or "https")
                    ? null : $"The {field} must be a valid http(s) URL.";
            case "min":
            {
                if (!double.TryParse(arg, NumberStyles.Any, CultureInfo.InvariantCulture, out double minVal)) return null;
                if (val is string strVal)
                    return strVal.Length >= minVal ? null : $"The {field} must be at least {(int)minVal} characters.";
                if (val is ICollection col)
                    return col.Count >= minVal ? null : $"The {field} must have at least {(int)minVal} items.";
                if (TryDouble(val, out double num))
                    return num >= minVal ? null : $"The {field} must be at least {arg}.";
                return s.Length >= minVal ? null : $"The {field} must be at least {(int)minVal} characters.";
            }
            case "max":
            {
                if (!double.TryParse(arg, NumberStyles.Any, CultureInfo.InvariantCulture, out double maxVal)) return null;
                if (val is string strVal)
                    return strVal.Length <= maxVal ? null : $"The {field} may not be greater than {(int)maxVal} characters.";
                if (val is ICollection col)
                    return col.Count <= maxVal ? null : $"The {field} may not have more than {(int)maxVal} items.";
                if (TryDouble(val, out double num))
                    return num <= maxVal ? null : $"The {field} may not be greater than {arg}.";
                return s.Length <= maxVal ? null : $"The {field} may not be greater than {(int)maxVal} characters.";
            }
            case "in":
            {
                var allowed = arg.Split(',', StringSplitOptions.TrimEntries);
                return allowed.Contains(s, StringComparer.Ordinal)
                    ? null : $"The selected {field} is invalid.";
            }
            case "not_in":
            {
                var denied = arg.Split(',', StringSplitOptions.TrimEntries);
                return !denied.Contains(s, StringComparer.Ordinal)
                    ? null : $"The selected {field} is invalid.";
            }
            case "regex":
                return Regex.IsMatch(s, arg) ? null : $"The {field} format is invalid.";
            case "confirmed":
            {
                all.TryGetValue(field + "_confirmation", out object? conf);
                return Equals(Convert.ToString(conf, CultureInfo.InvariantCulture), s)
                    ? null : $"The {field} confirmation does not match.";
            }
            default:
                return null;
        }
    }

    private static bool TryInt(object? val, out long result)
    {
        if (val is int i) { result = i; return true; }
        if (val is long l) { result = l; return true; }
        if (val is short s) { result = s; return true; }
        if (val is byte b) { result = b; return true; }
        return long.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture)?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }

    private static bool TryDouble(object? val, out double result)
    {
        if (val is int or long or short or byte or float or double or decimal)
        {
            result = Convert.ToDouble(val, CultureInfo.InvariantCulture);
            return true;
        }
        return double.TryParse(Convert.ToString(val, CultureInfo.InvariantCulture)?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out result);
    }
}
