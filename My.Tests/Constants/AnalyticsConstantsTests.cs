using My.Shared.Constants;
using Xunit;

namespace My.Tests.ConstantsTests;

/// <summary>
/// Covers the team-reports paging fix: Reports' "team reports" URL must carry ProjectId through to
/// the server so filtering happens in SQL instead of after the full payload downloads.
/// </summary>
public class AnalyticsConstantsTests
{
    [Fact]
    public void ConstructUrlForTeamReports_without_projectId_omits_the_param()
    {
        var url = Constants.API.Analytics.ConstructUrlForTeamReports(
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 31), new[] { "user-1" });

        Assert.DoesNotContain("ProjectId", url);
    }

    [Fact]
    public void ConstructUrlForTeamReports_with_projectId_appends_it()
    {
        var url = Constants.API.Analytics.ConstructUrlForTeamReports(
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 31), new[] { "user-1", "user-2" }, "project-abc");

        Assert.Contains("UserIds=user-1,user-2", url);
        Assert.Contains("ProjectId=project-abc", url);
    }

    [Fact]
    public void ConstructUrlForTeamReports_with_projectId_and_no_userIds_still_appends_it()
    {
        var url = Constants.API.Analytics.ConstructUrlForTeamReports(
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 31), null, "project-abc");

        Assert.DoesNotContain("UserIds=", url);
        Assert.Contains("ProjectId=project-abc", url);
    }

    [Fact]
    public void ConstructUrlForTeamReports_with_default_pageNumber_omits_the_param()
    {
        var url = Constants.API.Analytics.ConstructUrlForTeamReports(
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 31), new[] { "user-1" });

        Assert.DoesNotContain("PageNumber", url);
    }

    [Fact]
    public void ConstructUrlForTeamReports_with_pageNumber_2_appends_it()
    {
        var url = Constants.API.Analytics.ConstructUrlForTeamReports(
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 31), new[] { "user-1" }, pageNumber: 2);

        Assert.Contains("PageNumber=2", url);
    }
}
