using System.Globalization;
using System.Text.RegularExpressions;

namespace My.Shared.Rules;

/// <summary>
/// Pure rules for importing a WorkingHours export into Tyme tracked tasks.
/// No I/O: the client reads the XLSX/CSV file into plain dictionaries and hands them to
/// <see cref="Parse"/>; everything that decides *what an entry becomes* lives here so it
/// can be pinned by tests.
///
/// WorkingHours columns: Day, Start, End, Work unit description, Duration (decimal hours,
/// rounded up to the quarter hour), Task. Mapping into Tyme:
/// <list type="bullet">
///   <item>Start → entry start (wall clock in the user's zone, truncated to the minute)</item>
///   <item>Duration → entry duration. WorkingHours' rounded figure is authoritative — it is
///         what gets billed — so End is only used to warn about large disagreements, because
///         Tyme derives an entry's end as Start + Duration.</item>
///   <item>Work unit description → entry name (falls back to the Task label when blank)</item>
///   <item>Task → Tyme project, picked by the user (auto-suggested by name/slug)</item>
/// </list>
/// </summary>
public static class WorkingHoursImportRules
{
    /// <summary>WorkingHours' placeholder for time logged without a task.</summary>
    public const string UnassignedTaskLabel = "Without task";

    /// <summary>
    /// A Duration may differ from End − Start by up to a quarter hour just from rounding;
    /// only a bigger gap is worth a warning.
    /// </summary>
    public const double SpanToleranceHours = 0.26;

    public sealed record ImportRow(
        int RowNumber,
        DateTime StartLocal,
        TimeSpan Duration,
        string Name,
        string TaskLabel,
        string? Description,
        IReadOnlyList<string> Errors,
        IReadOnlyList<string> Warnings)
    {
        /// <summary>Row cannot be imported as-is (unreadable value, zero duration, …).</summary>
        public bool HasErrors => Errors.Count > 0;

        /// <summary>
        /// Tyme cannot store 24h+ in one entry. Not an error: the user chooses to cap or skip.
        /// </summary>
        public bool IsOverLimit => Errors.Count == 0 && Duration > DurationStorageRules.MaxStoredDuration;
    }

    public sealed record ParseResult(IReadOnlyList<ImportRow> Rows, IReadOnlyList<string> FileErrors);

    public sealed record ProjectCandidate(string ProjectId, string Name, string? DisplayName, string? Slug);

    private static readonly string[] RequiredHeaders = ["Start", "Duration", "Task"];

    private static readonly Regex TimeOnly = new(
        @"^\s*\d{1,2}:\d{2}(:\d{2})?(\s*[AaPp][Mm])?\s*$", RegexOptions.Compiled);

    private static readonly Regex HoursMinutes = new(
        @"^\s*(\d+):(\d{2})(:(\d{2}))?\s*$", RegexOptions.Compiled);

    // ---------------------------------------------------------------- parsing

    /// <summary>
    /// Turns raw spreadsheet rows (header text → cell value) into import rows. Data rows are
    /// numbered like the spreadsheet: the header is row 1, so the first data row is row 2.
    /// Fully blank rows are skipped.
    /// </summary>
    public static ParseResult Parse(IEnumerable<IReadOnlyDictionary<string, object?>> rawRows)
    {
        var rows = new List<ImportRow>();
        var fileErrors = new List<string>();
        var rowNumber = 1;
        var headersChecked = false;

        foreach (var raw in rawRows)
        {
            rowNumber++;
            var cells = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in raw)
                cells[(key ?? string.Empty).Trim()] = value;

            if (!headersChecked)
            {
                headersChecked = true;
                var missing = RequiredHeaders.Where(h => !cells.ContainsKey(h)).ToList();
                if (missing.Count > 0)
                {
                    fileErrors.Add(
                        $"This does not look like a WorkingHours export: missing column(s) {string.Join(", ", missing)}. " +
                        "Expected Day, Start, End, Work unit description, Duration, Task.");
                    return new ParseResult(rows, fileErrors);
                }
            }

            if (cells.Values.All(IsBlank))
                continue;

            rows.Add(ParseRow(rowNumber, cells));
        }

        if (!headersChecked)
            fileErrors.Add("The file has no rows.");

