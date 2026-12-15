using My.Shared.Rules;
using Xunit;
using static My.Shared.Rules.WorkingHoursImportRules;

namespace My.Tests.Rules;

/// <summary>
/// Pins how a WorkingHours export row becomes a Tyme entry. The cases mirror an actual
/// export: Duration rounded up to a quarter hour (so it disagrees with End − Start),
/// blank descriptions, the "Without task" placeholder, 24h rows Tyme cannot store, and a
/// row that appears twice in the file.
/// </summary>
public class WorkingHoursImportRulesTests
{
    private static IReadOnlyDictionary<string, object?> Row(
        object? day = null, object? start = null, object? end = null,
        object? description = null, object? duration = null, object? task = null) =>
        new Dictionary<string, object?>
        {
            ["Day"] = day,
            ["Start"] = start,
            ["End"] = end,
            ["Work unit description"] = description,
            ["Duration"] = duration,
            ["Task"] = task,
        };

    private static ImportRow ParseOne(IReadOnlyDictionary<string, object?> row) =>
        Assert.Single(Parse([row]).Rows);

    // ---------------------------------------------------------------- happy path

    [Fact]
    public void Xlsx_typed_cells_become_an_entry()
    {
        var row = ParseOne(Row(
            day: new DateTime(2026, 1, 5),
            start: new DateTime(2026, 1, 5, 10, 58, 0),
            end: new DateTime(2026, 1, 5, 12, 4, 0),
            description: "Checkin", duration: 1.25, task: "Alpha Project Management"));

        Assert.False(row.HasErrors);
        Assert.Equal(new DateTime(2026, 1, 5, 10, 58, 0), row.StartLocal);
        Assert.Equal(TimeSpan.FromMinutes(75), row.Duration);
        Assert.Equal("Checkin", row.Name);
        Assert.Equal("Alpha Project Management", row.TaskLabel);
        Assert.Empty(row.Warnings);
    }

    [Fact]
    public void Csv_text_cells_become_an_entry()
    {
        var row = ParseOne(Row(
            day: "2026-01-05", start: "10:58", end: "12:04",
            description: "Checkin", duration: "1.25", task: "Client A"));

        Assert.False(row.HasErrors);
        Assert.Equal(new DateTime(2026, 1, 5, 10, 58, 0), row.StartLocal);
        Assert.Equal(TimeSpan.FromMinutes(75), row.Duration);
    }

    [Fact]
    public void Start_seconds_are_truncated_to_the_minute()
    {
        var row = ParseOne(Row(start: new DateTime(2026, 1, 6, 9, 1, 37), duration: 8, task: "Client A"));

        Assert.Equal(new DateTime(2026, 1, 6, 9, 1, 0), row.StartLocal);
    }

    [Fact]
    public void Time_only_spreadsheet_cell_uses_the_Day_column()
    {
        var row = ParseOne(Row(
            day: new DateTime(2026, 3, 2),
            start: new DateTime(1899, 12, 30, 8, 30, 0),
            duration: 2, task: "Client A"));

        Assert.Equal(new DateTime(2026, 3, 2, 8, 30, 0), row.StartLocal);
    }

    [Fact]
    public void Unformatted_spreadsheet_serials_are_read_as_dates_and_times()
    {
        // 46024 = 2026-01-02; .4889 ≈ 11:44.
        var row = ParseOne(Row(day: 46024.0, start: 46024.48889, duration: 5.5, task: "Client A"));

        Assert.False(row.HasErrors);
        Assert.Equal(new DateTime(2026, 1, 2, 11, 44, 0), row.StartLocal);
    }

    [Fact]
    public void Unformatted_time_only_serial_uses_the_Day_column()
    {
        var row = ParseOne(Row(day: 46024.0, start: 0.48889, duration: 1, task: "Client A"));

        Assert.Equal(new DateTime(2026, 1, 2, 11, 44, 0), row.StartLocal);
    }

    [Fact]
    public void Headers_are_case_insensitive_and_trimmed()
    {
        var raw = new Dictionary<string, object?>
        {
            [" start "] = new DateTime(2026, 1, 5, 9, 0, 0),
            ["DURATION"] = 1,
            ["task"] = "Client A",
        };

        var row = ParseOne(raw);

        Assert.False(row.HasErrors);
    }

    // ------------------------------------------------------------------ duration

