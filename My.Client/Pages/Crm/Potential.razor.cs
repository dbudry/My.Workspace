using System.Net.Http.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;
using MudBlazor;
using My.Client.Components.Crm;
using My.Client.Extensions;
using My.Client.Services;
using My.Shared.Constants;
using My.Shared.Dtos.Contact;
using My.Shared.Dtos.Crm;
using My.Shared.Rules;

namespace My.Client.Pages.Crm;

public partial class Potential
{
    private const string NewContactChoice = "__new__";

    [Parameter] public string? PotentialId { get; set; }

    [Inject] private CrmService Crm { get; set; } = null!;
    [Inject] private ISnackbar Snackbar { get; set; } = null!;
    [Inject] private IDialogService DialogService { get; set; } = null!;
    [Inject] private NavigationManager Navigation { get; set; } = null!;
    [Inject] private IHttpClientFactory ClientFactory { get; set; } = null!;
    [Inject] private IJSRuntime Js { get; set; } = null!;
    [Inject] private AppSettingsCache AppSettings { get; set; } = null!;
    [CascadingParameter] private Task<AuthenticationState> AuthStateTask { get; set; } = null!;

    private bool IsNew => string.IsNullOrEmpty(PotentialId) || PotentialId == "new";

    /// <summary>The id whose data is on screen. Null until a saved potential has been loaded.</summary>
    private string? loadedPotentialId;

    /// <summary>Where "Back" returns to: the CRM screen (Pipeline, Board, Dashboard widget) the user opened this potential from.</summary>
    private string backTarget = CrmPotentialBackRules.Default;

    /// <summary>An archived potential is read-only until a Manager restores it. The server enforces the same.</summary>
    private bool canEdit => hasEditRole && !isArchived;

    /// <summary>Editing a contact's own record needs Organizations Editor, not just CRM Editor.</summary>
    private bool canEditContact => canEdit && canEditContactRole;

    /// <summary>The contact the saved potential has. Only that contact can be edited from this page.</summary>
    private string? savedContactId;

    /// <summary>Actual close only applies to a closed stage. The server clears it on an open one.</summary>
    private bool IsClosedStage =>
        CrmStageRules.IsClosed(stages.FirstOrDefault(item => item.CrmStageId == stageId)?.Outcome);
    private bool loading = true;
    private bool saving;
    private bool hasEditRole;
    private bool canEditContactRole;
    private bool canPost;
    private bool canManage;
    private bool isFollowing;
    private bool followBusy;
    private bool isArchived;
    private string name = "";
    private string? description;
    private string? stageId;
    private int probability;
    private decimal? amount;
    private decimal? expectedRevenue;
    private bool expectedRevenueIsManual;
    private bool expectedRevenueResetUnsaved;
    private bool autoCalculateEnabled = true;
    private DateTime? expectedClose;
    private DateTime? actualClose;
    private string? source;
    private string? lostReason;
    private List<string> sources = new();
    private List<string> lostReasons = new();
    private string? ownerUserId;
    private string? ownerName;
    private List<CrmUserDto> crmUsers = new();

    /// <summary>
    /// Users who can own a potential, plus the current owner. An imported owner may have no CRM role, and
    /// without an entry for them the dropdown would show their raw id.
    /// </summary>
    private IEnumerable<CrmUserDto> OwnerChoices =>
        string.IsNullOrEmpty(ownerUserId) || crmUsers.Any(user => user.UserId == ownerUserId)
            ? crmUsers
            : crmUsers.Prepend(new CrmUserDto { UserId = ownerUserId, Name = string.IsNullOrWhiteSpace(ownerName) ? ownerUserId : ownerName });
    private string? nextAction;
    private DateTime? nextActionDue;
    private string? organizationId;
    private string? organizationName;
    private string? departmentId;
    private string? accountName;
    private string? contactChoice;
    private List<string> additionalContactIds = new();

    /// <summary>The account's contacts other than the main one, for the Additional contacts picker.</summary>
    private IReadOnlyList<(string Key, string Text)> AdditionalContactOptions =>
        contacts.Where(contact => contact.ContactId != contactChoice)
            .Select(contact => (contact.ContactId, contact.Name))
            .ToList();

