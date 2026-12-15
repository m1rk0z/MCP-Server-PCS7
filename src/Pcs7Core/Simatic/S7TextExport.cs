using System;
using System.Collections.Generic;
using System.Text;

namespace Pcs7Core.Simatic;

/// <summary>
/// Parses the "S7UserTexts.csv" file written by the multilingual text export (IS7Project3.S7LSTExport,
/// SIMATIC Manager "Options > Manage Multilingual Text > Export") and groups the texts by user.
/// File layout: a few header records ("//...", "$_Languages", language pair, "$_Typ(...)"), then one record per
/// distinct text: "source";"target";"location1\nlocation2...". A location is
/// "Project\Station\CPU\Program\Charts\chart\block\block", "...\Blocks\FBnnn\FBnnn" or another object path.
/// </summary>
public static class S7TextExport
{
    public static List<List<string>> ReadRecords(string text)
    {
        var records = new List<List<string>>();
        var fields = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false, any = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                    else quoted = false;
                }
                else sb.Append(c);
                continue;
            }
            if (c == '"') { quoted = true; any = true; }
            else if (c == ';') { fields.Add(sb.ToString()); sb.Length = 0; any = true; }
            else if (c == '\r' || c == '\n')
            {
                if (any || sb.Length > 0) { fields.Add(sb.ToString()); records.Add(fields); }
                fields = new List<string>(); sb.Length = 0; any = false;
            }
            else { sb.Append(c); any = true; }
        }
        if (any || sb.Length > 0) { fields.Add(sb.ToString()); records.Add(fields); }
        return records;
    }

    private sealed class Group
    {
        public Group(string key) { Key = key; }
        public string Key;
        public string? Program, Chart, Block;
        public readonly List<string> Texts = new List<string>();
    }

    public static Dictionary<string, object?> Summarize(string text, string? filter, int maxInstances)
    {
        var records = ReadRecords(text);
        string? languages = null;
        int textCount = 0;
        var instances = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
        var types = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
        var others = new Dictionary<string, Group>(StringComparer.OrdinalIgnoreCase);
        var order = new List<Group>();
        for (int r = 0; r < records.Count; r++)
        {
            var f = records[r];
            if (f.Count == 0) continue;
            if (f[0] == "$_Languages")
            {
                if (r + 1 < records.Count) languages = string.Join(" -> ", records[r + 1].ToArray());
                r++;
                continue;
            }
            if (f.Count < 3 || f[0].StartsWith("//") || f[0].StartsWith("$_Typ")) continue;
            textCount++;
            var source = f[0];
            foreach (var raw in f[2].Split('\n'))
            {
                var loc = raw.Trim();
                if (loc.Length == 0) continue;
                var parts = loc.Split('\\');
                int ci = Array.IndexOf(parts, "Charts"), bi = Array.IndexOf(parts, "Blocks");
                Group g;
                if (ci > 0 && ci + 1 < parts.Length)
                {
                    var chart = parts[ci + 1];
                    var block = ci + 2 < parts.Length ? parts[ci + 2] : null;
                    var key = block == null ? chart : chart + "\\" + block;
                    if (!instances.TryGetValue(key, out g!))
                    {
                        g = new Group(key) { Program = parts[ci - 1], Chart = chart, Block = block };
                        instances[key] = g; order.Add(g);
                    }
                }
                else if (bi > 0 && bi + 1 < parts.Length)
                {
                    var key = parts[bi + 1];
                    if (!types.TryGetValue(key, out g!)) { g = new Group(key) { Program = parts[bi - 1], Block = key }; types[key] = g; }
                }
                else
                {
                    if (!others.TryGetValue(loc, out g!)) { g = new Group(loc); others[loc] = g; }
                }
                if (!g.Texts.Contains(source)) g.Texts.Add(source);
            }
        }

        bool Match(Group g)
        {
            if (filter == null || filter.Trim().Length == 0) return true;
            if (g.Key.IndexOf(filter!, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            foreach (var t in g.Texts) if (t.IndexOf(filter!, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        var outInstances = new List<object>();
        int matched = 0;
        foreach (var g in order)
        {
            if (!Match(g)) continue;
            matched++;
            if (outInstances.Count >= maxInstances) continue;
            outInstances.Add(new Dictionary<string, object?> { ["chart"] = g.Chart, ["block"] = g.Block, ["program"] = g.Program, ["texts"] = g.Texts });
        }
        var outTypes = new List<object>();
        foreach (var g in types.Values)
            if (Match(g)) outTypes.Add(new Dictionary<string, object?> { ["block"] = g.Block, ["program"] = g.Program, ["texts"] = g.Texts });
        var outOthers = new List<object>();
        foreach (var g in others.Values)
            if (Match(g)) outOthers.Add(new Dictionary<string, object?> { ["location"] = g.Key, ["texts"] = g.Texts });

        var result = new Dictionary<string, object?>
        {
            ["languages"] = languages,
            ["distinctTexts"] = textCount,
            ["instancesWithTexts"] = instances.Count,
            ["instancesMatched"] = matched,
            ["instances"] = outInstances,
            ["blockTypes"] = outTypes,
            ["other"] = outOthers,
            ["note"] = "Texts per user as an unordered set: the export does not say which message (MsgEvID/SIG) or column " +
                       "(Event, Info text, Origin...) a text belongs to, and a text used twice by one block appears once. " +
                       "Texts equal to the block type are shared; a text that differs on one instance has only that instance. " +
                       "Placeholders such as $$BlockComment$$, $$AREA$$, $$AKZ$$, @1%s@ are kept as written.",
        };
        if (matched > outInstances.Count)
            result["truncated"] = $"{matched - outInstances.Count} more instances: narrow the filter or raise the limit.";
        return result;
    }

    // ------------------------------------------------------------------ import (global replace)

    private static bool IsHeader(List<string> f) =>
        f.Count < 3 || f[0].StartsWith("//") || f[0].StartsWith("$_");

    /// <summary>Who uses each text: "chart\\block" for instances, "type FBnnn" for block types, the path otherwise.</summary>
    public static Dictionary<string, List<string>> Users(string text)
    {
        var users = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var records = ReadRecords(text);
        for (int r = 0; r < records.Count; r++)
        {
            var f = records[r];
            if (f.Count > 0 && f[0] == "$_Languages") { r++; continue; }
            if (IsHeader(f)) continue;
            var list = new List<string>();
            foreach (var raw in f[2].Split('\n'))
            {
                var loc = raw.Trim();
                if (loc.Length == 0) continue;
                var parts = loc.Split('\\');
                int ci = Array.IndexOf(parts, "Charts"), bi = Array.IndexOf(parts, "Blocks");
                string u = ci > 0 && ci + 2 < parts.Length ? parts[ci + 1] + "\\" + parts[ci + 2]
                         : bi > 0 && bi + 1 < parts.Length ? "type " + parts[bi + 1]
                         : loc;
                if (!list.Contains(u)) list.Add(u);
            }
            users[f[0]] = list;
        }
        return users;
    }

    private static string Quote(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";

    /// <summary>
    /// An import file with the header of an export (languages, text type) and one record per replacement:
    /// "old text";"new text";"" . The import replaces the text everywhere it is used (the location is ignored).
    /// </summary>
    public static string BuildImportCsv(string exportText, IList<string> from, IList<string> to)
    {
        var sb = new StringBuilder();
        var records = ReadRecords(exportText);
        for (int r = 0; r < records.Count; r++)
        {
            var f = records[r];
            bool languages = f.Count > 0 && f[0] == "$_Languages";
            if (!languages && !IsHeader(f)) break;          // header ends at the first text record
            var q = new List<string>();
            foreach (var x in f) q.Add(Quote(x));
            sb.Append(string.Join(";", q.ToArray())).Append("\r\n");
            if (languages && r + 1 < records.Count)
            {
                var l = new List<string>();
                foreach (var x in records[r + 1]) l.Add(Quote(x));
                sb.Append(string.Join(";", l.ToArray())).Append("\r\n");
                r++;
            }
        }
        for (int k = 0; k < from.Count; k++)
            sb.Append(Quote(from[k])).Append(';').Append(Quote(to[k])).Append(";\"\"\r\n");
        return sb.ToString();
    }
}
