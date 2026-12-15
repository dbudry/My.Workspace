using Microsoft.EntityFrameworkCore;
using My.DAL.Models;
using My.Shared.Constants;
using My.Shared.Dtos.Crm;
using My.Shared.Dtos.Paging;
using Xunit;
using static My.Tests.Integration.EndpointHarness;

namespace My.Tests.Integration;

/// <summary>
/// Tests in this collection share global CRM settings (pick lists, the billing override switch), so they run
/// one at a time. The class that owns the collection name only exists to declare it.
/// </summary>
[CollectionDefinition(Name)]
public sealed class CrmEndToEndCollection
{
    public const string Name = "CRM end to end (shared settings)";
}

/// <summary>
/// A throwaway CRM workspace for one test: users at each CRM role, an account with contacts, the seeded
/// stages, and helpers that call the real endpoints. Everything it created is removed on dispose.
/// </summary>
public sealed class CrmWorld : IAsyncDisposable
{
    private readonly List<string> potentialIds = new();
    private readonly List<string> organizationIds = new();
    private readonly Dictionary<string, string?> originalSettings = new();

    public EndpointHarness Harness { get; } = new();
    public TestUser Manager { get; private set; } = null!;
    public TestUser Editor { get; private set; } = null!;
    public TestUser Reader { get; private set; } = null!;
    public TestUser Analyst { get; private set; } = null!;
    public CrmStage Lead { get; private set; } = null!;
    public CrmStage Proposal { get; private set; } = null!;
    public CrmStage ClosedWon { get; private set; } = null!;
    public CrmStage ClosedLost { get; private set; } = null!;
    public CrmStage Billable { get; private set; } = null!;
    public Organization Account { get; private set; } = null!;
    public Contact PrimaryContact { get; private set; } = null!;

    private CrmWorld() { }

    public static async Task<CrmWorld> CreateAsync()
    {
        var world = new CrmWorld();
        world.Manager = await world.Harness.CreateUserAsync("Mandy Manager", Constants.Roles.Manager);
        world.Editor = await world.Harness.CreateUserAsync("Eddie Editor", Constants.Roles.Editor);
        world.Reader = await world.Harness.CreateUserAsync("Rita Reader", Constants.Roles.User);
        world.Analyst = await world.Harness.CreateUserAsync("Ana Analyst", Constants.Roles.Analyst);

        await using var db = world.Harness.NewDb();
        var stages = await db.CrmStages.AsNoTracking().ToListAsync();
        CrmStage Named(string name) => stages.Single(stage => stage.Name == name);
        world.Lead = Named("Lead");
        world.Proposal = Named("Proposal");
        world.ClosedWon = Named("Closed Won");
        world.ClosedLost = Named("Closed Lost");
        world.Billable = Named("Billable");

        world.Account = await world.AddOrganizationAsync("Sample Org " + Guid.NewGuid().ToString("N")[..6]);
        world.PrimaryContact = await world.AddContactAsync(world.Account, "Pat Primary", "pat.primary@example.com", "Decision Maker");
        return world;
    }

    public async Task<Organization> AddOrganizationAsync(string name)
    {
        await using var db = Harness.NewDb();
        var organization = new Organization { OrganizationId = Guid.NewGuid().ToString(), Name = name, IsActive = true };
        db.Organizations.Add(organization);
        await db.SaveChangesAsync();
        organizationIds.Add(organization.OrganizationId);
        return organization;
    }

    public async Task<Contact> AddContactAsync(Organization organization, string name, string? email = null, string? contactType = null)
    {
        await using var db = Harness.NewDb();
        var contact = new Contact
        {
            ContactId = Guid.NewGuid().ToString(),
            Name = name,
            Email = email,
            ContactType = contactType,
            OrganizationId = organization.OrganizationId
        };
        db.Contacts.Add(contact);
        await db.SaveChangesAsync();
        return contact;
    }

    public async Task<PotentialDetailDto> CreatePotentialAsync(
        TestUser user, string name, Action<CreatePotentialDto>? configure = null, string? stageId = null)
    {
        var dto = new CreatePotentialDto
        {
            Name = name + " " + Guid.NewGuid().ToString("N")[..4],
            CrmStageId = stageId ?? Lead.CrmStageId,
            Probability = Lead.DefaultProbability,
            OrganizationId = Account.OrganizationId,
            ContactId = PrimaryContact.ContactId
        };
        configure?.Invoke(dto);
        var result = await Harness.CrmAsync("CreateCrmPotential", user, "POST", "/api/crmpotentials", dto);
        var created = result.As<PotentialDetailDto>();
        potentialIds.Add(created.PotentialId);
        return created;
    }

    public Task<EndpointResult> MoveAsync(TestUser? user, string potentialId, string stageId, string? lostReason = null) =>
        Harness.CrmAsync("MoveCrmPotentialStage", user, "POST", $"/api/crmpotentials/{potentialId}/stage",
            new MovePotentialStageDto { CrmStageId = stageId, LostReason = lostReason }, potentialId);

    public Task<EndpointResult> PostAsync(TestUser user, string potentialId, CreateCrmDiscussionDto dto) =>
        Harness.CrmAsync("CreateCrmDiscussion", user, "POST", $"/api/crmpotentials/{potentialId}/discussions", dto, potentialId);