        return new ParseResult(rows, fileErrors);
    }

    private static ImportRow ParseRow(int rowNumber, IReadOnlyDictionary<string, object?> cells)
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        cells.TryGetValue("Day", out var dayCell);
        cells.TryGetValue("Start", out var startCell);
        cells.TryGetValue("End", out var endCell);
        cells.TryGetValue("Duration", out var durationCell);
        cells.TryGetValue("Task", out var taskCell);
        cells.TryGetValue("Work unit description", out var descriptionCell);

        DateTime? day = TryParseDateTime(dayCell, out var d) ? d.Date : null;

        var start = default(DateTime);
        if (!TryResolveInstant(startCell, day, out start))
            errors.Add("Start is missing or not a date/time.");
        else
            start = TruncateToMinute(start);

        TimeSpan duration = default;
        double hours = 0;
        if (!TryParseHours(durationCell, out hours))
            errors.Add("Duration is missing or not a number of hours.");
        else if (hours <= 0)
            errors.Add(DurationStorageRules.ZeroDurationMessage);
        else
            duration = TimeSpan.FromMinutes(Math.Round(hours * 60));

        if (errors.Count == 0 && duration <= TimeSpan.Zero)
            errors.Add(DurationStorageRules.ZeroDurationMessage);

        var taskLabel = NormalizeText(taskCell?.ToString());
        var description = NormalizeText(descriptionCell?.ToString());
        var name = DeriveName(description, taskLabel);
        if (name.Length < WeekEntryGridRules.MinTaskNameLength)
            errors.Add("There is no description or task to use as the entry name.");

        if (errors.Count == 0 && TryResolveInstant(endCell, start.Date, out var end))
        {
            if (end < start) end = end.AddDays(1);
            var spanHours = (end - start).TotalHours;
            if (Math.Abs(hours - spanHours) > SpanToleranceHours)
                warnings.Add(
                    $"Duration is {hours:0.##} h but Start–End spans {spanHours:0.##} h. The Duration is used.");
        }

        return new ImportRow(rowNumber, start, duration, name, taskLabel,
            description.Length == 0 ? null : description, errors, warnings);
    }

    /// <summary>
    /// Entry name: the description when it is usable, otherwise the Task label.
    /// Always at most <see cref="WeekEntryGridRules.MaxTaskNameLength"/> characters.
    /// </summary>
    public static string DeriveName(string? description, string? taskLabel)
    {
        var d = NormalizeText(description);
        var source = d.Length >= WeekEntryGridRules.MinTaskNameLength ? d : NormalizeText(taskLabel);
        return Truncate(source, WeekEntryGridRules.MaxTaskNameLength);
    }

    /// <summary>Collapses runs of whitespace (including newlines) and trims.</summary>
    public static string NormalizeText(string? text) =>
        string.IsNullOrWhiteSpace(text) ? string.Empty : Regex.Replace(text.Trim(), @"\s+", " ");

    private static string Truncate(string text, int max)
    {
        if (text.Length <= max) return text;
        var cut = max;
        // Never split a surrogate pair (emoji) in half.
        if (char.IsHighSurrogate(text[cut - 1])) cut--;
        return text[..cut].TrimEnd();
    }

    private static DateTime TruncateToMinute(DateTime value) =>
        new(value.Year, value.Month, value.Day, value.Hour, value.Minute, 0, DateTimeKind.Unspecified);

    private static bool IsBlank(object? value) =>
        value is null || (value is string s && string.IsNullOrWhiteSpace(s));

    // -------------------------------------------------------- cell conversion

    /// <summary>
    /// Reads a point in time from a cell. A time-only value (text such as "11:44", or a
    /// spreadsheet time cell, which arrives dated 1899/1900) is placed on <paramref name="day"/>.
    /// </summary>
    public static bool TryResolveInstant(object? cell, DateTime? day, out DateTime result)
    {
        result = default;
        if (IsBlank(cell)) return false;

        if (cell is string text && TimeOnly.IsMatch(text))
        {
            if (day is null) return false;
            if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
                return false;
            result = day.Value.Date + t.TimeOfDay;
            return true;
        }

        if (cell is TimeSpan span)
        {
            if (day is null) return false;
            result = day.Value.Date + span;
            return true;
        }

        if (!TryParseDateTime(cell, out var parsed)) return false;

        if (parsed.Year <= 1900)
        {
            if (day is null) return false;
            result = day.Value.Date + parsed.TimeOfDay;
            return true;
        }

        result = parsed;
        return true;
    }

    public static bool TryParseDateTime(object? cell, out DateTime result)
    {
        result = default;
        switch (cell)
        {
            case null:
                return false;
            case DateTime dt:
                result = DateTime.SpecifyKind(dt, DateTimeKind.Unspecified);
                return true;
            case DateTimeOffset dto:
                result = DateTime.SpecifyKind(dto.DateTime, DateTimeKind.Unspecified);
                return true;
            case double serial when serial > 0 && serial < 2958466:
                // Spreadsheet date serial (days since 1899-12-30) in a cell with no date format.
                // Fractions below 1 are time-only values and land in 1899, which callers treat
                // as "time of day".
                result = DateTime.SpecifyKind(DateTime.FromOADate(serial), DateTimeKind.Unspecified);
                return true;
            case string s when !string.IsNullOrWhiteSpace(s) && !TimeOnly.IsMatch(s):
                if (DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
                {
                    result = DateTime.SpecifyKind(parsed, DateTimeKind.Unspecified);
                    return true;
                }
                return false;
            default:
                return false;
        }
    }

    /// <summary>
    /// Reads decimal hours (7.25, "7.25", "7,25") or a clock-style duration ("7:15").
    /// </summary>
    public static bool TryParseHours(object? cell, out double hours)
    {
        hours = 0;
        switch (cell)
        {
            case null:
                return false;
            case double d:
                hours = d;
                return !double.IsNaN(d) && !double.IsInfinity(d);
            case float f:
                hours = f;
                return true;
            case decimal m:
                hours = (double)m;
                return true;
            case int i:
                hours = i;
                return true;
            case long l:
                hours = l;
                return true;
            case TimeSpan ts:
                hours = ts.TotalHours;
                return true;
            case string s when !string.IsNullOrWhiteSpace(s):
                var clock = HoursMinutes.Match(s);
                if (clock.Success)
                {
                    var seconds = clock.Groups[4].Success ? int.Parse(clock.Groups[4].Value, CultureInfo.InvariantCulture) : 0;
                    hours = int.Parse(clock.Groups[1].Value, CultureInfo.InvariantCulture)
                            + int.Parse(clock.Groups[2].Value, CultureInfo.InvariantCulture) / 60.0
                            + seconds / 3600.0;
                    return true;
                }

                var text = s.Trim();
                if (text.Contains(',') && !text.Contains('.'))
                    text = text.Replace(',', '.');
                return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out hours);
            default:
                return false;
        }
    }

    // ------------------------------------------------------ mapping & dedupe

    /// <summary>
    /// Suggests the project for a WorkingHours task: an exact (case-insensitive) match on the
    /// project name, display name or slug. Returns null when nothing matches or the task is
    /// WorkingHours' "Without task" placeholder.
    /// </summary>
    public static string? SuggestProjectId(string? taskLabel, IEnumerable<ProjectCandidate> projects)
    {
        var label = NormalizeText(taskLabel);
        if (label.Length == 0 || label.Equals(UnassignedTaskLabel, StringComparison.OrdinalIgnoreCase))
            return null;

        var list = projects as IReadOnlyCollection<ProjectCandidate> ?? projects.ToList();

        bool Same(string? candidate) =>
            string.Equals(NormalizeText(candidate), label, StringComparison.OrdinalIgnoreCase);

        return list.FirstOrDefault(p => Same(p.Name))?.ProjectId
            ?? list.FirstOrDefault(p => Same(p.DisplayName))?.ProjectId
            ?? list.FirstOrDefault(p => Same(p.Slug))?.ProjectId;
    }

    /// <summary>
    /// Identity of an entry for duplicate detection (start to the minute + duration in minutes,
    /// in UTC). Name and project are left out on purpose: renaming or re-projecting an imported
    /// entry in Tyme must not make a second import create it again.
    /// </summary>
    public static string DuplicateKey(DateTime startUtc, TimeSpan duration) =>
        string.Create(CultureInfo.InvariantCulture,
            $"{startUtc:yyyyMMddHHmm}|{(long)Math.Round(duration.TotalMinutes)}");

    /// <summary>The duration to save: capped at the storage limit only when the user chose to.</summary>
    public static TimeSpan EffectiveDuration(ImportRow row, bool capOverLimit) =>
        capOverLimit && row.IsOverLimit ? DurationStorageRules.MaxStoredDuration : row.Duration;
}
