namespace OffRecord.Domain;

public static class ScheduleMath
{
    public static DateOnly? DueSlot(ReRunSchedule schedule, DateOnly today, DateOnly? lastCompletedSlot)
    {
        if (!TryAnchor(schedule, out var start, out var frequency) || today < start)
        {
            return null;
        }

        DateOnly? due = null;
        foreach (var slot in SlotsThrough(start, frequency, today))
        {
            due = slot;
        }

        if (due is null || (lastCompletedSlot is not null && lastCompletedSlot.Value >= due.Value))
        {
            return null;
        }

        return due;
    }

    public static DateOnly? NextRun(ReRunSchedule schedule, DateOnly today, DateOnly? lastCompletedSlot)
    {
        if (!TryAnchor(schedule, out var start, out var frequency))
        {
            return null;
        }

        var due = DueSlot(schedule, today, lastCompletedSlot);
        if (due is not null)
        {
            return due;
        }

        if (today < start)
        {
            return start;
        }

        var cursor = start;
        for (var guard = 0; guard < 5000 && cursor <= today; guard++)
        {
            cursor = Step(cursor, start, frequency);
        }

        return cursor;
    }

    public static IEnumerable<DateOnly> SlotsThrough(DateOnly start, Frequency frequency, DateOnly through)
    {
        var cursor = start;
        for (var guard = 0; guard < 5000 && cursor <= through; guard++)
        {
            yield return cursor;
            cursor = Step(cursor, start, frequency);
        }
    }

    public static DateOnly Step(DateOnly current, DateOnly start, Frequency frequency) => frequency switch
    {
        Frequency.Weekly => current.AddDays(7),
        Frequency.Biweekly => current.AddDays(14),
        Frequency.TwiceAMonth => current.AddDays(15),
        Frequency.Monthly => AddMonthsClamped(current, start.Day, 1),
        Frequency.Quarterly => AddMonthsClamped(current, start.Day, 3),
        _ => throw new ArgumentOutOfRangeException(nameof(frequency)),
    };

    private static bool TryAnchor(ReRunSchedule schedule, out DateOnly start, out Frequency frequency)
    {
        if (schedule.Enabled && schedule.StartDate is not null && schedule.Frequency is not null)
        {
            start = schedule.StartDate.Value;
            frequency = schedule.Frequency.Value;
            return true;
        }

        start = default;
        frequency = default;
        return false;
    }

    private static DateOnly AddMonthsClamped(DateOnly current, int anchorDay, int months)
    {
        var shifted = current.AddMonths(months);
        var day = Math.Min(anchorDay, DateTime.DaysInMonth(shifted.Year, shifted.Month));
        return new DateOnly(shifted.Year, shifted.Month, day);
    }
}
