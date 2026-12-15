using Microsoft.EntityFrameworkCore;
using My.DAL.Models;
using My.Shared.Constants;
using My.Shared.Dtos.Billing;
using My.Shared.Dtos.Crm;
using My.Shared.Dtos.Paging;
using My.Shared.Rules;
using Xunit;

namespace My.Tests.Integration;

/// <summary>
/// The billing, contacts, department and close-date behaviour described in Help → CRM ("Billing, contacts
/// and close dates") and docs/initiatives/billing.md, run through the real endpoints on a real SQL Server.
/// Document uploads go to Google Drive, which is not reachable here, so documents are written as rows.
/// </summary>
[Collection(CrmEndToEndCollection.Name)]
public class CrmBillingEndToEndTests
{
    private static SaveBillingProfileDto FullDetails() => new()
    {
        PoNumber = "PO-77",
        InvoicingMethod = "Postal mail",
        BillableContactName = "Billie Payer",
        BillableContactEmail = "billie.payer@example.com",
        BillableContactPhone = "555-0100"
    };

    private static async Task<PotentialDetailDto> WonPotentialAsync(CrmWorld world, string name)
    {
        var potential = await world.CreatePotentialAsync(world.Editor, name);
        Assert.Equal(200, (await world.MoveAsync(world.Editor, potential.PotentialId, world.ClosedWon.CrmStageId)).Status);
        return potential;
    }

    [SqlServerFact]
    public async Task The_Billable_stage_is_seeded_right_after_Closed_Won()
    {
        await using var world = await CrmWorld.CreateAsync();
        Assert.Equal(CrmStageRules.Billable, world.Billable.Outcome);
        Assert.Equal(100, world.Billable.DefaultProbability);
        Assert.Equal(world.ClosedWon.SortOrder + 1, world.Billable.SortOrder);
        Assert.True(CrmStageRules.IsWonLike(world.Billable.Outcome));
    }

    [SqlServerFact]
    public async Task Billing_opens_only_once_the_potential_is_won_and_needs_an_editor()
    {
        await using var world = await CrmWorld.CreateAsync();
        var open = await world.CreatePotentialAsync(world.Editor, "Not won yet");

        var tooEarly = await world.SaveBillingAsync(world.Editor, open.PotentialId, FullDetails());
        Assert.Equal(409, tooEarly.Status);

        var won = await WonPotentialAsync(world, "Won deal");
        Assert.Equal(403, (await world.SaveBillingAsync(world.Reader, won.PotentialId, FullDetails())).Status);
        Assert.Equal(401, (await world.SaveBillingAsync(null, won.PotentialId, FullDetails())).Status);

        var saved = (await world.SaveBillingAsync(world.Editor, won.PotentialId, FullDetails())).As<BillingDto>();
        Assert.True(saved.HasRecord);
        Assert.Equal("billie.payer@example.com", saved.BillableContactEmail);
        Assert.Equal("555-0100", saved.BillableContactPhone);
        // Readers can look but not save.
        Assert.True((await world.GetBillingAsync(world.Reader, won.PotentialId)).HasRecord);
    }

