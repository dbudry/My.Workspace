using My.Shared.Rules;
using System.Net.Http.Json;
using My.Shared.Constants;
using My.Shared.Dtos.Contact;
using My.Shared.Dtos.Crm;
using My.Shared.Dtos.Paging;
using My.Shared.Helpers;

namespace My.Client.Services;

public class CrmService
{
    private readonly IHttpClientFactory clientFactory;

    public CrmService(IHttpClientFactory clientFactory)
    {
        this.clientFactory = clientFactory;
    }

    public async Task<PagedResponse<PotentialListItemDto>?> ListAsync(
        ListQueryParameters query,
        string? stage = null,
        string? organizationId = null,
        bool mineOnly = false,
        bool staleOnly = false,
        bool followingOnly = false)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var path = ListQueryUrlBuilder.Build(
            Constants.API.Crm.Potentials,
            query,
            ("stage", stage),
            ("organizationId", organizationId),
            ("mine", mineOnly ? "true" : null),
            ("stale", staleOnly ? "true" : null),
            ("following", followingOnly ? "true" : null));
        var response = await client.GetAsync(path);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<PagedResponse<PotentialListItemDto>>();
    }

    /// <summary>10,000 rows at the max page size. Far more than this CRM has, so hitting it means something is wrong.</summary>
    public const int MaxPages = 200;

    /// <summary>
    /// Every potential that matches, read page by page. The list and the board filter, sort and total
    /// in the browser, so they need the whole set, not the first page. <see cref="CrmListLoadResult.Items"/>
    /// is null when any page request fails, or when the set does not end within <see cref="MaxPages"/>
    /// pages, so a partial list is never shown or exported as if it were complete; a caller tells the
    /// two failures apart with <see cref="CrmListLoadResult.TooManyRows"/>, since a retry cannot fix the second.
    /// </summary>
    public async Task<CrmListLoadResult> ListAllAsync(
        string? search,
        bool includeArchived,
        string? stage = null,
        bool mineOnly = false,
        bool staleOnly = false,
        bool followingOnly = false)
    {
        var all = new List<PotentialListItemDto>();
        for (var page = 1; page <= MaxPages; page++)
        {
            var response = await ListAsync(
                new ListQueryParameters
                {
                    PageNumber = page,
                    PageSize = ListQueryParameters.MaxPageSize,
                    Search = search,
                    IncludeArchived = includeArchived
                },
                stage,
                mineOnly: mineOnly,
                staleOnly: staleOnly,
                followingOnly: followingOnly);
            if (response == null)
                return new CrmListLoadResult(null, TooManyRows: false);
            all.AddRange(response.Items ?? []);
            if (!response.HasNext)
                return new CrmListLoadResult(all, TooManyRows: false);
        }

        return new CrmListLoadResult(null, TooManyRows: true);
    }

    public async Task<List<PotentialListItemDto>?> FollowingAsync()
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var response = await client.GetAsync(Constants.API.Crm.Following);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<List<PotentialListItemDto>>();
    }

    public async Task<PotentialDetailDto?> GetAsync(string potentialId)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var response = await client.GetAsync($"{Constants.API.Crm.Potentials}/{potentialId}");
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<PotentialDetailDto>();
    }

    public Task<HttpResponseMessage> CreateAsync(CreatePotentialDto dto)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PostAsJsonAsync(Constants.API.Crm.Potentials, dto);
    }

    public Task<HttpResponseMessage> UpdateAsync(UpdatePotentialDto dto)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PutAsJsonAsync(Constants.API.Crm.Potentials, dto);
    }

    public Task<HttpResponseMessage> ArchiveAsync(string potentialId, bool isArchived)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PostAsJsonAsync(
            $"{Constants.API.Crm.Potentials}/{potentialId}/archive",
            new SetPotentialArchivedDto { IsArchived = isArchived });
    }

    public Task<HttpResponseMessage> DeleteAsync(string potentialId)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.DeleteAsync($"{Constants.API.Crm.Potentials}/{potentialId}");
    }

    public Task<HttpResponseMessage> SetNextActionAsync(string potentialId, SetNextActionDto dto)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PostAsJsonAsync($"{Constants.API.Crm.Potentials}/{potentialId}/next-action", dto);
    }

    public Task<HttpResponseMessage> SetFollowAsync(string potentialId, bool isFollowing)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PutAsJsonAsync($"{Constants.API.Crm.Potentials}/{potentialId}/follow", new SetCrmFollowDto { IsFollowing = isFollowing });
    }

    public Task<HttpResponseMessage> BulkUpdateAsync(BulkUpdatePotentialsDto dto)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PostAsJsonAsync(Constants.API.Crm.PotentialsBulk, dto);
    }

    public Task<HttpResponseMessage> UpdateContactAsync(UpdateContactDto dto)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PutAsJsonAsync(Constants.API.Crm.Contacts, dto);
    }

    public Task<HttpResponseMessage> CreateContactAsync(CreateContactDto dto)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PostAsJsonAsync(Constants.API.Crm.Contacts, dto);
    }

    public async Task<List<CrmStageDto>?> StagesAsync()
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var response = await client.GetAsync(Constants.API.Crm.Stages);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<List<CrmStageDto>>();
    }

    public Task<HttpResponseMessage> CreateStageAsync(CreateCrmStageDto dto)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PostAsJsonAsync(Constants.API.Crm.Stages, dto);
    }

    public Task<HttpResponseMessage> UpdateStageAsync(UpdateCrmStageDto dto)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PutAsJsonAsync(Constants.API.Crm.Stages, dto);
    }

    public Task<HttpResponseMessage> DeleteStageAsync(string stageId)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.DeleteAsync($"{Constants.API.Crm.Stages}/{stageId}");
    }

    public Task<HttpResponseMessage> ReorderStagesAsync(IReadOnlyList<string> stageIds)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PostAsJsonAsync($"{Constants.API.Crm.Stages}/reorder", new ReorderCrmStagesDto
        {
            StageIds = stageIds.ToList()
        });
    }

    public async Task<List<CrmRelationshipTypeDto>?> RelationshipTypesAsync()
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var response = await client.GetAsync(Constants.API.Crm.RelationshipTypes);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<List<CrmRelationshipTypeDto>>();
    }

    public Task<HttpResponseMessage> SaveRelationshipTypesAsync(IReadOnlyList<CrmRelationshipTypeDto> types)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PutAsJsonAsync(Constants.API.Crm.RelationshipTypes, new SaveCrmRelationshipTypesDto
        {
            Types = types.ToList()
        });
    }

    public Task<HttpResponseMessage> MoveStageAsync(string potentialId, MovePotentialStageDto dto)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PostAsJsonAsync($"{Constants.API.Crm.Potentials}/{potentialId}/stage", dto);
    }

    /// <summary>Reads a name-only list: Constants.API.Crm.LostReasons or Constants.API.Crm.Sources.</summary>
    public async Task<List<string>?> PickListAsync(string route)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var response = await client.GetAsync(route);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<List<string>>();
    }

    public Task<HttpResponseMessage> SavePickListAsync(string route, IEnumerable<string> items)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PutAsJsonAsync(route, new SaveCrmPickListDto { Items = items.ToList() });
    }

    public async Task<List<CrmUserDto>?> CrmUsersAsync()
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var response = await client.GetAsync(Constants.API.Crm.Users);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<List<CrmUserDto>>();
    }

    public async Task<CrmFollowSettingsDto?> FollowSettingsAsync()
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var response = await client.GetAsync(Constants.API.Crm.FollowSettings);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<CrmFollowSettingsDto>();
    }

    public async Task<int> StaleDaysAsync()
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var response = await client.GetAsync(Constants.API.Crm.StaleDays);
        if (!response.IsSuccessStatusCode)
            return CrmStaleRules.DefaultDays;
        var dto = await response.Content.ReadFromJsonAsync<CrmStaleSettingsDto>();
        return dto?.Days ?? CrmStaleRules.DefaultDays;
    }

    public Task<HttpResponseMessage> SaveStaleDaysAsync(int days)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PutAsJsonAsync(Constants.API.Crm.StaleDays, new CrmStaleSettingsDto { Days = days });
    }

    public async Task<bool> AutoCalculateExpectedRevenueAsync()
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var response = await client.GetAsync(Constants.API.Crm.AutoCalculate);
        if (!response.IsSuccessStatusCode)
            return true;
        var dto = await response.Content.ReadFromJsonAsync<CrmAutoCalculateSettingsDto>();
        return dto?.Enabled ?? true;
    }

    public Task<HttpResponseMessage> SaveAutoCalculateExpectedRevenueAsync(bool enabled)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PutAsJsonAsync(Constants.API.Crm.AutoCalculate, new CrmAutoCalculateSettingsDto { Enabled = enabled });
    }

    public async Task<CrmDashboardDto?> DashboardAsync()
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        // The browser's calendar day, so "overdue" on the dashboard matches the list and the board.
        var response = await client.GetAsync($"{Constants.API.Crm.Dashboard}?today={DateTime.Today:yyyy-MM-dd}");
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<CrmDashboardDto>();
    }

    public async Task<PagedResponse<CrmReportRowDto>?> ReportAsync(
        ListQueryParameters query,
        string? stage,
        DateTime? from,
        DateTime? to)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var path = ListQueryUrlBuilder.Build(
            Constants.API.Crm.Report,
            query,
            ("stage", stage),
            ("from", from?.ToString("yyyy-MM-dd")),
            ("to", to?.ToString("yyyy-MM-dd")));
        var response = await client.GetAsync(path);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<PagedResponse<CrmReportRowDto>>();
    }

    /// <summary>Every report row that matches, read page by page, for CSV export. See <see cref="ListAllAsync"/>.</summary>
    public async Task<CrmReportLoadResult> ReportAllAsync(string? search, string? stage, DateTime? from, DateTime? to)
    {
        var all = new List<CrmReportRowDto>();
        for (var page = 1; page <= MaxPages; page++)
        {
            var response = await ReportAsync(
                new ListQueryParameters { PageNumber = page, PageSize = ListQueryParameters.MaxPageSize, Search = search },
                stage, from, to);
            if (response == null)
                return new CrmReportLoadResult(null, TooManyRows: false);
            all.AddRange(response.Items ?? []);
            if (!response.HasNext)
                return new CrmReportLoadResult(all, TooManyRows: false);
        }

        return new CrmReportLoadResult(null, TooManyRows: true);
    }

    /// <summary>
    /// The Report grid as a colored Excel or PDF file (a CSV can't carry color, so this hits the
    /// server instead — see <see cref="My.Shared.Rules.CrmCsvRules.ReportCells"/> for the shared
    /// column set all three export formats use).
    /// </summary>
    public async Task<CrmReportFileExportResult> ReportExportAsync(
        string format, bool highlightRows, string? search, string? stage, DateTime? from, DateTime? to)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var parts = new List<string> { $"format={Uri.EscapeDataString(format)}" };
        if (highlightRows) parts.Add("highlight=true");
        if (!string.IsNullOrWhiteSpace(search)) parts.Add($"search={Uri.EscapeDataString(search.Trim())}");
        if (!string.IsNullOrWhiteSpace(stage)) parts.Add($"stage={Uri.EscapeDataString(stage)}");
        if (from != null) parts.Add($"from={from:yyyy-MM-dd}");
        if (to != null) parts.Add($"to={to:yyyy-MM-dd}");

        using var response = await client.GetAsync($"{Constants.API.Crm.ReportExport}?{string.Join('&', parts)}");
        if (response.StatusCode == System.Net.HttpStatusCode.BadRequest)
            return new CrmReportFileExportResult(null, (await response.Content.ReadAsStringAsync()).Trim('"'));

        response.EnsureSuccessStatusCode();
        return new CrmReportFileExportResult(await response.Content.ReadAsByteArrayAsync(), null);
    }

    public Task<HttpResponseMessage> CreateStatusAsync(string potentialId, CreatePotentialStatusDto dto)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PostAsJsonAsync($"{Constants.API.Crm.Potentials}/{potentialId}/statuses", dto);
    }

    public Task<HttpResponseMessage> CreateDiscussionAsync(string potentialId, CreateCrmDiscussionDto dto)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PostAsJsonAsync($"{Constants.API.Crm.Potentials}/{potentialId}/discussions", dto);
    }

    public Task<HttpResponseMessage> MarkMentionsViewedAsync(string potentialId)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PutAsJsonAsync<object?>($"{Constants.API.Crm.Potentials}/{potentialId}/discussions/mentions/viewed", null);
    }

    public Task<HttpResponseMessage> UploadAttachmentAsync(string potentialId, UploadCrmAttachmentDto dto)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PostAsJsonAsync($"{Constants.API.Crm.Potentials}/{potentialId}/attachments", dto);
    }

    public Task<HttpResponseMessage> MoveAttachmentAsync(string potentialId, string attachmentId, string stageId)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PutAsJsonAsync(
            $"{Constants.API.Crm.Potentials}/{potentialId}/attachments/{attachmentId}/stage",
            new MoveCrmAttachmentStageDto { CrmStageId = stageId });
    }

    public Task<HttpResponseMessage> DeleteAttachmentAsync(string potentialId, string attachmentId)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.DeleteAsync($"{Constants.API.Crm.Potentials}/{potentialId}/attachments/{attachmentId}");
    }

    public async Task<CrmAttachmentContentDto?> DownloadAttachmentAsync(string potentialId, string attachmentId)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var response = await client.GetAsync($"{Constants.API.Crm.Potentials}/{potentialId}/attachments/{attachmentId}");
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<CrmAttachmentContentDto>();
    }
}

/// <summary>
/// Null <paramref name="Items"/> is a failed load; <paramref name="TooManyRows"/> tells the caller
/// whether retrying could help (false) or the set itself is too large to load this way (true).
/// </summary>
public sealed record CrmListLoadResult(List<PotentialListItemDto>? Items, bool TooManyRows);

/// <summary>Same contract as <see cref="CrmListLoadResult"/>, for the CRM Report's CSV export.</summary>
public sealed record CrmReportLoadResult(List<CrmReportRowDto>? Items, bool TooManyRows);

/// <summary>Null <paramref name="Bytes"/> is a failed export; <paramref name="Error"/> is the server's own message.</summary>
public sealed record CrmReportFileExportResult(byte[]? Bytes, string? Error);
