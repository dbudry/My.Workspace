using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using My.Client.Pages.Tyme;
using My.Shared.Constants;
using My.Shared.Dtos.Analytics;
using My.Shared.Dtos.Paging;
using My.Shared.Dtos.TrackedTask;
using Xunit;

namespace My.Tests.Components
{
    /// <summary>
    /// Covers the client-side half of the HTTP pagination: Reports.razor.cs's
    /// LoadAllTeamReportPagesAsync must loop GetTeamReports calls until HasNext is false,
    /// accumulate every page into one untruncated result, and never expose a partial page
    /// mid-loop. Exercises the private method directly via reflection rather than rendering
    /// the full page — Reports.OnInitializedAsync pulls in several other API calls
    /// (manageable employees, user settings, …) that have nothing to do with this loop, and
    /// no other page in this repo is tested via a full bUnit render for that reason.
    /// </summary>
    public class ReportsTeamReportPagingTests
    {
        private static readonly MethodInfo LoadAllPagesMethod = typeof(Reports)
            .GetMethod("LoadAllTeamReportPagesAsync", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("Reports.LoadAllTeamReportPagesAsync not found — rename?");

        private static readonly FieldInfo ClientField = typeof(Reports)
            .GetField("client", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new InvalidOperationException("Reports.client not found — rename?");

        private static readonly FieldInfo DateFromField = typeof(Reports)
            .GetField("dateFrom", BindingFlags.NonPublic | BindingFlags.Instance)!;

        private static readonly FieldInfo DateToField = typeof(Reports)
            .GetField("dateTo", BindingFlags.NonPublic | BindingFlags.Instance)!;

        private static readonly FieldInfo SelectedUserIdsField = typeof(Reports)
            .GetField("selectedUserIds", BindingFlags.NonPublic | BindingFlags.Instance)!;

        private static readonly FieldInfo IsLoadingField = typeof(Reports)
            .GetField("isLoading", BindingFlags.NonPublic | BindingFlags.Instance)!;

        private static readonly FieldInfo LoadedTotalCountField = typeof(Reports)
            .GetField("loadedTotalCount", BindingFlags.NonPublic | BindingFlags.Instance)!;

        private static Reports NewReports(HttpMessageHandler handler, DateTime from, DateTime to)
        {
            var reports = (Reports)Activator.CreateInstance(typeof(Reports))!;
            ClientField.SetValue(reports, new HttpClient(handler) { BaseAddress = new Uri("https://test.local/") });
            DateFromField.SetValue(reports, (DateTime?)from);
            DateToField.SetValue(reports, (DateTime?)to);
            SelectedUserIdsField.SetValue(reports, new HashSet<string> { "user-1" });
            return reports;
        }

        private static Task<List<TrackedTaskDto>> InvokeLoadAllPagesAsync(Reports reports) =>
            (Task<List<TrackedTaskDto>>)LoadAllPagesMethod.Invoke(reports, new object[] { CancellationToken.None })!;

        private static List<TrackedTaskDto> StubItems(int count) =>
            Enumerable.Range(0, count)
                .Select(i => new TrackedTaskDto { TaskId = $"task-{Guid.NewGuid():N}-{i}", UserId = "user-1" })
                .ToList();

        [Fact]
        public async Task Loops_until_HasNext_is_false_and_returns_every_page_concatenated()
        {
            var pageSize = Constants.API.Analytics.TeamReportsPageSize;
            var pages = new List<PagedResponse<TrackedTaskDto>>
            {
                new() { Items = StubItems(pageSize), PageSize = pageSize, CurrentPage = 1, HasNext = true },
                new() { Items = StubItems(pageSize), PageSize = pageSize, CurrentPage = 2, HasNext = true },
                new() { Items = StubItems(37), PageSize = pageSize, CurrentPage = 3, HasNext = false }
            };

            var handler = new SequencedPageHandler(pages, () => false);
            var reports = NewReports(handler, new DateTime(2023, 1, 1), new DateTime(2026, 1, 1));
            // isLoading is an instance field — bind the capture once the instance exists.
            handler.IsLoadingDuringCall = () => (bool)IsLoadingField.GetValue(reports)!;

            IsLoadingField.SetValue(reports, true);
            var result = await InvokeLoadAllPagesAsync(reports);
            IsLoadingField.SetValue(reports, false);

            Assert.Equal(3, handler.RequestedPageNumbers.Count);
            Assert.Equal(new[] { 1, 2, 3 }, handler.RequestedPageNumbers);
            Assert.Equal(pageSize * 2 + 37, result.Count);

            // Every page request happened while the caller's isLoading flag was still true —
            // nothing downstream could have rendered a partial result mid-loop.
            Assert.All(handler.IsLoadingAtEachCall, Assert.True);
            Assert.False((bool)IsLoadingField.GetValue(reports)!);
        }

        [Fact]
        public async Task Stops_after_one_call_when_the_first_page_is_partial()
        {
            var pageSize = Constants.API.Analytics.TeamReportsPageSize;
            var pages = new List<PagedResponse<TrackedTaskDto>>
            {
                new() { Items = StubItems(12), PageSize = pageSize, CurrentPage = 1, HasNext = false }
            };

            var handler = new SequencedPageHandler(pages, () => true);
            var reports = NewReports(handler, new DateTime(2023, 1, 1), new DateTime(2023, 1, 31));

            var result = await InvokeLoadAllPagesAsync(reports);

            Assert.Equal(1, handler.RequestCount);
            Assert.Equal(new[] { 1 }, handler.RequestedPageNumbers);
            Assert.Equal(12, result.Count);
        }

        [Fact]
        public async Task Fetches_total_count_up_front_before_any_page_request()
        {
            var pageSize = Constants.API.Analytics.TeamReportsPageSize;
            var pages = new List<PagedResponse<TrackedTaskDto>>
            {
                new() { Items = StubItems(12), PageSize = pageSize, CurrentPage = 1, HasNext = false }
            };

            var handler = new SequencedPageHandler(pages, () => true) { TotalCountToServe = 3109 };
            var reports = NewReports(handler, new DateTime(2023, 1, 1), new DateTime(2023, 1, 31));

            await InvokeLoadAllPagesAsync(reports);

            Assert.Equal(1, handler.CountRequestCount);
            Assert.Equal(3109, (int)LoadedTotalCountField.GetValue(reports)!);
        }

        /// <summary>Serves queued <see cref="PagedResponse{T}"/> pages in order; records each request's PageNumber.</summary>
        private sealed class SequencedPageHandler : HttpMessageHandler
        {
            private readonly List<PagedResponse<TrackedTaskDto>> _pages;
            private int _index;

            public int TotalCountToServe { get; set; }
            public int CountRequestCount { get; private set; }

            public List<int> RequestedPageNumbers { get; } = new();
            public List<bool> IsLoadingAtEachCall { get; } = new();
            public int RequestCount => RequestedPageNumbers.Count;
            public Func<bool> IsLoadingDuringCall { get; set; }

            public SequencedPageHandler(List<PagedResponse<TrackedTaskDto>> pages, Func<bool> isLoadingDuringCall)
            {
                _pages = pages;
                IsLoadingDuringCall = isLoadingDuringCall;
            }

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request, CancellationToken cancellationToken)
            {
                // The up-front count call (progress UI) hits a different route and
                // isn't part of the page sequence under test here.
                if (request.RequestUri!.AbsolutePath.EndsWith("/count", StringComparison.OrdinalIgnoreCase))
                {
                    CountRequestCount++;
                    var countBody = JsonSerializer.Serialize(new TeamReportsCountDto { TotalCount = TotalCountToServe });
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(countBody, System.Text.Encoding.UTF8, "application/json")
                    });
                }

                var pageNumber = ParsePageNumber(request.RequestUri!.Query);
                RequestedPageNumbers.Add(pageNumber);
                IsLoadingAtEachCall.Add(IsLoadingDuringCall());

                if (_index >= _pages.Count)
                    throw new InvalidOperationException(
                        $"Unexpected extra request for PageNumber={pageNumber} — loop did not stop at HasNext=false.");

                var body = JsonSerializer.Serialize(_pages[_index]);
                _index++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json")
                });
            }

            private static int ParsePageNumber(string query)
            {
                foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = pair.Split('=', 2);
                    if (parts.Length == 2
                        && string.Equals(Uri.UnescapeDataString(parts[0]), "PageNumber", StringComparison.OrdinalIgnoreCase)
                        && int.TryParse(Uri.UnescapeDataString(parts[1]), out var value))
                        return value;
                }

                return 1;
            }
        }
    }
}
