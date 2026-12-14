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
        bool staleOnly = false)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var path = ListQueryUrlBuilder.Build(
            Constants.API.Crm.Potentials,
            query,
            ("stage", stage),
            ("organizationId", organizationId),
            ("mine", mineOnly ? "true" : null),
            ("stale", staleOnly ? "true" : null));
        var response = await client.GetAsync(path);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<PagedResponse<PotentialListItemDto>>();
    }

    /// <summary>
    /// Every potential that matches, read page by page. The list and the board filter, sort and total
    /// in the browser, so they need the whole set, not the first page. Null when any page request fails,
    /// or when the set does not end within <see cref="MaxPages"/> pages, so a partial list is never
    /// shown or exported as if it were complete.
    /// </summary>
    public async Task<List<PotentialListItemDto>?> ListAllAsync(
        string? search,
        bool includeArchived,
        string? stage = null,
        bool mineOnly = false,
        bool staleOnly = false)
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
                staleOnly: staleOnly);
            if (response == null)
                return null;
            all.AddRange(response.Items ?? []);
            if (!response.HasNext)
                return all;
        }

        return null;
    }

    /// <summary>10,000 rows at the max page size. Far more than this CRM has, so hitting it means something is wrong.</summary>
    public const int MaxPages = 200;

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

    public async Task<List<CrmNotifyUserDto>?> NotifyUsersAsync()
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        var response = await client.GetAsync(Constants.API.Crm.NotifyUsers);
        if (!response.IsSuccessStatusCode)
            return null;
        return await response.Content.ReadFromJsonAsync<List<CrmNotifyUserDto>>();
    }

    public Task<HttpResponseMessage> SaveNotifyUsersAsync(IEnumerable<string> userIds)
    {
        var client = clientFactory.CreateClient(Constants.API.ClientName);
        return client.PutAsJsonAsync(Constants.API.Crm.NotifyUsers, new SaveCrmNotifyUsersDto
        {
            UserIds = userIds.ToList()
        });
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
