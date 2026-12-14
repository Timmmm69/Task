using Task.Domain;

namespace Task.Desktop.TaskApi;

public static class MonthlyTaskQuery
{
    /// <summary>Reads the complete visible plan, including terminal tasks. A null month selects undated work.</summary>
    public static async System.Threading.Tasks.Task<DesktopTasksApiResult<DesktopTaskPage>> GetMonthlyTasksAsync(
        this IDesktopTasksApiClient client, string? month, CancellationToken cancellationToken = default)
    {
        if (!TaskCardContent.IsValidPlanningMonth(month))
            throw new ArgumentException("Planning month must be yyyy-MM.", nameof(month));

        var matches = new List<DesktopTaskDto>();
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await client.GetMonthlyPageAsync(cursor, cancellationToken).ConfigureAwait(false);
            if (result is not DesktopTasksApiResult<DesktopTaskPage>.Succeeded page) return result;
            matches.AddRange(page.Value.Items.Where(task => task.Card?.EffectivePlanningMonth == month ||
                (month is not null && task.Card is { PlanningMonth: null, ScheduledEndDate: not null } card
                 && DateOnly.TryParseExact(month + "-01", "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                     System.Globalization.DateTimeStyles.None, out var first)
                 && card.Intersects(first, new DateOnly(first.Year, first.Month, DateTime.DaysInMonth(first.Year, first.Month))))));
            cursor = page.Value.NextCursor;
            if (cursor is not null && !cursors.Add(cursor))
                return new DesktopTasksApiResult<DesktopTaskPage>.InvalidCursor();
        } while (cursor is not null);

        return new DesktopTasksApiResult<DesktopTaskPage>.Succeeded(new(matches, null, matches.Count));
    }
}