    // The picker reports "all picked" as null. Keep the full list so the order and ids stay explicit.
    private void OnAdditionalContactsChanged(IReadOnlyCollection<string>? keys) =>
        additionalContactIds = keys == null ? AdditionalContactOptions.Select(option => option.Key).ToList() : keys.ToList();
    private string relationshipType = "";
    private string newRelationshipType = CrmRelationshipTypeRules.DecisionMaker;
    private string newContactName = "";
    private string newContactType = "";
    private string newContactTitle = "";
    private string newContactPhone = "";
    private string newContactEmail = "";
    private bool editingContact;
    private bool savingContact;
    private string editContactName = "";
    private string editContactType = "";
    private string editContactTitle = "";
    private string editContactPhone = "";
    private string editContactEmail = "";
    private string? createdByName;
    private string? modifiedByName;
    private string createdLabel = "";
    private string modifiedLabel = "";
    private string statusBody = "";
    private DateTime? statusDate = DateTime.Today;
    private string? statusStageId;
    private string? savedStageId;
    private string discussionMessage = "";
    private bool discussionNeedsAttention;
    private List<string> discussionMentionIds = new();
    private MentionTextArea? discussionMentionTextArea;
    private string? replyToDiscussionId;
    private string? ReplyToAuthorName => discussions.FirstOrDefault(d => d.CrmDiscussionId == replyToDiscussionId)?.AuthorName;
    private List<CrmStageDto> stages = new();
    private List<CrmRelationshipTypeDto> relationshipTypes = new();
    private IReadOnlyList<string> contactTypes = ContactTypeRules.DefaultTypes;
    private List<ContactDto> contacts = new();
    private List<PotentialStatusDto> statuses = new();
    private string? statusStageFilter;
    private bool statusNewestFirst = true;

    /// <summary>Statuses for the right-hand panel, grouped by stage: every stage unless a stage chip is picked.</summary>
    private List<(string StageId, string StageName, List<PotentialStatusDto> Items)> PanelStatusGroups =>
        CrmStatusRules.GroupByStage(
            string.IsNullOrEmpty(statusStageFilter) ? statuses : statuses.Where(s => s.CrmStageId == statusStageFilter),
            stages.Select(stage => stage.CrmStageId).ToList(),
            statusNewestFirst);

    private string StageColor(string stageId) =>
        CrmStageColorRules.Resolve(stages.FirstOrDefault(stage => stage.CrmStageId == stageId)?.ColorHex);

    private List<(string StageId, string StageName, int Count)> StatusStageCounts => CrmStatusRules.StageCounts(statuses);

    private string statusFilterStageName =>
        stages.FirstOrDefault(stage => stage.CrmStageId == statusStageFilter)?.Name ?? "this stage";

    private string CurrentStageName => stages.FirstOrDefault(stage => stage.CrmStageId == stageId)?.Name ?? "the current stage";

    private async Task ShowStatusHistoryAsync()
    {
        var parameters = new DialogParameters<CrmStatusHistoryDialog> { { dialog => dialog.Statuses, statuses } };
        await DialogService.ShowAsync<CrmStatusHistoryDialog>(
            "Status history", parameters, new DialogOptions { MaxWidth = MaxWidth.Medium, FullWidth = true });
    }
    private List<PotentialStageChangeDto> stageChanges = new();
    private DateTimeOffset? createdAt;
    private List<CrmDiscussionDto> discussions = new();
    private List<CrmAttachmentDto> attachments = new();
    private readonly List<UploadCrmAttachmentDto> pendingFiles = new();

    private string Accept => string.Join(",", CrmAttachmentRules.AllowedExtensions);

    protected override async Task OnInitializedAsync()
    {
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(Navigation.Uri).Query);
        backTarget = CrmPotentialBackRules.Resolve(query["from"]);

        var user = (await AuthStateTask).User;
        hasEditRole = Constants.Roles.HasScopedAccess(user, Constants.Scopes.Crm, Constants.Roles.Editor);
        canEditContactRole = CrmContactRules.CanEdit(user);
        canPost = Constants.Roles.HasScopedAccess(user, Constants.Scopes.Crm, Constants.Roles.User);
        canManage = Constants.Roles.HasScopedAccess(user, Constants.Scopes.Crm, Constants.Roles.Manager);
        contactTypes = await ContactTypeOptions.GetAsync(AppSettings);
        newContactType = ContactTypeOptions.DefaultForNew(contactTypes);
        stages = await Crm.StagesAsync() ?? new();
        sources = await Crm.PickListAsync(Constants.API.Crm.Sources) ?? new();
        lostReasons = await Crm.PickListAsync(Constants.API.Crm.LostReasons) ?? new();
        autoCalculateEnabled = await Crm.AutoCalculateExpectedRevenueAsync();
        if (canPost && !IsNew)
            crmUsers = await Crm.CrmUsersAsync() ?? new();
        relationshipTypes = await Crm.RelationshipTypesAsync() ?? new();
        if (relationshipTypes.Count > 0
            && relationshipTypes.All(type => !string.Equals(type.Name, newRelationshipType, StringComparison.OrdinalIgnoreCase)))
        {
            newRelationshipType = relationshipTypes[0].Name;
        }