    [SqlServerFact]
    public async Task The_checklist_names_what_is_missing_and_the_invoicing_method_must_come_from_the_list()
    {
        await using var world = await CrmWorld.CreateAsync();
        var won = await WonPotentialAsync(world, "Checklist");

        var badMethod = await world.SaveBillingAsync(world.Editor, won.PotentialId,
            new SaveBillingProfileDto { InvoicingMethod = "Carrier pigeon" });
        Assert.Equal(400, badMethod.Status);

        var partial = (await world.SaveBillingAsync(world.Editor, won.PotentialId,
            new SaveBillingProfileDto { PoNumber = "PO-1" })).As<BillingDto>();
        Assert.False(partial.IsReady);
        Assert.Contains(partial.Conditions, c => c.Key == BillingReadinessRules.PoNumber && c.Met);
        Assert.Contains(partial.Conditions, c => c.Key == BillingReadinessRules.InvoicingMethod && !c.Met);
        Assert.Contains(partial.Conditions, c => c.Key == BillingReadinessRules.AgreementDocument && !c.Met);

        await world.SaveBillingAsync(world.Editor, won.PotentialId, FullDetails());
        await world.AddBillingDocumentAsync(won.PotentialId, BillingReadinessRules.KindAgreement);
        Assert.False((await world.GetBillingAsync(world.Editor, won.PotentialId)).IsReady);
        await world.AddBillingDocumentAsync(won.PotentialId, BillingReadinessRules.KindPurchaseOrder);
        Assert.True((await world.GetBillingAsync(world.Editor, won.PotentialId)).IsReady);

        // The batch readiness lookup (used by the List and Board) agrees.
        var readiness = (await world.Harness.CrmAsync("GetCrmBillingReadiness", world.Reader, "GET",
            $"/api/crmbillingreadiness?potentialIds={won.PotentialId},missing-id")).As<List<BillingReadinessDto>>();
        Assert.True(readiness.Single(r => r.PotentialId == won.PotentialId).IsReady);
        Assert.False(readiness.Single(r => r.PotentialId == "missing-id").IsReady);
    }

    [SqlServerFact]
    public async Task A_potential_enters_Billable_only_when_ready_by_move_update_bulk_and_create()
    {
        await using var world = await CrmWorld.CreateAsync();
        var won = await WonPotentialAsync(world, "Heading to billable");

        var refusedMove = await world.MoveAsync(world.Editor, won.PotentialId, world.Billable.CrmStageId);
        Assert.Equal(409, refusedMove.Status);
        Assert.Contains("ready", refusedMove.ToString(), StringComparison.OrdinalIgnoreCase);

        var refusedUpdate = await world.Harness.CrmAsync("UpdateCrmPotential", world.Editor, "PUT", "/api/crmpotentials",
            new UpdatePotentialDto
            {
                PotentialId = won.PotentialId, Name = won.Name, CrmStageId = world.Billable.CrmStageId,
                Probability = 100, OrganizationId = world.Account.OrganizationId, ContactId = world.PrimaryContact.ContactId
            });
        Assert.Equal(409, refusedUpdate.Status);

        var refusedCreate = await world.Harness.CrmAsync("CreateCrmPotential", world.Editor, "POST", "/api/crmpotentials",
            new CreatePotentialDto
            {
                Name = "Born billable", CrmStageId = world.Billable.CrmStageId, Probability = 100,
                OrganizationId = world.Account.OrganizationId, ContactId = world.PrimaryContact.ContactId
            });
        Assert.Equal(409, refusedCreate.Status);

        var refusedBulk = (await world.Harness.CrmAsync("BulkUpdateCrmPotentials", world.Editor, "POST", "/api/crmpotentialsbulk",
            new BulkUpdatePotentialsDto { PotentialIds = [won.PotentialId], CrmStageId = world.Billable.CrmStageId })).As<BulkPotentialsResultDto>();
        Assert.Equal(0, refusedBulk.Updated);
        Assert.Equal(1, refusedBulk.Skipped);

        await world.SaveBillingAsync(world.Editor, won.PotentialId, FullDetails());
        await world.AddBillingDocumentAsync(won.PotentialId, BillingReadinessRules.KindAgreement);
        await world.AddBillingDocumentAsync(won.PotentialId, BillingReadinessRules.KindPurchaseOrder);

        var moved = await world.MoveAsync(world.Editor, won.PotentialId, world.Billable.CrmStageId);
        Assert.Equal(200, moved.Status);
        var detail = moved.As<PotentialDetailDto>();
        Assert.Equal(CrmStageRules.Billable, detail.StageOutcome);
        Assert.Equal(DateTime.UtcNow.Date, detail.ActualCloseDate!.Value.Date);
    }