    [Theory]
    [InlineData(5.5, 330)]
    [InlineData(0.75, 45)]
    [InlineData(8.25, 495)]
    public void Decimal_hours_convert_to_minutes(double hours, int minutes)
    {
        var row = ParseOne(Row(start: new DateTime(2026, 1, 5, 9, 0, 0), duration: hours, task: "Client A"));

        Assert.Equal(TimeSpan.FromMinutes(minutes), row.Duration);
    }

    [Theory]
    [InlineData("7.25", 7.25)]
    [InlineData("7,25", 7.25)]
    [InlineData("7:15", 7.25)]
    [InlineData("0:45", 0.75)]
    [InlineData(" 2 ", 2.0)]
    public void Hours_text_formats_are_understood(string text, double expected)
    {
        Assert.True(TryParseHours(text, out var hours));
        Assert.Equal(expected, hours, 6);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("")]
    [InlineData(null)]
    public void Unreadable_hours_are_rejected(object? cell)
    {
        Assert.False(TryParseHours(cell, out _));
    }

    [Fact]
    public void Zero_duration_is_an_error()
    {
        var row = ParseOne(Row(start: new DateTime(2026, 1, 5, 9, 0, 0), duration: 0, task: "Client A"));

        Assert.True(row.HasErrors);
        Assert.Contains(DurationStorageRules.ZeroDurationMessage, row.Errors);
    }

    [Fact]
    public void Missing_duration_is_an_error()
    {
        var row = ParseOne(Row(start: new DateTime(2026, 1, 5, 9, 0, 0), duration: null, task: "Client A"));

        Assert.True(row.HasErrors);
    }

    [Fact]
    public void Missing_start_is_an_error()
    {
        var row = ParseOne(Row(duration: 1, task: "Client A"));

        Assert.True(row.HasErrors);
    }

    [Fact]
    public void A_24_hour_row_is_over_the_limit_but_not_an_error()
    {
        var row = ParseOne(Row(
            start: new DateTime(2026, 6, 23, 0, 0, 0), end: new DateTime(2026, 6, 23, 23, 59, 0),
            duration: 24, task: "Alpha Project Management"));

        Assert.False(row.HasErrors);
        Assert.True(row.IsOverLimit);
    }

    [Fact]
    public void Cap_choice_trims_an_over_limit_row_to_the_storage_maximum()
    {
        var row = ParseOne(Row(start: new DateTime(2026, 6, 23, 0, 0, 0), duration: 24, task: "Client A"));

        Assert.Equal(DurationStorageRules.MaxStoredDuration, EffectiveDuration(row, capOverLimit: true));
        Assert.Equal(TimeSpan.FromHours(24), EffectiveDuration(row, capOverLimit: false));
        Assert.True(DurationStorageRules.IsWithinStorageLimit(EffectiveDuration(row, true)));
    }

    [Fact]
    public void Cap_does_not_touch_rows_within_the_limit()
    {
        var row = ParseOne(Row(start: new DateTime(2026, 6, 23, 8, 0, 0), duration: 8, task: "Client A"));

        Assert.False(row.IsOverLimit);
        Assert.Equal(TimeSpan.FromHours(8), EffectiveDuration(row, capOverLimit: true));
    }

    // ------------------------------------------------------ span-vs-duration warning

    [Fact]
    public void Quarter_hour_rounding_does_not_warn()
    {
        // 11:44–17:12 is 5.47 h; WorkingHours shows 5.5.
        var row = ParseOne(Row(
            start: new DateTime(2026, 1, 2, 11, 44, 0), end: new DateTime(2026, 1, 2, 17, 12, 0),
            duration: 5.5, task: "Client A"));

        Assert.Empty(row.Warnings);
    }

    [Fact]
    public void Large_disagreement_between_duration_and_span_warns()
    {
        // A 5-hour gap in an actual export: paused timer.
        var row = ParseOne(Row(
            start: new DateTime(2026, 1, 2, 9, 0, 0), end: new DateTime(2026, 1, 2, 17, 0, 0),
            duration: 3, task: "Client A"));

        Assert.False(row.HasErrors);
        var warning = Assert.Single(row.Warnings);
        Assert.Contains("Duration is used", warning);
    }

    // ------------------------------------------------------------------- naming

    [Fact]
    public void Blank_description_falls_back_to_the_task_label()
    {
        var row = ParseOne(Row(
            start: new DateTime(2026, 1, 2, 11, 44, 0), description: "", duration: 5.5,
            task: "Alpha Coding Development"));

        Assert.Equal("Alpha Coding Development", row.Name);
        Assert.Null(row.Description);
    }

    [Fact]
    public void One_character_description_falls_back_to_the_task_label()
    {
        Assert.Equal("Client A", DeriveName("x", "Client A"));
    }