    public async Task<PotentialDetailDto> GetAsync(TestUser user, string potentialId) =>
        (await Harness.CrmAsync("GetCrmPotential", user, "GET", $"/api/crmpotentials/{potentialId}", null, potentialId)).As<PotentialDetailDto>();

    /// <summary>The list endpoint with a large page, for a CRM filter query such as <c>mine=true&amp;stale=true</c>.</summary>
    public async Task<List<PotentialListItemDto>> ListAsync(TestUser user, string query = "", int pageSize = 100)
    {
        var result = await Harness.CrmAsync("GetCrmPotentials", user, "GET",
            $"/api/crmpotentials?PageNumber=1&PageSize={pageSize}" + (query.Length > 0 ? "&" + query : ""));
        return result.As<PagedResponse<PotentialListItemDto>>().Items.ToList();
    }


    /// <summary>Sets a global app setting for this test. The original value (or its absence) is restored on dispose.</summary>
    public async Task SetSettingAsync(string key, string value)
    {
        await using var db = Harness.NewDb();
        var existing = await db.AppSettings.FirstOrDefaultAsync(setting => setting.Key == key);
        if (!originalSettings.ContainsKey(key))
            originalSettings[key] = existing?.Value;
        if (existing == null)
            db.AppSettings.Add(new AppSetting { Key = key, Value = value });
        else
            existing.Value = value;
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Stands in for an upload: Google Drive is not reachable here, so the document row is written directly
    /// (the upload endpoint itself needs a connected Drive and is not exercised).
    /// </summary>
    public async Task AddBillingDocumentAsync(string potentialId, string kind)
    {
        await using var db = Harness.NewDb();
        var profile = await db.BillingProfiles.SingleAsync(p => p.PotentialId == potentialId);
        db.BillingDocuments.Add(new BillingDocument
        {
            BillingDocumentId = Guid.NewGuid().ToString(),
            BillingProfileId = profile.BillingProfileId,
            Kind = kind,
            OriginalFileName = kind + ".pdf",
            MimeType = "application/pdf",
            DriveFileId = "test-" + Guid.NewGuid().ToString("N"),
            UploadedByUserId = Manager.Id,
            UploadedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    public Task<EndpointResult> SaveBillingAsync(TestUser? user, string potentialId, My.Shared.Dtos.Billing.SaveBillingProfileDto dto) =>
        Harness.CrmAsync("SaveCrmBilling", user, "PUT", $"/api/crmpotentials/{potentialId}/billing", dto, potentialId);

    public async Task<My.Shared.Dtos.Billing.BillingDto> GetBillingAsync(TestUser user, string potentialId) =>
        (await Harness.CrmAsync("GetCrmBilling", user, "GET", $"/api/crmpotentials/{potentialId}/billing", null, potentialId))
            .As<My.Shared.Dtos.Billing.BillingDto>();

    /// <summary>Takes a Closed Won potential all the way to "ready for billing": details plus both documents.</summary>
    public async Task MakeReadyAsync(string potentialId)
    {
        var saved = await SaveBillingAsync(Editor, potentialId, new My.Shared.Dtos.Billing.SaveBillingProfileDto
        {
            PoNumber = "PO-1001",
            InvoicingMethod = "Postal mail",
            BillableContactName = "Billie Payer",
            BillableContactEmail = "billie.payer@example.com"
        });
        if (saved.Status != 200) throw new InvalidOperationException("Billing details were not saved: " + saved);
        await AddBillingDocumentAsync(potentialId, My.Shared.Rules.BillingReadinessRules.KindAgreement);
        await AddBillingDocumentAsync(potentialId, My.Shared.Rules.BillingReadinessRules.KindPurchaseOrder);
    }

    /// <summary>Remember a potential that a test made some other way, so it is removed too.</summary>
    public void Track(string potentialId) => potentialIds.Add(potentialId);

    public async ValueTask DisposeAsync()
    {
        await using (var db = Harness.NewDb())
        {
            var profileIds = await db.BillingProfiles.Where(p => potentialIds.Contains(p.PotentialId)).Select(p => p.BillingProfileId).ToListAsync();
            if (profileIds.Count > 0)
                await db.BillingProfiles.Where(p => profileIds.Contains(p.BillingProfileId)).ExecuteDeleteAsync();
            await db.Potentials.Where(p => potentialIds.Contains(p.PotentialId)).ExecuteDeleteAsync();
            await db.Contacts.Where(c => c.OrganizationId != null && organizationIds.Contains(c.OrganizationId)).ExecuteDeleteAsync();
            await db.Departments.Where(d => organizationIds.Contains(d.OrganizationId)).ExecuteDeleteAsync();
            await db.Organizations.Where(o => organizationIds.Contains(o.OrganizationId)).ExecuteDeleteAsync();
        }
        if (originalSettings.Count > 0)
        {
            await using var db = Harness.NewDb();
            foreach (var (key, original) in originalSettings)
            {
                if (original == null)
                    await db.AppSettings.Where(s => s.Key == key).ExecuteDeleteAsync();
                else
                    await db.AppSettings.Where(s => s.Key == key).ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, original));
            }
        }
        await Harness.DisposeAsync();
    }
}