    [SqlServerFact]
    public async Task A_Billable_potential_must_stay_ready_and_cannot_lose_its_billing_record()
    {
        await using var world = await CrmWorld.CreateAsync();
        var won = await WonPotentialAsync(world, "Stays ready");
        await world.MakeReadyAsync(won.PotentialId);
        Assert.Equal(200, (await world.MoveAsync(world.Editor, won.PotentialId, world.Billable.CrmStageId)).Status);

        // Clearing a required detail is refused.
        var cleared = await world.SaveBillingAsync(world.Editor, won.PotentialId, new SaveBillingProfileDto
        {
            PoNumber = "", InvoicingMethod = "Postal mail", BillableContactName = "Billie Payer",
            BillableContactEmail = "billie.payer@example.com"
        });
        Assert.Equal(409, cleared.Status);
        Assert.Equal("PO-1001", (await world.GetBillingAsync(world.Editor, won.PotentialId)).PoNumber);

        // Changing a detail to another value is fine.
        Assert.Equal(200, (await world.SaveBillingAsync(world.Editor, won.PotentialId, new SaveBillingProfileDto
        {
            PoNumber = "PO-2002", InvoicingMethod = "Postal mail", BillableContactName = "Billie Payer",
            BillableContactEmail = "billie.payer@example.com"
        })).Status);

        // The whole record can't be removed, and neither can the potential, while it is Billable.
        Assert.Equal(409, (await world.Harness.CrmAsync("DeleteCrmBilling", world.Manager, "DELETE",
            $"/api/crmpotentials/{won.PotentialId}/billing", null, won.PotentialId)).Status);
        Assert.Equal(409, (await world.Harness.CrmAsync("DeleteCrmPotential", world.Manager, "DELETE",
            $"/api/crmpotentials/{won.PotentialId}", null, won.PotentialId)).Status);

        // Move it out of Billable and the record can go, then the potential.
        Assert.Equal(200, (await world.MoveAsync(world.Editor, won.PotentialId, world.ClosedWon.CrmStageId)).Status);
        await using (var db = world.Harness.NewDb())
            await db.BillingDocuments.Where(d => d.Profile!.PotentialId == won.PotentialId).ExecuteDeleteAsync();
        Assert.Equal(403, (await world.Harness.CrmAsync("DeleteCrmBilling", world.Editor, "DELETE",
            $"/api/crmpotentials/{won.PotentialId}/billing", null, won.PotentialId)).Status);
        Assert.Equal(200, (await world.Harness.CrmAsync("DeleteCrmBilling", world.Manager, "DELETE",
            $"/api/crmpotentials/{won.PotentialId}/billing", null, won.PotentialId)).Status);
        Assert.Equal(204, (await world.Harness.CrmAsync("DeleteCrmPotential", world.Manager, "DELETE",
            $"/api/crmpotentials/{won.PotentialId}", null, won.PotentialId)).Status);
    }

    [SqlServerFact]
    public async Task A_potential_with_billing_details_cannot_be_deleted_until_they_are_removed()
    {
        await using var world = await CrmWorld.CreateAsync();
        var won = await WonPotentialAsync(world, "Has billing");
        await world.SaveBillingAsync(world.Editor, won.PotentialId, FullDetails());

        Assert.Equal(409, (await world.Harness.CrmAsync("DeleteCrmPotential", world.Manager, "DELETE",
            $"/api/crmpotentials/{won.PotentialId}", null, won.PotentialId)).Status);
        Assert.Equal(200, (await world.Harness.CrmAsync("DeleteCrmBilling", world.Manager, "DELETE",
            $"/api/crmpotentials/{won.PotentialId}/billing", null, won.PotentialId)).Status);
        Assert.Equal(204, (await world.Harness.CrmAsync("DeleteCrmPotential", world.Manager, "DELETE",
            $"/api/crmpotentials/{won.PotentialId}", null, won.PotentialId)).Status);
    }

