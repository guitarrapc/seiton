using System.Numerics;
using System.Text;
using Seiton.Core.Parsing;
using Seiton.Core.Parsing.Ast;

namespace Seiton.Core.Linting.Rules;

/// <summary>Validates <c>schedule:</c> cron expressions for syntax and common mistakes.</summary>
public sealed class ScheduleEventRule() : RuleBase(RuleId.ScheduleEvent)
{
    private const int MinIntervalMinutes = 5;

    private const uint AllDomMask = uint.MaxValue ^ 1u;
    private const byte AllDowNormMask = 0x7F;
    private const ulong AllMinutesMask = (1UL << 60) - 1;

    public override string Name => "Schedule Event Rule";

    public override void VisitEvent(EventRef ev)
    {
        if (ev.Kind != EventKind.Scheduled || Config.Utf8Yaml is null)
        {
            return;
        }

        var schedules = ev.AsScheduled().Schedules;
        for (var i = 0; i < schedules.Count; i++)
        {
            ValidateScheduleEntry(ev, schedules[i]);
        }
    }

    private void ValidateScheduleEntry(EventRef scheduleEvent, ScheduleEntryRef entry)
    {
        if (entry.Cron.HasValue && !IsExpressionOrInterpolation(entry.Cron))
        {
            ValidateCron(scheduleEvent, entry.Cron);
        }

        if (entry.Timezone.HasValue && !IsExpressionOrInterpolation(entry.Timezone))
        {
            ValidateTimezone(scheduleEvent, entry.Timezone);
        }
    }

    private void ValidateCron(EventRef scheduleEvent, StringRef cronNode)
    {
        var yaml = Config.Utf8Yaml!;
        var cronUtf8 = cronNode.Slice.AsSpan(yaml);
        if (cronUtf8.IsEmpty)
        {
            AddEventError(scheduleEvent, "on.schedule cron must not be empty", cronNode.Range);
            return;
        }

        if (!TryParseCronUtf8(cronUtf8, out var cron, out var reason))
        {
            AddEventError(scheduleEvent, $"on.schedule cron '{Decode(cronNode.Slice)}' is invalid: {reason}", cronNode.Range);
            return;
        }

        if (TryGetTooShortIntervalMinutes(in cron, out var intervalMinutes))
        {
            var unit = intervalMinutes == 1 ? "minute" : "minutes";
            AddEventError(
                scheduleEvent,
                $"scheduled job runs too frequently. the shortest interval between two times in the cron expression is {intervalMinutes} {unit}. the minimum interval is {MinIntervalMinutes} minutes",
                cronNode.Range);
        }
    }

    private const int MaxDisplayTimezoneLength = 40;

    private void ValidateTimezone(EventRef scheduleEvent, StringRef timezoneNode)
    {
        var yaml = Config.Utf8Yaml!;
        var span = TrimAscii(timezoneNode.Slice.AsSpan(yaml));
        if (span.IsEmpty)
        {
            AddEventError(scheduleEvent, "on.schedule timezone must not be empty", timezoneNode.Range);
            return;
        }

        if (IsUtcOrLocalUtf8(span))
        {
            AddEventError(scheduleEvent, $"on.schedule timezone '{Decode(timezoneNode.Slice)}' is invalid", timezoneNode.Range);
            return;
        }

        if (!Generated.IanaTimeZones.IsKnown(span))
        {
            string display;
            string? suggestion = null;

            if (span.Length > MaxDisplayTimezoneLength)
            {
                // Too long to be valid — decode only prefix, skip expensive suggestion
                display = string.Concat(Encoding.UTF8.GetString(span[..MaxDisplayTimezoneLength]), "...");
            }
            else
            {
                var decoded = Decode(timezoneNode.Slice);
                display = decoded;
                suggestion = Generated.IanaTimeZones.FindSuggestion(decoded);
            }

            var message = suggestion is not null
                ? $"on.schedule timezone '{display}' is invalid. did you mean '{suggestion}'?"
                : $"on.schedule timezone '{display}' is invalid";
            AddEventError(scheduleEvent, message, timezoneNode.Range);
        }
    }

    private bool IsExpressionOrInterpolation(StringRef node)
    {
        return node.Expression.HasValue || ExpressionScanHelpers.ContainsExpressionMarker(node.Value);
    }

