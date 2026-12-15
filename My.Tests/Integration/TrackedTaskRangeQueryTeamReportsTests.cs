using Microsoft.EntityFrameworkCore;
using My.DAL.Data;
using My.DAL.Models;
using My.Functions.Helpers;
using My.Shared.Constants;
using Xunit;

namespace My.Tests.Integration;

/// <summary>
/// Covers the team-reports paging fix: the Tyme Reports "all employees" query must filter by project
/// in SQL (TrackedTaskRangeQuery.LoadForUsersAsync), not download every task in the date
/// window and filter client-side. Also covers HTTP-level pagination for the bounded-range
/// branch when no ProjectId narrows the query — one page per call (server), looped by the
/// caller across requests (AnalyticsFunction.GetTeamReportsAsync / Reports.razor.cs), never
/// a multi-page loop inside a single call.
/// </summary>
public class TrackedTaskRangeQueryTeamReportsTests
{
    private static ApplicationUser NewUser(string label)
    {
        var stamp = Guid.NewGuid().ToString("N")[..8];
        return new ApplicationUser
        {
            Id = Guid.NewGuid().ToString(),
            UserName = $"{label}-{stamp}@local",
            NormalizedUserName = $"{label.ToUpperInvariant()}-{stamp.ToUpperInvariant()}@LOCAL",
            Email = $"{label}-{stamp}@local",
            NormalizedEmail = $"{label.ToUpperInvariant()}-{stamp.ToUpperInvariant()}@LOCAL",
            EmailConfirmed = true,
            FirstName = label,
            LastName = "Test",
            SecurityStamp = Guid.NewGuid().ToString(),
            ConcurrencyStamp = Guid.NewGuid().ToString()
        };
    }

    private static Project NewProject(string name)
    {
        return new Project
        {
            ProjectId = Guid.NewGuid().ToString(),
            Name = name
        };
    }

    [SqlServerFact]
    public async Task LoadForUsersAsync_with_ProjectId_only_returns_tasks_for_that_project()
    {
        await using var db = IntegrationTestConnection.NewContext();

        var user = NewUser("reports-user");
        var matchingProject = NewProject("Infineum Leap Project");
        var otherProject = NewProject("Other Project");
        db.Users.Add(user);
        db.Projects.AddRange(matchingProject, otherProject);
        await db.SaveChangesAsync();

        var now = DateTime.UtcNow;
        var matchingTask = new TrackedTask
        {
            TaskId = Guid.NewGuid().ToString(),
            UserId = user.Id,
            ProjectId = matchingProject.ProjectId,
            Details = "On the matching project",
            StartDate = now,
            Duration = TimeSpan.FromHours(1)
        };
        var otherTask = new TrackedTask
        {
            TaskId = Guid.NewGuid().ToString(),
            UserId = user.Id,
            ProjectId = otherProject.ProjectId,
            Details = "On a different project",
            StartDate = now,
            Duration = TimeSpan.FromHours(1)
        };
        db.TrackedTasks.AddRange(matchingTask, otherTask);
        await db.SaveChangesAsync();

        try
        {
            var result = await TrackedTaskRangeQuery.LoadForUsersAsync(
                db, new List<string> { user.Id }, now.AddDays(-1), now.AddDays(1), matchingProject.ProjectId);

            Assert.Single(result);
            Assert.Equal(matchingTask.TaskId, result[0].TaskId);
        }
        finally
        {
            db.TrackedTasks.RemoveRange(matchingTask, otherTask);
            db.Projects.RemoveRange(matchingProject, otherProject);
            db.Users.Remove(user);
            await db.SaveChangesAsync();
        }
    }