    [SqlServerFact]
    public async Task The_billing_schedule_unlocks_once_ready_and_keeps_its_order()
    {
        await using var world = await CrmWorld.CreateAsync();
        var won = await WonPotentialAsync(world, "Schedule");
        await world.SaveBillingAsync(world.Editor, won.PotentialId, FullDetails());
        var items = new SaveBillingScheduleDto
        {
            Items =
            [
                new BillingScheduleItemDto { ExpectedDate = new DateTime(2031, 2, 1), ExpectedAmount = 500m, Milestone = "Kickoff" },
                new BillingScheduleItemDto { ExpectedDate = new DateTime(2031, 5, 1), ExpectedAmount = 1500m, Milestone = "Delivery" }
            ]
        };

        Assert.Equal(409, (await world.Harness.CrmAsync("SaveCrmBillingSchedule", world.Editor, "PUT",
            $"/api/crmpotentials/{won.PotentialId}/billing/schedule", items, won.PotentialId)).Status);

        await world.AddBillingDocumentAsync(won.PotentialId, BillingReadinessRules.KindAgreement);
        await world.AddBillingDocumentAsync(won.PotentialId, BillingReadinessRules.KindPurchaseOrder);
        var saved = (await world.Harness.CrmAsync("SaveCrmBillingSchedule", world.Editor, "PUT",
            $"/api/crmpotentials/{won.PotentialId}/billing/schedule", items, won.PotentialId)).As<BillingDto>();
        Assert.Equal(new[] { "Kickoff", "Delivery" }, saved.Schedule.Select(i => i.Milestone).ToArray());
        Assert.Equal(2000m, saved.Schedule.Sum(i => i.ExpectedAmount));

        // Saving again replaces the schedule; it is not a readiness condition.
        var replaced = (await world.Harness.CrmAsync("SaveCrmBillingSchedule", world.Editor, "PUT",
            $"/api/crmpotentials/{won.PotentialId}/billing/schedule",
            new SaveBillingScheduleDto { Items = [items.Items[1]] }, won.PotentialId)).As<BillingDto>();
        Assert.Single(replaced.Schedule);
        Assert.True(replaced.IsReady);
    }

    [SqlServerFact]
    public async Task A_manager_override_needs_the_admin_switch_and_lets_a_potential_become_Billable()
    {
        await using var world = await CrmWorld.CreateAsync();
        await world.SetSettingAsync(Constants.SettingKeys.CrmBillingOverrideEnabled, "false");
        var won = await WonPotentialAsync(world, "Override me");
        await world.SaveBillingAsync(world.Editor, won.PotentialId, new SaveBillingProfileDto { PoNumber = "PO-9" });
        var on = new SaveBillingOverrideDto { Enabled = true, Reason = "Imported history, no documents" };

        // Off by default: refused even for a Manager.
        Assert.Equal(409, (await world.Harness.CrmAsync("SaveCrmBillingOverride", world.Manager, "PUT",
            $"/api/crmpotentials/{won.PotentialId}/billing/override", on, won.PotentialId)).Status);

        await world.SetSettingAsync(Constants.SettingKeys.CrmBillingOverrideEnabled, "true");
        Assert.Equal(403, (await world.Harness.CrmAsync("SaveCrmBillingOverride", world.Editor, "PUT",
            $"/api/crmpotentials/{won.PotentialId}/billing/override", on, won.PotentialId)).Status);
        var overridden = (await world.Harness.CrmAsync("SaveCrmBillingOverride", world.Manager, "PUT",
            $"/api/crmpotentials/{won.PotentialId}/billing/override", on, won.PotentialId)).As<BillingDto>();
        Assert.True(overridden.IsOverridden);
        Assert.True(overridden.IsReady);
        Assert.Equal("Imported history, no documents", overridden.OverrideReason);
        Assert.Equal(world.Manager.Name, overridden.OverriddenByName);

        Assert.Equal(200, (await world.MoveAsync(world.Editor, won.PotentialId, world.Billable.CrmStageId)).Status);

        // Existing overrides stay in effect when the switch is turned off, but cannot be removed while Billable and not ready.
        await world.SetSettingAsync(Constants.SettingKeys.CrmBillingOverrideEnabled, "false");
        Assert.True((await world.GetBillingAsync(world.Editor, won.PotentialId)).IsOverridden);
        var removeWhileBillable = await world.Harness.CrmAsync("SaveCrmBillingOverride", world.Manager, "PUT",
            $"/api/crmpotentials/{won.PotentialId}/billing/override",
            new SaveBillingOverrideDto { Enabled = false }, won.PotentialId);
        Assert.Equal(409, removeWhileBillable.Status);

        // Out of Billable, the override can be removed.
        Assert.Equal(200, (await world.MoveAsync(world.Editor, won.PotentialId, world.ClosedWon.CrmStageId)).Status);
        var removed = (await world.Harness.CrmAsync("SaveCrmBillingOverride", world.Manager, "PUT",
            $"/api/crmpotentials/{won.PotentialId}/billing/override",
            new SaveBillingOverrideDto { Enabled = false }, won.PotentialId)).As<BillingDto>();
        Assert.False(removed.IsOverridden);
        Assert.False(removed.IsReady);
    }