    private static ReadOnlySpan<byte> TrimAscii(ReadOnlySpan<byte> span)
    {
        var start = 0;
        var end = span.Length;
        while (start < end && IsAsciiWs(span[start]))
        {
            start++;
        }

        while (end > start && IsAsciiWs(span[end - 1]))
        {
            end--;
        }

        return span[start..end];
    }

    private static bool IsAsciiWs(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    private static bool IsUtcOrLocalUtf8(ReadOnlySpan<byte> span)
    {
        return Utf8EqualsAsciiIgnoreCase(span, "UTC"u8)
            || Utf8EqualsAsciiIgnoreCase(span, "Local"u8);
    }

    private static bool Utf8EqualsAsciiIgnoreCase(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (var i = 0; i < left.Length; i++)
        {
            var l = left[i];
            var r = right[i];
            if (l is >= (byte)'A' and <= (byte)'Z')
            {
                l = (byte)(l + 32);
            }

            if (r is >= (byte)'A' and <= (byte)'Z')
            {
                r = (byte)(r + 32);
            }

            if (l != r)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseCronUtf8(ReadOnlySpan<byte> cron, out CronBitset result, out string reason)
    {
        result = default;
        reason = string.Empty;
        Span<(int Start, int Length)> fields = stackalloc (int, int)[5];
        if (!TrySplitCronFields(cron, fields, out reason))
        {
            return false;
        }

        if (!TryParseMinutesField(cron.Slice(fields[0].Start, fields[0].Length), ref result.Minutes, out reason)
            || !TryParseHoursField(cron.Slice(fields[1].Start, fields[1].Length), ref result.Hours, out reason)
            || !TryParseDomField(cron.Slice(fields[2].Start, fields[2].Length), ref result.DayOfMonth, out reason)
            || !TryParseMonthsField(cron.Slice(fields[3].Start, fields[3].Length), ref result.Months, out reason)
            || !TryParseDowField(cron.Slice(fields[4].Start, fields[4].Length), ref result.DayOfWeekRaw, out reason))
        {
            return false;
        }

        result.NormalizeDayOfWeek();
        result.AnyDayOfMonth = result.DayOfMonth == AllDomMask && cron.Slice(fields[2].Start, fields[2].Length).Contains((byte)'*');
        result.AnyDayOfWeek = result.DayOfWeekNorm == AllDowNormMask && cron.Slice(fields[4].Start, fields[4].Length).Contains((byte)'*');
        return true;
    }

    private static bool TrySplitCronFields(ReadOnlySpan<byte> cron, Span<(int Start, int Length)> fields, out string reason)
    {
        reason = string.Empty;
        var idx = 0;
        var pos = 0;
        var len = cron.Length;

        while (pos < len && IsAsciiWs(cron[pos]))
        {
            pos++;
        }

        while (pos < len && idx < 5)
        {
            var start = pos;
            while (pos < len && !IsAsciiWs(cron[pos]))
            {
                pos++;
            }

            if (start == pos)
            {
                reason = "cron must have exactly 5 fields";
                return false;
            }

            fields[idx++] = (start, pos - start);
            while (pos < len && IsAsciiWs(cron[pos]))
            {
                pos++;
            }
        }

        if (idx != 5 || pos < len)
        {
            reason = "cron must have exactly 5 fields";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Finds the shortest interval between two times in the cron expression when it is under <see cref="MinIntervalMinutes"/>.
    /// Two times that close are in one hour, or in two adjacent hours, so only the minute and hour masks
    /// and the dates that can match are read. No time is left out, however many come before it.
    /// The time zone is not read, so a clock change that moves a run is not counted.
    /// </summary>
    private static bool TryGetTooShortIntervalMinutes(in CronBitset cron, out int intervalMinutes)
    {
        var minutes = cron.Minutes & AllMinutesMask;
        var withinHour = int.MaxValue;
        for (var gap = 1; gap < MinIntervalMinutes; gap++)
        {
            if ((minutes & (minutes >> gap)) != 0)
            {
                withinHour = gap;
                break;
            }
        }

        // From the last minute of one hour to the first minute of the next.
        var acrossHour = 60 - BitOperations.Log2(minutes) + BitOperations.TrailingZeroCount(minutes);
        var acrossHourIsShorter = acrossHour < MinIntervalMinutes && acrossHour < withinHour;

        intervalMinutes = withinHour;
        if (withinHour == int.MaxValue && !acrossHourIsShorter)
        {
            return false;
        }

        var hasAdjacentHours = (cron.Hours & (cron.Hours >> 1)) != 0;
        var hasMidnightHours = (cron.Hours & 1u) != 0 && (cron.Hours & (1u << 23)) != 0;
        if (acrossHourIsShorter
            && ((hasAdjacentHours && HasMatchingDay(in cron)) || (hasMidnightHours && HasAdjacentMatchingDays(in cron))))
        {
            intervalMinutes = acrossHour;
            return true;
        }

        return withinHour != int.MaxValue && HasMatchingDay(in cron);
    }

    private static bool HasMatchingDay(in CronBitset cron)
    {
        for (var month = 1; month <= 12; month++)
        {
            for (var day = 1; day <= DaysInMonth(month); day++)
            {
                if (cron.MatchingDaysOfWeek(month, day) != 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Whether two matching days can be adjacent in some year. No calendar year is read: in the 400-year cycle of the
    /// calendar, each pair of adjacent dates falls on every day of the week.
    /// </summary>
    private static bool HasAdjacentMatchingDays(in CronBitset cron)
    {
        var previous = cron.MatchingDaysOfWeek(12, 31);
        for (var month = 1; month <= 12; month++)
        {
            for (var day = 1; day <= DaysInMonth(month); day++)
            {
                var current = cron.MatchingDaysOfWeek(month, day);
                if (AreAdjacent(previous, current))
                {
                    return true;
                }

                previous = current;
            }
        }

        // The walk above has February 29. In a common year, March 1 follows February 28.
        return AreAdjacent(cron.MatchingDaysOfWeek(2, 28), cron.MatchingDaysOfWeek(3, 1));

        // Moves the days of week of the second date back by one day, Sunday to Saturday.
        static bool AreAdjacent(int first, int second) => (first & ((second >> 1) | ((second & 1) << 6))) != 0;
    }

    /// <summary>The number of days in the month in a leap year.</summary>
    private static int DaysInMonth(int month) => DateTime.DaysInMonth(2024, month);

    private static bool TryParseMinutesField(ReadOnlySpan<byte> field, ref ulong mask, out string reason)
    {
        return TryParseCommaField(field, ref mask, TryApplyMinutesSegment, out reason);
    }

    private static bool TryParseHoursField(ReadOnlySpan<byte> field, ref uint mask, out string reason)
    {
        return TryParseCommaField(field, ref mask, TryApplyHoursSegment, out reason);
    }

    private static bool TryParseDomField(ReadOnlySpan<byte> field, ref uint mask, out string reason)
    {
        return TryParseCommaField(field, ref mask, TryApplyDomSegment, out reason);
    }

    private static bool TryParseMonthsField(ReadOnlySpan<byte> field, ref ushort mask, out string reason)
    {
        return TryParseCommaField(field, ref mask, TryApplyMonthsSegment, out reason);
    }

    private static bool TryParseDowField(ReadOnlySpan<byte> field, ref byte mask, out string reason)
    {
        return TryParseCommaField(field, ref mask, TryApplyDowSegment, out reason);
    }

    private delegate bool ApplySegment<T>(ReadOnlySpan<byte> segment, ref T mask, out string reason);

    private static bool TryParseCommaField<T>(ReadOnlySpan<byte> field, ref T mask, ApplySegment<T> apply, out string reason)
    {
        reason = string.Empty;
        if (field.IsEmpty)
        {
            reason = "cron field is empty";
            return false;
        }

        while (!field.IsEmpty)
        {
            var comma = field.IndexOf((byte)',');
            ReadOnlySpan<byte> segment;
            if (comma < 0)
            {
                segment = field;
                field = default;
            }
            else
            {
                segment = field[..comma];
                field = field[(comma + 1)..];
            }

            segment = TrimAscii(segment);
            if (segment.IsEmpty)
            {
                reason = "cron field segment is empty";
                return false;
            }

            if (!apply(segment, ref mask, out reason))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryApplyMinutesSegment(ReadOnlySpan<byte> segment, ref ulong mask, out string reason)
    {
        return TryApplyNumericCronSegment(segment, 0, 59, ref mask, static (ref ulong m, int v) => m |= 1UL << v, out reason);
    }

    private static bool TryApplyHoursSegment(ReadOnlySpan<byte> segment, ref uint mask, out string reason)
    {
        return TryApplyNumericCronSegment(segment, 0, 23, ref mask, static (ref uint m, int v) => m |= 1u << v, out reason);
    }

    private static bool TryApplyDomSegment(ReadOnlySpan<byte> segment, ref uint mask, out string reason)
    {
        return TryApplyNumericCronSegment(segment, 1, 31, ref mask, static (ref uint m, int v) => m |= 1u << v, out reason);
    }

    private static bool TryApplyMonthsSegment(ReadOnlySpan<byte> segment, ref ushort mask, out string reason)
    {
        return TryApplyNamedOrNumericSegment(segment, 1, 12, CronNames.Month, ref mask, static (ref ushort m, int v) => m |= (ushort)(1 << v), out reason);
    }

    private static bool TryApplyDowSegment(ReadOnlySpan<byte> segment, ref byte mask, out string reason)
    {
        return TryApplyNamedOrNumericSegment(segment, 0, 7, CronNames.DayOfWeek, ref mask, static (ref byte m, int v) => m |= (byte)(1 << v), out reason);
    }

    private delegate void SetBit<T>(ref T mask, int value);

    private static bool TryApplyNumericCronSegment<T>(
        ReadOnlySpan<byte> segment,
        int min,
        int max,
        ref T mask,
        SetBit<T> setBit,
        out string reason)
    {
        return TryApplyNamedOrNumericSegment(segment, min, max, CronNames.None, ref mask, setBit, out reason);
    }

    private static bool TryApplyNamedOrNumericSegment<T>(
        ReadOnlySpan<byte> segment,
        int min,
        int max,
        CronNames names,
        ref T mask,
        SetBit<T> setBit,
        out string reason)
    {
        reason = string.Empty;
        var slash = segment.IndexOf((byte)'/');
        ReadOnlySpan<byte> basePart;
        var step = 1;
        if (slash >= 0)
        {
            basePart = segment[..slash];
            var stepSpan = segment[(slash + 1)..];
            if (stepSpan.IsEmpty || !TryParseUtf8Int(stepSpan, out step) || step <= 0)
            {
                reason = "step in cron segment is invalid";
                return false;
            }
        }
        else
        {
            basePart = segment;
        }

        var rangeMin = min;
        var rangeMax = max;
        if (!(basePart.Length == 1 && basePart[0] == (byte)'*'))
        {
            var dash = basePart.IndexOf((byte)'-');
            if (dash >= 0)
            {
                var left = basePart[..dash];
                var right = basePart[(dash + 1)..];
                if (!TryParseCronIntOrName(left, min, max, names, out rangeMin, out reason)
                    || !TryParseCronIntOrName(right, min, max, names, out rangeMax, out reason)
                    || rangeMin > rangeMax)
                {
                    if (string.IsNullOrEmpty(reason))
                    {
                        reason = "range in cron segment is invalid";
                    }

                    return false;
                }
            }
            else
            {
                if (!TryParseCronIntOrName(basePart, min, max, names, out rangeMin, out reason))
                {
                    if (string.IsNullOrEmpty(reason))
                    {
                        reason = "value in cron segment is out of range";
                    }

                    return false;
                }

                // A step after one value runs to the end of the field: 20/15 in minutes is 20, 35, and 50.
                // 7 in day of week is a second name for Sunday, so that field ends at 6.
                var fieldEnd = names == CronNames.DayOfWeek ? 6 : max;
                rangeMax = slash >= 0 ? Math.Max(rangeMin, fieldEnd) : rangeMin;
            }
        }

        // long: the step can be near int.MaxValue.
        for (long v = rangeMin; v <= rangeMax; v += step)
        {
            setBit(ref mask, (int)v);
        }

        return true;
    }

    private static bool TryParseCronIntOrName(
        ReadOnlySpan<byte> text,
        int min,
        int max,
        CronNames names,
        out int value,
        out string reason)
    {
        reason = string.Empty;
        if (TryParseUtf8Int(text, out value) && value >= min && value <= max)
        {
            return true;
        }

        if (names == CronNames.Month && TryParseMonthName(text, out value) && value >= min && value <= max)
        {
            return true;
        }

        if (names == CronNames.DayOfWeek && TryParseDowName(text, out value) && value >= min && value <= max)
        {
            return true;
        }

        reason = "invalid cron value";
        return false;
    }

    private static bool TryParseUtf8Int(ReadOnlySpan<byte> s, out int value)
    {
        value = 0;
        if (s.IsEmpty)
        {
            return false;
        }

        var acc = 0;
        for (var i = 0; i < s.Length; i++)
        {
            var b = s[i];
            if (b is < (byte)'0' or > (byte)'9')
            {
                return false;
            }

            var digit = b - (byte)'0';
            if (acc > (int.MaxValue - digit) / 10)
            {
                return false;
            }

            acc = acc * 10 + digit;
        }

        value = acc;
        return true;
    }

    private static bool TryParseMonthName(ReadOnlySpan<byte> s, out int month)
    {
        month = 0;
        if (s.Length != 3)
        {
            return false;
        }

        month = 0;
        if (Utf8EqualsAsciiIgnoreCase(s, "jan"u8))
        {
            month = 1;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "feb"u8))
        {
            month = 2;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "mar"u8))
        {
            month = 3;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "apr"u8))
        {
            month = 4;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "may"u8))
        {
            month = 5;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "jun"u8))
        {
            month = 6;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "jul"u8))
        {
            month = 7;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "aug"u8))
        {
            month = 8;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "sep"u8))
        {
            month = 9;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "oct"u8))
        {
            month = 10;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "nov"u8))
        {
            month = 11;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "dec"u8))
        {
            month = 12;
        }

        return month != 0;
    }

