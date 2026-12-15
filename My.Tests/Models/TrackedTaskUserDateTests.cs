using My.Client.Models;
using My.Shared.Dtos;
using My.Shared.Dtos.TrackedTask;
using Xunit;

namespace My.Tests.Models;

/// <summary>
/// UserDate is precomputed once at construction instead of re-derived per read (Reports.razor.cs
/// used to call a ToUserDate helper that re-resolved TimeZoneInfo and re-converted StartDate on
/// every call — a correctness bug too, since re-converting an already user-local StartDate through
/// .ToUniversalTime() with Unspecified Kind uses the machine's local zone, not the configured one).
/// </summary>
public class TrackedTaskUserDateTests
{
    private static ApplicationUserDto User() => new() { FirstName = "Pat", LastName = "Doe", Username = "pat" };

    [Fact]
    public void All_day_entries_use_the_date_only_value_with_no_zone_shift()
    {
        var dto = new TrackedTaskDto
        {
            TaskId = "t1",
            UserId = "u1",
            User = User(),
            IsAllDay = true,
            StartDate = new DateTime(2026, 3, 10, 0, 0, 0, DateTimeKind.Utc),
        };

        // Any non-UTC zone — an all-day entry must not shift regardless.
        var tz = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        var task = new TrackedTask(dto, tz);

        Assert.Equal(new DateTime(2026, 3, 10), task.UserDate);
        Assert.Equal(task.StartDate.Date, task.UserDate);
    }

    [Fact]
    public void Timed_entries_use_the_user_local_calendar_date_which_can_differ_from_the_utc_date()
    {
        // 02:00 UTC on Jan 15 is 18:00 the prior day in Pacific time (UTC-8 in January,
        // no DST) — UserDate must reflect the user-local date, not the UTC date.
        var dto = new TrackedTaskDto
        {
            TaskId = "t2",
            UserId = "u1",
            User = User(),
            IsAllDay = false,
            StartDate = new DateTime(2026, 1, 15, 2, 0, 0, DateTimeKind.Utc),
        };

        var tz = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        var task = new TrackedTask(dto, tz);

        Assert.Equal(new DateTime(2026, 1, 14), task.UserDate);
        Assert.Equal(task.StartDate.Date, task.UserDate);
    }

    [Fact]
    public void Timed_entries_with_no_timezone_fall_back_to_utc()
    {
        var dto = new TrackedTaskDto
        {
            TaskId = "t3",
            UserId = "u1",
            User = User(),
            IsAllDay = false,
            StartDate = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc),
        };

        var task = new TrackedTask(dto, userTimeZone: null);

        Assert.Equal(new DateTime(2026, 6, 1), task.UserDate);
        Assert.Equal(task.StartDate.Date, task.UserDate);
    }
}