    [SqlServerFact]
    public async Task Invoicing_methods_are_a_manager_pick_list_that_cannot_drop_one_in_use()
    {
        await using var world = await CrmWorld.CreateAsync();
        await world.SetSettingAsync(Constants.SettingKeys.CrmInvoicingMethods, "[\"Postal mail\"]");

        Assert.Equal(["Postal mail"], (await world.Harness.CrmAsync("GetCrmInvoicingMethods", world.Reader, "GET", "/api/crminvoicingmethods"))
            .As<IReadOnlyList<string>>().ToArray());
        Assert.Equal(403, (await world.Harness.CrmAsync("SaveCrmInvoicingMethods", world.Editor, "PUT", "/api/crminvoicingmethods",
            new SaveCrmPickListDto { Items = ["Postal mail", "Email"] })).Status);

        var saved = await world.Harness.CrmAsync("SaveCrmInvoicingMethods", world.Manager, "PUT", "/api/crminvoicingmethods",
            new SaveCrmPickListDto { Items = ["Portal upload", "Email", "Postal mail"] });
        Assert.Equal(200, saved.Status);
        // Lists always read alphabetically.
        Assert.Equal(["Email", "Portal upload", "Postal mail"],
            (await world.Harness.CrmAsync("GetCrmInvoicingMethods", world.Reader, "GET", "/api/crminvoicingmethods"))
                .As<IReadOnlyList<string>>().ToArray());

        var won = await WonPotentialAsync(world, "Uses Email");
        Assert.Equal(200, (await world.SaveBillingAsync(world.Editor, won.PotentialId,
            new SaveBillingProfileDto { InvoicingMethod = "Email" })).Status);
        var dropInUse = await world.Harness.CrmAsync("SaveCrmInvoicingMethods", world.Manager, "PUT", "/api/crminvoicingmethods",
            new SaveCrmPickListDto { Items = ["Postal mail"] });
        Assert.Equal(400, dropInUse.Status);
        Assert.Contains("Email", dropInUse.ToString());
    }

    [SqlServerFact]
    public async Task The_account_can_be_a_department_and_a_department_of_another_organization_is_refused()
    {
        await using var world = await CrmWorld.CreateAsync();
        var otherOrganization = await world.AddOrganizationAsync("Other Org " + Guid.NewGuid().ToString("N")[..6]);
        string planningId, foreignId;
        await using (var db = world.Harness.NewDb())
        {
            var planning = new Department { DepartmentId = Guid.NewGuid().ToString(), Name = "Planning", OrganizationId = world.Account.OrganizationId };
            var foreign = new Department { DepartmentId = Guid.NewGuid().ToString(), Name = "Foreign", OrganizationId = otherOrganization.OrganizationId };
            db.Departments.AddRange(planning, foreign);
            await db.SaveChangesAsync();
            planningId = planning.DepartmentId;
            foreignId = foreign.DepartmentId;
        }

        var inDepartment = await world.CreatePotentialAsync(world.Editor, "Dept deal", dto => dto.DepartmentId = planningId);
        Assert.Equal(world.Account.Name + " - Planning", inDepartment.AccountName);
        Assert.Equal(world.Account.Name, inDepartment.OrganizationName);

        var plain = await world.CreatePotentialAsync(world.Editor, "Org deal");
        Assert.Equal(world.Account.Name, plain.AccountName);

        var refused = await world.Harness.CrmAsync("CreateCrmPotential", world.Editor, "POST", "/api/crmpotentials",
            new CreatePotentialDto
            {
                Name = "Wrong dept", CrmStageId = world.Lead.CrmStageId, OrganizationId = world.Account.OrganizationId,
                ContactId = world.PrimaryContact.ContactId, DepartmentId = foreignId
            });
        Assert.Equal(400, refused.Status);

        // Filtering by Account picks the whole organization, departments included.
        var byAccount = await world.ListAsync(world.Reader, $"organizations={world.Account.OrganizationId}");
        Assert.Contains(byAccount, item => item.PotentialId == inDepartment.PotentialId && item.AccountName == world.Account.Name + " - Planning");
        Assert.Contains(byAccount, item => item.PotentialId == plain.PotentialId);
    }