    private static bool TryParseDowName(ReadOnlySpan<byte> s, out int dow)
    {
        dow = -1;
        if (s.Length != 3)
        {
            return false;
        }

        if (Utf8EqualsAsciiIgnoreCase(s, "sun"u8))
        {
            dow = 0;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "mon"u8))
        {
            dow = 1;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "tue"u8))
        {
            dow = 2;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "wed"u8))
        {
            dow = 3;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "thu"u8))
        {
            dow = 4;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "fri"u8))
        {
            dow = 5;
        }
        else if (Utf8EqualsAsciiIgnoreCase(s, "sat"u8))
        {
            dow = 6;
        }

        return dow >= 0;
    }

    /// <summary>The names that a cron field accepts in place of numbers.</summary>
    private enum CronNames
    {
        None,
        Month,
        DayOfWeek,
    }

    private struct CronBitset
    {
        public ulong Minutes;
        public uint Hours;
        public uint DayOfMonth;
        public ushort Months;
        public byte DayOfWeekRaw;
        public byte DayOfWeekNorm;

        /// <summary>The field is written as *. A list or range that has every value, such as 1-31, is not.</summary>
        public bool AnyDayOfMonth;

        /// <inheritdoc cref="AnyDayOfMonth"/>
        public bool AnyDayOfWeek;

        public void NormalizeDayOfWeek()
        {
            byte norm = 0;
            for (var i = 0; i <= 6; i++)
            {
                if ((DayOfWeekRaw & (1 << i)) != 0)
                {
                    norm |= (byte)(1 << i);
                }
            }

            if ((DayOfWeekRaw & (1 << 7)) != 0)
            {
                norm |= 1;
            }

            DayOfWeekNorm = norm;
        }

        /// <summary>The days of week (bit 0 is Sunday) on which the date matches. 0 when the date never matches.</summary>
        public readonly int MatchingDaysOfWeek(int month, int day)
        {
            if ((Months & (1 << month)) == 0)
            {
                return 0;
            }

            var dayOfMonthMatch = (DayOfMonth & (1u << day)) != 0;
            if (AnyDayOfMonth)
            {
                return DayOfWeekNorm;
            }

            if (AnyDayOfWeek)
            {
                return dayOfMonthMatch ? AllDowNormMask : 0;
            }

            // cron runs on a day that matches either field when both are restricted.
            return dayOfMonthMatch ? AllDowNormMask : DayOfWeekNorm;
        }
    }
}
