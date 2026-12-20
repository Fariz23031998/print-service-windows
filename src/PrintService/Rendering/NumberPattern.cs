using System.Globalization;
using System.Text;

namespace PrintService.Rendering;

/// <summary>
/// Number pattern for <c>{{formatNumber value "PATTERN"}}</c>, e.g. <c>"# ##0.00"</c>, <c>"#,##0.00"</c>,
/// <c>"#.##0,00"</c>, <c>"# ##0"</c>. Must stay in sync with the RegosWholeSale frontend label engine.
/// </summary>
internal sealed class NumberPattern
{
    private string Prefix { get; init; } = "";
    private string Suffix { get; init; } = "";
    private int MinIntegerDigits { get; init; }
    private string GroupSeparator { get; init; } = "";
    private int GroupSize { get; init; }
    private string DecimalSeparator { get; init; } = "";
    private int MinFractionDigits { get; init; }
    private int MaxFractionDigits { get; init; }

    private static bool IsPlaceholder(char ch) => ch is '0' or '#';

    public static bool TryParse(string? pattern, out NumberPattern result)
    {
        result = null!;
        if (string.IsNullOrEmpty(pattern)) return false;

        var first = -1;
        var last = -1;
        for (var i = 0; i < pattern.Length; i++)
        {
            if (!IsPlaceholder(pattern[i])) continue;
            if (first < 0) first = i;
            last = i;
        }
        if (first < 0) return false;

        var core = pattern[first..(last + 1)];
        var separators = new List<int>();
        for (var i = 0; i < core.Length; i++)
        {
            if (!IsPlaceholder(core[i])) separators.Add(i);
        }

        var decimalIndex = -1;
        if (separators.Count > 0)
        {
            var distinct = separators.Select(i => core[i]).Distinct().Count();
            var lastSep = separators[^1];
            if (distinct > 1)
            {
                decimalIndex = lastSep;
            }
            else if (core[lastSep] != ' ' && separators.Count == 1)
            {
                var trailing = core.Length - lastSep - 1;
                var isGroup = trailing == 3 && core[0] == '#';
                if (!isGroup) decimalIndex = lastSep;
            }
        }

        var integerPart = decimalIndex < 0 ? core : core[..decimalIndex];
        var fractionPart = decimalIndex < 0 ? "" : core[(decimalIndex + 1)..];

        var groupSeparator = "";
        var groupSize = 0;
        var lastGroup = -1;
        for (var i = 0; i < integerPart.Length; i++)
        {
            if (!IsPlaceholder(integerPart[i])) lastGroup = i;
        }
        if (lastGroup >= 0)
        {
            groupSeparator = integerPart[lastGroup].ToString();
            groupSize = integerPart[(lastGroup + 1)..].Count(IsPlaceholder);
        }

        result = new NumberPattern
        {
            Prefix = pattern[..first],
            Suffix = pattern[(last + 1)..],
            MinIntegerDigits = integerPart.Count(ch => ch == '0'),
            GroupSeparator = groupSeparator,
            GroupSize = groupSize,
            DecimalSeparator = decimalIndex < 0 ? "" : core[decimalIndex].ToString(),
            MinFractionDigits = fractionPart.Count(ch => ch == '0'),
            MaxFractionDigits = fractionPart.Count(IsPlaceholder),
        };
        return true;
    }

    public string Format(double amount)
    {
        var factor = Math.Pow(10, MaxFractionDigits);
        var scaled = Math.Floor(Math.Abs(amount) * factor + 0.5);
        var digits = scaled.ToString("0", CultureInfo.InvariantCulture)
            .PadLeft(MaxFractionDigits + 1, '0');

        var intDigits = digits[..(digits.Length - MaxFractionDigits)];
        var fracDigits = digits[(digits.Length - MaxFractionDigits)..];

        var fracLength = fracDigits.Length;
        while (fracLength > MinFractionDigits && fracDigits[fracLength - 1] == '0') fracLength--;
        fracDigits = fracDigits[..fracLength];

        intDigits = intDigits.TrimStart('0');
        intDigits = intDigits.PadLeft(MinIntegerDigits, '0');

        var grouped = new StringBuilder();
        for (var i = 0; i < intDigits.Length; i++)
        {
            if (i > 0 && GroupSize > 0 && (intDigits.Length - i) % GroupSize == 0)
            {
                grouped.Append(GroupSeparator);
            }
            grouped.Append(intDigits[i]);
        }

        var sign = amount < 0 && scaled > 0 ? "-" : "";
        var fraction = fracDigits.Length > 0 ? DecimalSeparator + fracDigits : "";
        return $"{Prefix}{sign}{grouped}{fraction}{Suffix}";
    }
}
