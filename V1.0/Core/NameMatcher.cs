using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace FusionDesk;

public readonly record struct OcrText(string Text, double Confidence);
public sealed record NameHit(string Value, double Score);
public sealed record RegionHit(OcrText Raw, NameHit? Match);
public sealed record Reading(OperatorInfo? Operator, string? Primary, string? Secondary,
    RegionHit[] Fields, bool Conflict, long ElapsedMs)
{
    public bool HasAny => Operator != null || Primary != null || Secondary != null;
}

public static class NameMatcher
{
    public static string Key(string text)
    {
        var sb = new StringBuilder();
        foreach (char c in text.ToUpperInvariant().Normalize(NormalizationForm.FormD))
        {
            if (!char.IsLetterOrDigit(c)) continue;
            sb.Append(c switch { 'Ø' => 'O', 'Ł' => 'L', 'Ｉ' => 'I', _ => c });
        }
        return sb.ToString();
    }

    private static double EditCost(string a, string b)
    {
        // OCR 常将相似数字与字母混写。短名称只允许精确匹配或一次明确的形近字混淆。
        static char Similar(char c) => c switch
        {
            '0' => 'O', '1' or 'L' => 'I', '5' => 'S', '8' => 'B', '2' => 'Z', '6' => 'G', _ => c
        };
        Span<double> row = stackalloc double[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) row[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            double last = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                double old = row[j];
                double cost = a[i-1] == b[j-1] ? 0 : Similar(a[i-1]) == Similar(b[j-1]) ? .28 : 1;
                row[j] = Math.Min(Math.Min(row[j - 1], old) + 1, last + cost);
                last = old;
            }
        }
        return row[b.Length];
    }

    public static NameHit? Match(OcrText source, IEnumerable<(string Id, string Name)> choices)
    {
        if (source.Confidence < .60 || !double.IsFinite(source.Confidence)) return null;
        string query = Key(source.Text.Normalize(NormalizationForm.FormKC));
        if (query=="LQ" && source.Text.Trim().StartsWith('l')) query="IQ";
        if (query.Length is 0 or > 42) return null;
        var scored = new Dictionary<string, double>();
        foreach (var (id, name) in choices)
        {
            string target = Key(name);
            if (target.Length == 0 || Math.Abs(query.Length - target.Length) > 2) continue;
            if (query == target) return new NameHit(id, source.Confidence);
            if (source.Confidence < .70 || target.Length < 3 || query.Length < 3) continue;
            double cost = EditCost(query, target);
            double allowed = target.Length switch { <= 4 => .30, <= 8 => 1.01, _ => 1.65 };
            if (cost > allowed) continue;
            double score = 1 - cost / Math.Max(query.Length, target.Length);
            scored[id] = Math.Max(scored.GetValueOrDefault(id), score);
        }
        var top = scored.OrderByDescending(x => x.Value).Take(2).ToArray();
        if (top.Length == 0 || (top.Length > 1 && top[0].Value - top[1].Value < .075)) return null;
        return new NameHit(top[0].Key, top[0].Value * source.Confidence);
    }

    public static Reading Resolve(Catalog catalog, OcrText[][] candidates, long elapsed, OperatorInfo? manual = null)
    {
        if (candidates.Length != 5) throw new ArgumentException("需要五个区的识别结果。");
        RegionHit Best(int index, IEnumerable<(string, string)> choices)
        {
            return candidates[index].DefaultIfEmpty(new OcrText("", 0))
                .Select(t => new RegionHit(t, Match(t, choices)))
                .OrderByDescending(h => h.Match != null).ThenByDescending(h => h.Match?.Score ?? h.Raw.Confidence)
                .First();
        }
        var fields = new RegionHit[5];
        var operators = catalog.Operators.SelectMany(o => new[] { (o.Id, o.Id), (o.Id, o.Alias), (o.Id, o.Id + o.Alias) });
        fields[0] = Best(0, operators);
        var op = manual ?? (fields[0].Match is { } m ? catalog.Get(m.Value) : null);
        for (int i = 1; i < fields.Length; i++)
        {
            IEnumerable<string> weapons = op == null ? catalog.Weapons.Keys : op.Options(i % 2 == 0);
            var names = weapons.Select(s => (s, s)).ToList();
            if (weapons.Contains("SIX12 SD")) names.Add(("SIX12 SD", "SIXSD"));
            fields[i] = Best(i, names);
        }
        bool conflict = false;
        string? Choose(int first, int second)
        {
            var a = fields[first].Match;
            var b = fields[second].Match;
            if (a == null || b == null || a.Value == b.Value) return a?.Value ?? b?.Value;
            conflict = true;
            return null;
        }
        var primary = Choose(1, 3);
        var secondary = Choose(2, 4);
        return new Reading(op, primary, secondary, fields, conflict, elapsed);
    }
}