        if (IsNew)
        {
            var first = stages.FirstOrDefault();
            if (first != null)
            {
                stageId = first.CrmStageId;
                probability = first.DefaultProbability;
                statusStageId = first.CrmStageId;
            }

            RecalculateExpectedRevenueIfAuto();
            loading = false;
            return;
        }

        loadedPotentialId = PotentialId;
        await LoadAsync();
    }

    /// <summary>
    /// Saving a new potential navigates from /crm/potential/new to /crm/potential/{id}. The router keeps this
    /// same component instance, so OnInitializedAsync does not run again. Load the saved potential here.
    /// </summary>
    protected override async Task OnParametersSetAsync()
    {
        if (IsNew || PotentialId == loadedPotentialId)
            return;

        loadedPotentialId = PotentialId;
        if (canPost && crmUsers.Count == 0)
            crmUsers = await Crm.CrmUsersAsync() ?? new();
        await LoadAsync();
    }

    private void RecalculateExpectedRevenueIfAuto()
    {
        if (CrmExpectedRevenueRules.ShouldAutoCalculate(autoCalculateEnabled, expectedRevenueIsManual))
            expectedRevenue = CrmStageRules.ExpectedRevenue(amount, probability);
    }

    private void OnProbabilityChanged(int value)
    {
        probability = value;
        RecalculateExpectedRevenueIfAuto();
    }

    private void OnAmountChanged(decimal? value)
    {
        amount = value;
        RecalculateExpectedRevenueIfAuto();
    }

    /// <summary>What Forecast Amount is when nobody overrides it: Deal Amount x Probability.</summary>
    private decimal AutoExpectedRevenue => CrmStageRules.ExpectedRevenue(amount, probability);

    private void OnExpectedRevenueChanged(decimal? value)
    {
        expectedRevenue = value;
        expectedRevenueResetUnsaved = false;
        // Only a number that differs from the auto value is an override. A field that just
        // committed the value it already had must not flip the potential to manual.
        if (!expectedRevenueIsManual && value != AutoExpectedRevenue)
        {
            expectedRevenueIsManual = true;
            Snackbar.Add("Forecast Amount is now manually set and won't auto-update from Deal Amount or Probability.", Severity.Info);
        }
    }

    /// <summary>Back to auto. Always recomputes, whatever the module's auto-calculate setting, and needs Save to stick.</summary>
    private void ResetExpectedRevenueToAuto()
    {
        expectedRevenueIsManual = false;
        expectedRevenue = AutoExpectedRevenue;
        expectedRevenueResetUnsaved = true;
    }

    private string ExpectedRevenueHelper =>
        expectedRevenueResetUnsaved
            ? "Auto-calculated. Save to keep it."
            : expectedRevenueIsManual
                ? $"Manually set. Auto would be {AutoExpectedRevenue:C}."
                : "Deal Amount x Probability";

    private async Task LoadAsync()
    {
        loading = true;
        try
        {
            var detail = await Crm.GetAsync(PotentialId!);
            if (detail == null)
            {
                Snackbar.Add("Couldn't load that potential.", Severity.Error);
                return;
            }

            name = detail.Name;
            description = detail.Description;
            stageId = detail.CrmStageId;
            savedStageId = detail.CrmStageId;
            probability = detail.Probability;
            amount = detail.Amount;
            expectedRevenue = CrmStageRules.EffectiveForecast(detail.Amount, detail.Probability, detail.ExpectedRevenue);
            expectedRevenueIsManual = detail.ExpectedRevenueIsManual;
            expectedRevenueResetUnsaved = false;
            expectedClose = detail.ExpectedCloseDate;
            actualClose = detail.ActualCloseDate;
            nextAction = detail.NextAction;
            nextActionDue = detail.NextActionDue;
            source = detail.Source;
            lostReason = detail.LostReason;
            ownerUserId = detail.OwnerUserId;
            ownerName = detail.OwnerName;
            organizationId = detail.OrganizationId;
            organizationName = detail.OrganizationName;
            departmentId = detail.DepartmentId;
            accountName = detail.AccountName ?? detail.OrganizationName;
            contactChoice = detail.ContactId;
            additionalContactIds = detail.AdditionalContacts.Select(contact => contact.ContactId).ToList();
            savedContactId = detail.ContactId;
            relationshipType = detail.RelationshipType ?? "";
            isArchived = detail.IsArchived;
            isFollowing = detail.IsFollowing;
            createdByName = detail.CreatedByName;
            modifiedByName = detail.ModifiedByName;
            createdLabel = detail.CreatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
            modifiedLabel = detail.UpdatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
            createdAt = detail.CreatedAt;
            stageChanges = detail.StageChanges;
            statuses = detail.Statuses;
            discussions = detail.Discussions;
            attachments = detail.Attachments;
            if (discussions.Count > 0)
                _ = Crm.MarkMentionsViewedAsync(PotentialId!);
            statusStageId = detail.CrmStageId;
            statusStageFilter = detail.CrmStageId;
            if (!string.IsNullOrEmpty(organizationId))
                await LoadContactsAsync();
        }
        finally
        {
            loading = false;
        }
    }

    private void GoBack() => Navigation.NavigateTo(backTarget);

    private IReadOnlyList<CrmActivityItem> ActivityItems =>
        CrmActivityRules.Build(createdAt, createdByName, stageChanges, statuses, discussions, attachments);

    private static Color ActivityColor(string kind) => kind switch
    {
        CrmActivityRules.StageChange => Color.Primary,
        CrmActivityRules.Discussion => Color.Info,
        CrmActivityRules.Attachment => Color.Secondary,
        CrmActivityRules.Created => Color.Success,
        _ => Color.Default
    };

    private bool IsLostStage =>
        string.Equals(stages.FirstOrDefault(item => item.CrmStageId == stageId)?.Outcome, CrmStageRules.ClosedLost, StringComparison.Ordinal);

    private Task OnStageChanged(string? value)
    {
        if (value == stageId)
            return Task.CompletedTask;
        stageId = value;
        statusStageId = value;
        statusStageFilter = value;
        var stage = stages.FirstOrDefault(item => item.CrmStageId == value);
        if (stage != null)
        {
            probability = stage.DefaultProbability;
            RecalculateExpectedRevenueIfAuto();
        }
        if (!CrmStageRules.IsClosed(stage?.Outcome))
            actualClose = null;
        return Task.CompletedTask;
    }

    private async Task OnOrganizationChanged(string? value)
    {
        if (organizationId == value)
            return;
        organizationId = value;
        contactChoice = null;
        relationshipType = "";
        contacts.Clear();
        additionalContactIds.Clear();
        if (string.IsNullOrEmpty(value))
            return;
        await LoadContactsAsync();
        var maker = contacts.FirstOrDefault(contact =>
            string.Equals(contact.RelationshipType, CrmRelationshipTypeRules.DecisionMaker, StringComparison.OrdinalIgnoreCase));
        if (maker != null)
        {
            contactChoice = maker.ContactId;
            relationshipType = maker.RelationshipType ?? "";
        }
    }

    private Task OnContactChanged(string? value)
    {
        editingContact = false;
        contactChoice = value;
        additionalContactIds.RemoveAll(id => id == value);
        if (value == NewContactChoice || string.IsNullOrEmpty(value))
        {
            relationshipType = "";
            return Task.CompletedTask;
        }

        var contact = contacts.FirstOrDefault(item => item.ContactId == value);
        relationshipType = contact?.RelationshipType ?? "";
        return Task.CompletedTask;
    }

    private void OnRelationshipChanged(string? value)
    {
        relationshipType = value ?? "";
        var contact = contacts.FirstOrDefault(item => item.ContactId == contactChoice);
        if (contact != null)
            contact.RelationshipType = string.IsNullOrEmpty(relationshipType) ? null : relationshipType;
    }

    private void StartEditContact()
    {
        var contact = contacts.FirstOrDefault(item => item.ContactId == contactChoice);
        if (contact == null)
            return;
        editContactName = contact.Name;
        editContactType = contact.ContactType ?? ContactTypeOptions.DefaultForNew(contactTypes);
        editContactTitle = contact.Title ?? "";
        editContactPhone = contact.PhoneNumber ?? "";
        editContactEmail = contact.Email ?? "";
        editingContact = true;
    }

    private void CancelEditContact() => editingContact = false;

    private async Task SaveContactAsync()
    {
        if (string.IsNullOrWhiteSpace(editContactName))
        {
            Snackbar.Add("Contact name is required.", Severity.Warning);
            return;
        }

        savingContact = true;
        try
        {
            var response = await Crm.UpdateContactAsync(new UpdateContactDto
            {
                ContactId = contactChoice!,
                Name = editContactName.Trim(),
                Title = editContactTitle,
                PhoneNumber = editContactPhone,
                Email = editContactEmail,
                ContactType = editContactType,
                RelationshipType = string.IsNullOrEmpty(relationshipType) ? null : relationshipType
            });
            if (!response.IsSuccessStatusCode)
            {
                var body = await response.Content.ReadAsStringAsync();
                Snackbar.Add(ApiErrorBodyRules.Format(body, "Couldn't save the contact."), Severity.Error);
                return;
            }

            var saved = await response.Content.ReadFromJsonAsync<ContactDto>();
            var index = contacts.FindIndex(item => item.ContactId == contactChoice);
            if (saved != null && index >= 0)
                contacts[index] = saved;
            editingContact = false;
            Snackbar.Add("Contact saved.", Severity.Success);
        }
        catch (Exception ex)
        {
            Snackbar.AddApiError(ex, "Couldn't save the contact.");
        }
        finally
        {
            savingContact = false;
        }
    }

    private async Task LoadContactsAsync()
    {
        var client = ClientFactory.CreateClient(Constants.API.ClientName);
        var response = await client.GetAsync($"{Constants.API.Contact.Get}?organizationId={organizationId}");
        if (!response.IsSuccessStatusCode)
            return;
        contacts = await response.Content.ReadFromJsonAsync<List<ContactDto>>() ?? new();
    }

    private void OnOrganizationNameChanged(string? value) => organizationName = value;

    private async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            Snackbar.Add("Potential name is required.", Severity.Warning);
            return;
        }

        if (string.IsNullOrEmpty(stageId))
        {
            Snackbar.Add("Stage is required.", Severity.Warning);
            return;
        }

        if (IsLostStage && string.IsNullOrWhiteSpace(lostReason))
        {
            Snackbar.Add("Choose a lost reason before closing a potential as lost.", Severity.Warning);
            return;
        }

        if (!string.IsNullOrEmpty(organizationId) && string.IsNullOrEmpty(contactChoice))
        {
            Snackbar.Add("Contact is required.", Severity.Warning);
            return;
        }

        if (contactChoice == NewContactChoice && string.IsNullOrWhiteSpace(newContactName))
        {
            Snackbar.Add("New contact name is required.", Severity.Warning);
            return;
        }

        saving = true;
        try
        {
            var savedContactId = await ResolveContactIdAsync();
            if (!string.IsNullOrEmpty(organizationId) && string.IsNullOrEmpty(savedContactId))
                return;

            string? sentRelationship = null;
            if (!string.IsNullOrEmpty(savedContactId))
                sentRelationship = contactChoice == NewContactChoice ? newRelationshipType : relationshipType;

            HttpResponseMessage response;
            if (IsNew)
            {
                response = await Crm.CreateAsync(new CreatePotentialDto
                {
                    Name = name.Trim(),
                    Description = description,
                    CrmStageId = stageId,
                    Probability = probability,
                    Amount = amount,
                    ExpectedRevenue = expectedRevenue,
                    ExpectedRevenueIsManual = expectedRevenueIsManual,
                    ExpectedCloseDate = expectedClose,
                    ActualCloseDate = actualClose,
                    NextAction = nextAction,
                    NextActionDue = nextActionDue,
                    Source = source,
                    LostReason = IsLostStage ? lostReason : null,
                    OrganizationId = organizationId,
                    DepartmentId = string.IsNullOrEmpty(organizationId) ? null : departmentId,
                    ContactId = savedContactId,
                    AdditionalContactIds = string.IsNullOrEmpty(savedContactId)
                        ? new List<string>()
                        : additionalContactIds.Where(id => id != savedContactId).ToList(),
                    RelationshipType = sentRelationship
                });
            }
            else
            {
                response = await Crm.UpdateAsync(new UpdatePotentialDto
                {
                    PotentialId = PotentialId!,
                    OwnerUserId = ownerUserId,
                    Name = name.Trim(),
                    Description = description,
                    CrmStageId = stageId,
                    Probability = probability,
                    Amount = amount,
                    ExpectedRevenue = expectedRevenue,
                    ExpectedRevenueIsManual = expectedRevenueIsManual,
                    ExpectedCloseDate = expectedClose,
                    ActualCloseDate = actualClose,
                    NextAction = nextAction,
                    NextActionDue = nextActionDue,
                    Source = source,
                    LostReason = IsLostStage ? lostReason : null,
                    OrganizationId = organizationId,
                    DepartmentId = string.IsNullOrEmpty(organizationId) ? null : departmentId,
                    ContactId = savedContactId,
                    AdditionalContactIds = string.IsNullOrEmpty(savedContactId)
                        ? new List<string>()
                        : additionalContactIds.Where(id => id != savedContactId).ToList(),
                    RelationshipType = sentRelationship
                });
            }

            if (!response.IsSuccessStatusCode)
            {
                Snackbar.Add(await ReadMessage(response, "Couldn't save the potential."), Severity.Error);
                return;
            }

            var saved = await response.Content.ReadFromJsonAsync<PotentialDetailDto>();
            Snackbar.Add("Potential saved.", Severity.Success);
            if (!string.IsNullOrWhiteSpace(saved?.EmailWarning))
                Snackbar.Add("Saved, but one or more notification emails could not be sent.", Severity.Warning);
            if (IsNew && saved != null)
            {
                await UploadPendingFilesAsync(saved.PotentialId);
                Navigation.NavigateTo($"crm/potential/{saved.PotentialId}?from={Uri.EscapeDataString(backTarget)}");
                return;
            }

            if (saved != null)
                ApplyDetail(saved);
        }
        catch (Exception ex)
        {
            Snackbar.AddApiError(ex, "Couldn't save the potential.");
        }
        finally
        {
            saving = false;
        }
    }

    private async Task UploadPendingFilesAsync(string potentialId)
    {
        var failed = new List<string>();
        foreach (var upload in pendingFiles.ToList())
        {
            try
            {
                upload.CrmStageId = stageId;
                var response = await Crm.UploadAttachmentAsync(potentialId, upload);
                if (!response.IsSuccessStatusCode)
                    failed.Add(upload.FileName);
            }
            catch (Exception)
            {
                failed.Add(upload.FileName);
            }
        }

        pendingFiles.Clear();
        if (failed.Count > 0)
            Snackbar.Add($"Potential saved. These files did not upload, add them again: {string.Join(", ", failed)}", Severity.Warning);
    }

    private void ApplyDetail(PotentialDetailDto detail)
    {
        savedStageId = detail.CrmStageId;
        createdAt = detail.CreatedAt;
        stageChanges = detail.StageChanges;
        source = detail.Source;
        lostReason = detail.LostReason;
        ownerUserId = detail.OwnerUserId;
        ownerName = detail.OwnerName;
        actualClose = detail.ActualCloseDate;
        savedContactId = detail.ContactId;
        additionalContactIds = detail.AdditionalContacts.Select(contact => contact.ContactId).ToList();
        probability = detail.Probability;
        amount = detail.Amount;
        expectedRevenue = CrmStageRules.EffectiveForecast(detail.Amount, detail.Probability, detail.ExpectedRevenue);
        expectedRevenueIsManual = detail.ExpectedRevenueIsManual;
        expectedRevenueResetUnsaved = false;
        relationshipType = detail.RelationshipType ?? relationshipType;
        createdLabel = detail.CreatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
        modifiedLabel = detail.UpdatedAt.LocalDateTime.ToString("yyyy-MM-dd HH:mm");
        createdByName = detail.CreatedByName;
        modifiedByName = detail.ModifiedByName;
        isArchived = detail.IsArchived;
    }

    private async Task<string?> ResolveContactIdAsync()
    {
        if (string.IsNullOrEmpty(organizationId) || contactChoice != NewContactChoice)
            return string.IsNullOrEmpty(contactChoice) ? null : contactChoice;

        var response = await Crm.CreateContactAsync(new CreateContactDto
        {
            Name = newContactName.Trim(),
            ContactType = newContactType,
            RelationshipType = string.IsNullOrWhiteSpace(newRelationshipType)
                ? CrmRelationshipTypeRules.DecisionMaker
                : newRelationshipType,
            Title = string.IsNullOrWhiteSpace(newContactTitle) ? null : newContactTitle.Trim(),
            PhoneNumber = string.IsNullOrWhiteSpace(newContactPhone) ? null : newContactPhone.Trim(),
            Email = string.IsNullOrWhiteSpace(newContactEmail) ? null : newContactEmail.Trim(),
            OrganizationId = organizationId
        });
        if (!response.IsSuccessStatusCode)
        {
            Snackbar.Add(await ReadMessage(response, "Couldn't save the new contact."), Severity.Error);
            return null;
        }

        var created = await response.Content.ReadFromJsonAsync<ContactDto>();
        if (created == null)
            return null;
        contacts.Add(created);
        contactChoice = created.ContactId;
        relationshipType = created.RelationshipType ?? newRelationshipType;
        newContactName = "";
        return created.ContactId;
    }

    private async Task ArchiveAsync()
    {
        if (IsNew) return;
        saving = true;
        try
        {
            var response = await Crm.ArchiveAsync(PotentialId!, !isArchived);
            if (!response.IsSuccessStatusCode)
            {
                Snackbar.Add(await ReadMessage(response, "Couldn't update the archive flag."), Severity.Error);
                return;
            }

            isArchived = !isArchived;
            Snackbar.Add(isArchived ? "Potential archived." : "Potential restored.", Severity.Success);
        }
        catch (Exception ex)
        {
            Snackbar.AddApiError(ex, "Couldn't update the archive flag.");
        }
        finally
        {
            saving = false;
        }
    }

    private async Task ToggleFollowAsync()
    {
        if (IsNew) return;
        followBusy = true;
        try
        {
            var next = !isFollowing;
            var response = await Crm.SetFollowAsync(PotentialId!, next);
            if (!response.IsSuccessStatusCode)
            {
                Snackbar.Add(await ReadMessage(response, "Couldn't update follow status."), Severity.Error);
                return;
            }

            isFollowing = next;
        }
        catch (Exception ex)
        {
            Snackbar.AddApiError(ex, "Couldn't update follow status.");
        }
        finally
        {
            followBusy = false;
        }
    }

    private async Task DeleteAsync()
    {
        if (IsNew) return;
        var confirmed = await DialogService.ShowMessageBoxAsync(
            "Confirm Delete",
            $"Delete potential \"{name}\"?",
            yesText: "Delete",
            cancelText: "Cancel");
        if (confirmed != true)
            return;

        saving = true;
        try
        {
            var response = await Crm.DeleteAsync(PotentialId!);
            if (!response.IsSuccessStatusCode)
            {
                Snackbar.Add(await ReadMessage(response, "Couldn't delete the potential."), Severity.Error);
                return;
            }

            Navigation.NavigateTo(backTarget);
        }
        catch (Exception ex)
        {
            Snackbar.AddApiError(ex, "Couldn't delete the potential.");
        }
        finally
        {
            saving = false;
        }
    }

    private async Task AddStatusAsync()
    {
        if (IsNew || string.IsNullOrWhiteSpace(statusBody) || statusDate == null || string.IsNullOrEmpty(statusStageId))
        {
            Snackbar.Add("Status, date, and stage are required.", Severity.Warning);
            return;
        }

        saving = true;
        try
        {
            var response = await Crm.CreateStatusAsync(PotentialId!, new CreatePotentialStatusDto
            {
                Body = statusBody.Trim(),
                StatusDate = statusDate.Value,
                CrmStageId = statusStageId
            });
            if (!response.IsSuccessStatusCode)
            {
                Snackbar.Add(await ReadMessage(response, "Couldn't add the status."), Severity.Error);
                return;
            }

            var created = await response.Content.ReadFromJsonAsync<PotentialStatusDto>();
            if (created != null)
                statuses.Insert(0, created);
            statusBody = "";
            statusDate = DateTime.Today;
        }
        catch (Exception ex)
        {
            Snackbar.AddApiError(ex, "Couldn't add the status.");
        }
        finally
        {
            saving = false;
        }
    }

    private async Task AddDiscussionAsync()
    {
        if (IsNew || string.IsNullOrWhiteSpace(discussionMessage))
        {
            Snackbar.Add("Discussion is required.", Severity.Warning);
            return;
        }

        if (!string.Equals(savedStageId, stageId, StringComparison.Ordinal))
        {
            Snackbar.Add("Save this potential before posting on the new stage.", Severity.Warning);
            return;
        }

        saving = true;
        try
        {
            var response = await Crm.CreateDiscussionAsync(PotentialId!, new CreateCrmDiscussionDto
            {
                Message = discussionMessage.Trim(),
                ParentCrmDiscussionId = replyToDiscussionId,
                NeedsAttention = discussionNeedsAttention,
                MentionedUserIds = discussionMentionIds
            });
            if (!response.IsSuccessStatusCode)
            {
                Snackbar.Add(await ReadMessage(response, "Couldn't post the discussion."), Severity.Error);
                return;
            }

            var created = await response.Content.ReadFromJsonAsync<CrmDiscussionDto>();
            if (created != null)
            {
                if (created.ParentCrmDiscussionId != null)
                    discussions.Add(created);
                else
                    discussions.Insert(0, created);
                if (!string.IsNullOrWhiteSpace(created.EmailWarning))
                    Snackbar.Add(created.EmailWarning, Severity.Warning);
            }

            discussionMessage = "";
            discussionNeedsAttention = false;
            discussionMentionIds = new();
            if (discussionMentionTextArea != null)
                await discussionMentionTextArea.ClearAsync();
            replyToDiscussionId = null;
        }
        catch (Exception ex)
        {
            Snackbar.AddApiError(ex, "Couldn't post the discussion.");
        }
        finally
        {
            saving = false;
        }
    }

    private void StartReply(string discussionId)
    {
        replyToDiscussionId = discussionId;
    }

    private void CancelReply()
    {
        replyToDiscussionId = null;
    }

    private const int MaxAttachmentFilesPerSelection = 20;

    private async Task OnFileAsync(InputFileChangeEventArgs args)
    {
        saving = true;
        try
        {
            IReadOnlyList<IBrowserFile> files;
            try
            {
                files = args.GetMultipleFiles(MaxAttachmentFilesPerSelection);
            }
            catch (InvalidOperationException)
            {
                Snackbar.Add($"You can attach up to {MaxAttachmentFilesPerSelection} files at a time.", Severity.Warning);
                return;
            }
            foreach (var file in files)
                await UploadOneFileAsync(file);
        }
        finally
        {
            saving = false;
        }
    }

    private async Task UploadOneFileAsync(IBrowserFile file)
    {
        if (!CrmAttachmentRules.TryValidate(file.Name, (int)Math.Min(file.Size, int.MaxValue), out var error))
        {
            Snackbar.Add($"{file.Name}: {error ?? "That file can't be attached."}", Severity.Warning);
            return;
        }

        try
        {
            await using var stream = file.OpenReadStream(CrmAttachmentRules.MaxBytes);
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer);
            var upload = new UploadCrmAttachmentDto
            {
                FileName = file.Name,
                MimeType = file.ContentType,
                ContentBase64 = Convert.ToBase64String(buffer.ToArray()),
                CrmStageId = stageId
            };
            if (IsNew)
            {
                pendingFiles.Add(upload);
                return;
            }

            var response = await Crm.UploadAttachmentAsync(PotentialId!, upload);
            if (!response.IsSuccessStatusCode)
            {
                Snackbar.Add(await ReadMessage(response, $"Couldn't upload {file.Name}."), Severity.Error);
                return;
            }

            var created = await response.Content.ReadFromJsonAsync<CrmAttachmentDto>();
            if (created != null)
                attachments.Insert(0, created);
        }
        catch (Exception ex)
        {
            Snackbar.AddApiError(ex, $"Couldn't upload {file.Name}.");
        }
    }

    private async Task MoveFileAsync(CrmAttachmentDto file, string? stage)
    {
        if (string.IsNullOrEmpty(stage) || stage == file.CrmStageId || IsNew)
            return;
        var response = await Crm.MoveAttachmentAsync(PotentialId!, file.CrmAttachmentId, stage);
        if (!response.IsSuccessStatusCode)
        {
            Snackbar.Add(await ReadMessage(response, "Couldn't move the file."), Severity.Error);
            return;
        }

        var updated = await response.Content.ReadFromJsonAsync<CrmAttachmentDto>();
        if (updated == null)
            return;
        var index = attachments.FindIndex(item => item.CrmAttachmentId == file.CrmAttachmentId);
        if (index >= 0)
            attachments[index] = updated;
    }

    private async Task DeleteFileAsync(CrmAttachmentDto file)
    {
        if (IsNew) return;
        var confirmed = await DialogService.ShowMessageBoxAsync(
            "Confirm Delete",
            $"Delete \"{file.OriginalFileName}\"?",
            yesText: "Delete",
            cancelText: "Cancel");
        if (confirmed != true)
            return;
        var response = await Crm.DeleteAttachmentAsync(PotentialId!, file.CrmAttachmentId);
        if (!response.IsSuccessStatusCode)
        {
            Snackbar.Add(await ReadMessage(response, "Couldn't delete the file."), Severity.Error);
            return;
        }

        attachments.RemoveAll(item => item.CrmAttachmentId == file.CrmAttachmentId);
    }

    private async Task DownloadAsync(CrmAttachmentDto file)
    {
        if (IsNew) return;
        try
        {
            var content = await Crm.DownloadAttachmentAsync(PotentialId!, file.CrmAttachmentId);
            if (content == null)
            {
                Snackbar.Add("Couldn't download the file.", Severity.Error);
                return;
            }

            await Js.InvokeVoidAsync("fileSave.download", content.ContentBase64, content.MimeType, content.FileName);
        }
        catch (Exception ex)
        {
            Snackbar.AddApiError(ex, "Couldn't download the file.");
        }
    }

    private static async Task<string> ReadMessage(HttpResponseMessage response, string fallback)
    {
        var body = await response.Content.ReadAsStringAsync();
        return ApiErrorBodyRules.Format(body, fallback);
    }

    private IEnumerable<PotentialStatusDto> StageStatuses =>
        statuses.Where(item => item.CrmStageId == stageId);

    private IEnumerable<CrmDiscussionDto> StageDiscussions =>
        discussions.Where(item => item.CrmStageId == stageId && item.ParentCrmDiscussionId == null);

    private List<CrmDiscussionDto> RepliesTo(string discussionId) =>
        discussions.Where(item => item.ParentCrmDiscussionId == discussionId)
            .OrderBy(item => item.CreatedAt)
            .ToList();

    private IEnumerable<CrmAttachmentDto> StageAttachments =>
        attachments.Where(item => item.CrmStageId == stageId);
}