    [SqlServerFact]
    public async Task LoadForUsersAsync_without_ProjectId_returns_all_projects_in_range()
    {
        await using var db = IntegrationTestConnection.NewContext();

        var user = NewUser("reports-user-2");
        var projectA = NewProject("Project A");
        var projectB = NewProject("Project B");
        db.Users.Add(user);
        db.Projects.AddRange(projectA, projectB);
        await db.SaveChangesAsync();

        var now = DateTime.UtcNow;
        var taskA = new TrackedTask
        {
            TaskId = Guid.NewGuid().ToString(),
            UserId = user.Id,
            ProjectId = projectA.ProjectId,
            Details = "A",
            StartDate = now,
            Duration = TimeSpan.FromHours(1)
        };
        var taskB = new TrackedTask
        {
            TaskId = Guid.NewGuid().ToString(),
            UserId = user.Id,
            ProjectId = projectB.ProjectId,
            Details = "B",
            StartDate = now,
            Duration = TimeSpan.FromHours(1)
        };
        db.TrackedTasks.AddRange(taskA, taskB);
        await db.SaveChangesAsync();

        try
        {
            var result = await TrackedTaskRangeQuery.LoadForUsersAsync(
                db, new List<string> { user.Id }, now.AddDays(-1), now.AddDays(1));

            Assert.Equal(2, result.Count);
        }
        finally
        {
            db.TrackedTasks.RemoveRange(taskA, taskB);
            db.Projects.RemoveRange(projectA, projectB);
            db.Users.Remove(user);
            await db.SaveChangesAsync();
        }
    }