    [Fact]
    public void Description_whitespace_and_newlines_are_collapsed()
    {
        Assert.Equal("Signal R  investigation".Replace("  ", " "), DeriveName("  Signal R \r\n investigation ", "T"));
    }

    [Fact]
    public void Long_description_is_cut_to_the_name_limit()
    {
        var name = DeriveName(string.Join(" ", Enumerable.Repeat("Meeting with the platform team re field mapping", 30)), "Client A");

        Assert.Equal(WeekEntryGridRules.MaxTaskNameLength, name.Length);
        Assert.Null(WeekEntryGridRules.ValidateTaskName(name));
    }

    [Fact]
    public void Cutting_a_name_never_splits_an_emoji()
    {
        var text = new string('a', WeekEntryGridRules.MaxTaskNameLength - 1) + "😀 tail";

        var name = DeriveName(text, "Client A");

        Assert.Equal(new string('a', WeekEntryGridRules.MaxTaskNameLength - 1), name);
    }

    [Fact]
    public void No_description_and_no_task_is_an_error()
    {
        var row = ParseOne(Row(start: new DateTime(2026, 1, 5, 9, 0, 0), duration: 1, task: ""));

        Assert.True(row.HasErrors);
    }

    // --------------------------------------------------------------------- file

    [Fact]
    public void Missing_required_columns_are_reported_for_the_file()
    {
        var raw = new Dictionary<string, object?> { ["Foo"] = 1, ["Task"] = "x" };

        var result = Parse([raw]);

        Assert.Empty(result.Rows);
        var message = Assert.Single(result.FileErrors);
        Assert.Contains("Start", message);
        Assert.Contains("Duration", message);
    }

    [Fact]
    public void Empty_file_is_reported()
    {
        var result = Parse([]);

        Assert.Single(result.FileErrors);
    }

    [Fact]
    public void Blank_rows_are_skipped_and_row_numbers_match_the_spreadsheet()
    {
        var rows = new[]
        {
            Row(start: new DateTime(2026, 1, 5, 9, 0, 0), duration: 1, task: "Client A"),
            Row(),
            Row(start: new DateTime(2026, 1, 5, 10, 0, 0), duration: 1, task: "Client A"),
        };

        var result = Parse(rows);

        Assert.Equal([2, 4], result.Rows.Select(r => r.RowNumber));
    }

    // ------------------------------------------------------------ project mapping

    private static readonly ProjectCandidate[] Projects =
    [
        new("p1", "Alpha Coding Development", "Alpha Coding", "alphacode"),
        new("p2", "Client A", null, "clienta"),
        new("p3", "Company Admin", "Admin", "coadmin"),
    ];

    [Theory]
    [InlineData("Alpha Coding Development", "p1")]
    [InlineData("  client a ", "p2")]
    [InlineData("Admin", "p3")]
    [InlineData("coadmin", "p3")]
    public void Task_is_matched_on_name_display_name_or_slug(string task, string expected)
    {
        Assert.Equal(expected, SuggestProjectId(task, Projects));
    }

    [Theory]
    [InlineData("Example Support")]
    [InlineData("Without task")]
    [InlineData("without TASK")]
    [InlineData("")]
    [InlineData(null)]
    public void No_suggestion_for_unknown_or_unassigned_tasks(string? task)
    {
        Assert.Null(SuggestProjectId(task, Projects));
    }

    // ----------------------------------------------------------------- duplicates

    [Fact]
    public void Duplicate_key_ignores_seconds_and_name()
    {
        var a = DuplicateKey(new DateTime(2026, 4, 3, 14, 46, 0, DateTimeKind.Utc), TimeSpan.FromHours(4));
        var b = DuplicateKey(new DateTime(2026, 4, 3, 14, 46, 59, DateTimeKind.Utc), TimeSpan.FromMinutes(240));

        Assert.Equal(a, b);
    }

    [Fact]
    public void Duplicate_key_differs_by_start_or_duration()
    {
        var baseKey = DuplicateKey(new DateTime(2026, 4, 3, 14, 46, 0, DateTimeKind.Utc), TimeSpan.FromHours(4));

        Assert.NotEqual(baseKey, DuplicateKey(new DateTime(2026, 4, 3, 14, 47, 0, DateTimeKind.Utc), TimeSpan.FromHours(4)));
        Assert.NotEqual(baseKey, DuplicateKey(new DateTime(2026, 4, 3, 14, 46, 0, DateTimeKind.Utc), TimeSpan.FromHours(3)));
    }
}