    [SqlServerFact]
    public async Task A_potential_can_have_several_contacts_from_its_own_account_in_order()
    {
        await using var world = await CrmWorld.CreateAsync();
        var second = await world.AddContactAsync(world.Account, "Sam Second", "sam.second@example.com");
        var third = await world.AddContactAsync(world.Account, "Tess Third");
        var otherOrganization = await world.AddOrganizationAsync("Other Org " + Guid.NewGuid().ToString("N")[..6]);
        var stranger = await world.AddContactAsync(otherOrganization, "Stan Stranger");

        var created = await world.CreatePotentialAsync(world.Editor, "Many contacts",
            dto => dto.AdditionalContactIds = [third.ContactId, second.ContactId]);
        Assert.Equal(world.PrimaryContact.ContactId, created.ContactId);
        Assert.Equal([third.ContactId, second.ContactId], created.AdditionalContacts.Select(c => c.ContactId).ToArray());

        var foreign = await world.Harness.CrmAsync("CreateCrmPotential", world.Editor, "POST", "/api/crmpotentials",
            new CreatePotentialDto
            {
                Name = "Stranger", CrmStageId = world.Lead.CrmStageId, OrganizationId = world.Account.OrganizationId,
                ContactId = world.PrimaryContact.ContactId, AdditionalContactIds = [stranger.ContactId]
            });
        Assert.Equal(400, foreign.Status);

        // Changing the list on update replaces it; the primary contact is not repeated in it.
        var updated = await world.Harness.CrmAsync("UpdateCrmPotential", world.Editor, "PUT", "/api/crmpotentials",
            new UpdatePotentialDto
            {
                PotentialId = created.PotentialId, Name = created.Name, CrmStageId = created.CrmStageId, Probability = created.Probability,
                OrganizationId = world.Account.OrganizationId, ContactId = world.PrimaryContact.ContactId,
                AdditionalContactIds = [second.ContactId, world.PrimaryContact.ContactId]
            });
        Assert.Equal(200, updated.Status);
        Assert.Equal([second.ContactId], updated.As<PotentialDetailDto>().AdditionalContacts.Select(c => c.ContactId).ToArray());
    }

    [SqlServerFact]
    public async Task The_close_date_filter_uses_the_actual_close_else_the_forecast_close()
    {
        await using var world = await CrmWorld.CreateAsync();
        var forecast = new DateTime(2031, 3, 10);
        var onlyForecast = await world.CreatePotentialAsync(world.Editor, "Forecast only", dto => dto.ExpectedCloseDate = forecast);
        var wonToday = await world.CreatePotentialAsync(world.Editor, "Won today", dto => dto.ExpectedCloseDate = forecast);
        await world.MoveAsync(world.Editor, wonToday.PotentialId, world.ClosedWon.CrmStageId);

        var march = await world.ListAsync(world.Reader, "closefrom=2031-03-01&closeto=2031-03-31");
        Assert.Contains(march, item => item.PotentialId == onlyForecast.PotentialId);
        // Its actual close (today) wins over the March forecast.
        Assert.DoesNotContain(march, item => item.PotentialId == wonToday.PotentialId);

        var today = DateTime.UtcNow.Date;
        var thisMonth = await world.ListAsync(world.Reader, $"closefrom={today:yyyy-MM-dd}&closeto={today:yyyy-MM-dd}");
        Assert.Contains(thisMonth, item => item.PotentialId == wonToday.PotentialId);
        Assert.DoesNotContain(thisMonth, item => item.PotentialId == onlyForecast.PotentialId);

        // Both ends are included.
        var edge = await world.ListAsync(world.Reader, "closefrom=2031-03-10&closeto=2031-03-10");
        Assert.Contains(edge, item => item.PotentialId == onlyForecast.PotentialId);
    }