    [SqlServerFact]
    public async Task LoadForUsersAsync_without_ProjectId_returns_one_bounded_page_per_call()
    {
        await using var db = IntegrationTestConnection.NewContext();

        var user = NewUser("reports-user-paging");
        var project = NewProject("Paged Project");
        db.Users.Add(user);
        db.Projects.Add(project);
        await db.SaveChangesAsync();

        // Spans page boundaries: TeamReportsPageSize * 2 + 1 rows needs exactly 3 pages.
        // Each LoadForUsersAsync call must do exactly one Skip/Take — paging across pages
        // happens by the caller issuing separate HTTP requests, never by looping
        // inside this one method/call.
        var rowCount = (Constants.API.Analytics.TeamReportsPageSize * 2) + 1;
        var now = DateTime.UtcNow;
        var tasks = Enumerable.Range(0, rowCount)
            .Select(i => new TrackedTask
            {
                TaskId = Guid.NewGuid().ToString(),
                UserId = user.Id,
                ProjectId = project.ProjectId,
                Details = $"Row {i}",
                // Same StartDate for every row forces the TaskId tiebreaker to carry
                // ordering across pages — this is what makes paging stable.
                StartDate = now,
                Duration = TimeSpan.FromMinutes(1)
            })
            .ToList();

        const int insertChunkSize = 1_000;
        foreach (var chunk in tasks.Chunk(insertChunkSize))
        {
            db.TrackedTasks.AddRange(chunk);
            await db.SaveChangesAsync();
        }

        try
        {
            var page1 = await TrackedTaskRangeQuery.LoadForUsersAsync(
                db, new List<string> { user.Id }, now.AddDays(-1), now.AddDays(1), pageNumber: 1);
            var page2 = await TrackedTaskRangeQuery.LoadForUsersAsync(
                db, new List<string> { user.Id }, now.AddDays(-1), now.AddDays(1), pageNumber: 2);
            var page3 = await TrackedTaskRangeQuery.LoadForUsersAsync(
                db, new List<string> { user.Id }, now.AddDays(-1), now.AddDays(1), pageNumber: 3);

            Assert.Equal(Constants.API.Analytics.TeamReportsPageSize, page1.Count);
            Assert.Equal(Constants.API.Analytics.TeamReportsPageSize, page2.Count);
            Assert.Single(page3);

            // Simulates the client's HasNext-driven loop: pages concatenated must equal the
            // full, correct, untruncated result — no row skipped or duplicated at a boundary.
            var combined = page1.Concat(page2).Concat(page3).ToList();
            Assert.Equal(rowCount, combined.Count);
            Assert.Equal(
                tasks.Select(t => t.TaskId).OrderBy(id => id),
                combined.Select(t => t.TaskId).OrderBy(id => id));
            Assert.Equal(combined.Count, combined.Select(t => t.TaskId).Distinct().Count());
        }
        finally
        {
            foreach (var chunk in tasks.Chunk(insertChunkSize))
            {
                db.TrackedTasks.RemoveRange(chunk);
                await db.SaveChangesAsync();
            }

            db.Projects.Remove(project);
            db.Users.Remove(user);
            await db.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task LoadForUsersAsync_with_empty_userIds_returns_empty_without_hitting_sql()
    {
        var result = await TrackedTaskRangeQuery.LoadForUsersAsync(null!, new List<string>(), null, null);
        Assert.Empty(result);
    }

    [Fact]
    public async Task CountForUsersAsync_with_empty_userIds_returns_zero_without_hitting_sql()
    {
        var result = await TrackedTaskRangeQuery.CountForUsersAsync(null!, new List<string>(), null, null);
        Assert.Equal(0, result);
    }

    /// <summary>
    /// CountForUsersAsync and LoadForUsersAsync must agree on row count for the same filter
    /// — they used to build the WHERE clause independently (now via a shared FilterForUsers
    /// helper) and could silently drift. The progress total and the paged rows it
    /// describes must always match.
    /// </summary>
    [SqlServerFact]
    public async Task CountForUsersAsync_matches_LoadForUsersAsync_row_count_for_the_same_filter()
    {
        await using var db = IntegrationTestConnection.NewContext();

        var user = NewUser("reports-user-count");
        var matchingProject = NewProject("Counted Project");
        var otherProject = NewProject("Uncounted Project");
        db.Users.Add(user);
        db.Projects.AddRange(matchingProject, otherProject);
        await db.SaveChangesAsync();

        var now = DateTime.UtcNow;
        var matchingTasks = Enumerable.Range(0, 3)
            .Select(i => new TrackedTask
            {
                TaskId = Guid.NewGuid().ToString(),
                UserId = user.Id,
                ProjectId = matchingProject.ProjectId,
                Details = $"Matching {i}",
                StartDate = now,
                Duration = TimeSpan.FromHours(1)
            })
            .ToList();
        var otherTask = new TrackedTask
        {
            TaskId = Guid.NewGuid().ToString(),
            UserId = user.Id,
            ProjectId = otherProject.ProjectId,
            Details = "Different project",
            StartDate = now,
            Duration = TimeSpan.FromHours(1)
        };
        db.TrackedTasks.AddRange(matchingTasks.Append(otherTask));
        await db.SaveChangesAsync();

        try
        {
            var loadedAll = await TrackedTaskRangeQuery.LoadForUsersAsync(
                db, new List<string> { user.Id }, now.AddDays(-1), now.AddDays(1));
            var countedAll = await TrackedTaskRangeQuery.CountForUsersAsync(
                db, new List<string> { user.Id }, now.AddDays(-1), now.AddDays(1));
            Assert.Equal(loadedAll.Count, countedAll);

            var loadedFiltered = await TrackedTaskRangeQuery.LoadForUsersAsync(
                db, new List<string> { user.Id }, now.AddDays(-1), now.AddDays(1), matchingProject.ProjectId);
            var countedFiltered = await TrackedTaskRangeQuery.CountForUsersAsync(
                db, new List<string> { user.Id }, now.AddDays(-1), now.AddDays(1), matchingProject.ProjectId);
            Assert.Equal(loadedFiltered.Count, countedFiltered);
            Assert.Equal(matchingTasks.Count, countedFiltered);
        }
        finally
        {
            db.TrackedTasks.RemoveRange(matchingTasks.Append(otherTask));
            db.Projects.RemoveRange(matchingProject, otherProject);
            db.Users.Remove(user);
            await db.SaveChangesAsync();
        }
    }
}