    [SqlServerFact]
    public async Task The_list_pages_on_the_server_and_caps_the_page_size()
    {
        await using var world = await CrmWorld.CreateAsync();
        for (var i = 0; i < 3; i++)
            await world.CreatePotentialAsync(world.Editor, $"Paged {i}");

        async Task<PagedResponse<PotentialListItemDto>> PageAsync(string query) =>
            (await world.Harness.CrmAsync("GetCrmPotentials", world.Editor, "GET", "/api/crmpotentials?" + query))
                .As<PagedResponse<PotentialListItemDto>>();

        var two = await PageAsync($"PageNumber=1&PageSize=2&owners={world.Editor.Id}");
        Assert.Equal(2, two.Items.Count());
        Assert.Equal(3, two.TotalCount);
        Assert.Equal(2, two.TotalPages);
        Assert.True(two.HasNext);
        var rest = await PageAsync($"PageNumber=2&PageSize=2&owners={world.Editor.Id}");
        Assert.Single(rest.Items);

        // Asked for more than the cap, the server gives the cap.
        Assert.Equal(CrmPageSizeRules.Max, (await PageAsync("PageNumber=1&PageSize=5000")).PageSize);
        Assert.Equal(CrmPageSizeRules.Default, (await PageAsync("PageNumber=1&PageSize=0")).PageSize);
    }

    [SqlServerFact]
    public async Task Forecast_amount_follows_deal_amount_times_probability_unless_set_by_hand()
    {
        await using var world = await CrmWorld.CreateAsync();
        await world.SetSettingAsync(Constants.SettingKeys.CrmAutoCalculateExpectedRevenue, "true");

        var auto = await world.CreatePotentialAsync(world.Editor, "Auto forecast", dto => { dto.Amount = 1000m; dto.Probability = 10; });
        Assert.Equal(100m, auto.ExpectedRevenue);
        Assert.False(auto.ExpectedRevenueIsManual);

        var manual = await world.CreatePotentialAsync(world.Editor, "Manual forecast", dto =>
        {
            dto.Amount = 1000m; dto.Probability = 10; dto.ExpectedRevenue = 333m; dto.ExpectedRevenueIsManual = true;
        });
        Assert.Equal(333m, manual.ExpectedRevenue);
        Assert.True(manual.ExpectedRevenueIsManual);

        // Moving to a stage with another default probability re-derives only the automatic forecast.
        var moved = (await world.MoveAsync(world.Editor, auto.PotentialId, world.Proposal.CrmStageId)).As<PotentialDetailDto>();
        Assert.Equal(world.Proposal.DefaultProbability, moved.Probability);
        Assert.Equal(Math.Round(1000m * world.Proposal.DefaultProbability / 100m, 2), moved.ExpectedRevenue);
        var movedManual = (await world.MoveAsync(world.Editor, manual.PotentialId, world.Proposal.CrmStageId)).As<PotentialDetailDto>();
        Assert.Equal(333m, movedManual.ExpectedRevenue);

        // With the workspace switch off a new potential keeps the amount typed in (no recompute).
        await world.SetSettingAsync(Constants.SettingKeys.CrmAutoCalculateExpectedRevenue, "false");
        var off = await world.CreatePotentialAsync(world.Editor, "Switch off", dto =>
        {
            dto.Amount = 1000m; dto.Probability = 10; dto.ExpectedRevenue = 42m;
        });
        Assert.Equal(42m, off.ExpectedRevenue);
    }
}
