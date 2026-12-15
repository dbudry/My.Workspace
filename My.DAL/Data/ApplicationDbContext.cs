using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using My.DAL.Models;
using My.Shared.Constants;

namespace My.DAL.Data
{
    public class ApplicationDbContext : IdentityDbContext<ApplicationUser, ApplicationRole, string>
    {
        public DbSet<ApplicationUser> ApplicationUsers { get; set; }
        public DbSet<ApplicationRole> ApplicationRoles { get; set; }
        public DbSet<TrackedTask> TrackedTasks { get; set; } = null!;
        public DbSet<StopwatchItem> StopwatchItems { get; set; } = null!;
        public DbSet<Project> Projects { get; set; } = null!;
        public DbSet<Organization> Organizations { get; set; } = null!;
        public DbSet<Department> Departments { get; set; } = null!;
        public DbSet<Contact> Contacts { get; set; } = null!;
        public DbSet<ProjectGroup> ProjectGroups { get; set; } = null!;
        public DbSet<UserSettings> UserSettings { get; set; } = null!;
        public DbSet<AppSetting> AppSettings { get; set; } = null!;
        public DbSet<TimeSubmission> TimeSubmissions { get; set; } = null!;
        public DbSet<TrackedTaskAlias> TrackedTaskAliases { get; set; } = null!;
        public DbSet<TrackedTaskCorrectionAudit> TrackedTaskCorrectionAudits { get; set; } = null!;

        // Intranet / Knowledge Base (mini site builder + Google Drive document library)
        public DbSet<IntranetPage> IntranetPages { get; set; } = null!;
        public DbSet<IntranetDocument> IntranetDocuments { get; set; } = null!;
        public DbSet<IntranetPageDocument> IntranetPageDocuments { get; set; } = null!;
        public DbSet<IntranetNavigationItem> IntranetNavigationItems { get; set; } = null!;
        public DbSet<ExpenseReport> ExpenseReports { get; set; } = null!;
        public DbSet<ExpenseLine> ExpenseLines { get; set; } = null!;
        public DbSet<ExpenseCredit> ExpenseCredits { get; set; } = null!;
        public DbSet<ExpenseReceipt> ExpenseReceipts { get; set; } = null!;
        public DbSet<ExpenseCode> ExpenseCodes { get; set; } = null!;
        public DbSet<ExpenseCurrency> ExpenseCurrencies { get; set; } = null!;
        public DbSet<ExpenseFiledPdf> ExpenseFiledPdfs { get; set; } = null!;
        public DbSet<AppDriveCredential> AppDriveCredentials { get; set; } = null!;
        public DbSet<CrmStage> CrmStages { get; set; } = null!;
        public DbSet<Potential> Potentials { get; set; } = null!;
        public DbSet<PotentialStatus> PotentialStatuses { get; set; } = null!;
        public DbSet<PotentialStageChange> PotentialStageChanges { get; set; } = null!;
        public DbSet<CrmDiscussion> CrmDiscussions { get; set; } = null!;
        public DbSet<CrmFollow> CrmFollows { get; set; } = null!;
        public DbSet<PotentialContact> PotentialContacts { get; set; } = null!;
        public DbSet<BillingProfile> BillingProfiles { get; set; } = null!;
        public DbSet<BillingDocument> BillingDocuments { get; set; } = null!;
        public DbSet<BillingScheduleItem> BillingScheduleItems { get; set; } = null!;
        public DbSet<CrmDiscussionMention> CrmDiscussionMentions { get; set; } = null!;
        public DbSet<CrmAttachment> CrmAttachments { get; set; } = null!;

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            StampCreatedUtc();
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        {
            StampCreatedUtc();
            return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        /// <summary>One place for every insert path, so a new TrackedTask never lacks a created time.</summary>
        private void StampCreatedUtc()
        {
            var now = DateTime.UtcNow;
            foreach (var entry in ChangeTracker.Entries<TrackedTask>())
            {
                if (entry.State == EntityState.Added && entry.Entity.CreatedUtc == null)
                    entry.Entity.CreatedUtc = now;
            }
        }

        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
        {
        }

        protected override void OnModelCreating(ModelBuilder builder)
        {
            base.OnModelCreating(builder);

            // Organization (renamed from Customer)
            builder.Entity<Organization>()
                .Property(x => x.OrganizationId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<Organization>().HasKey(o => o.OrganizationId);

            // Department
            builder.Entity<Department>()
                .Property(x => x.DepartmentId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<Department>().HasKey(d => d.DepartmentId);

            // NoAction (not Cascade) to break a SQL Server "multiple cascade paths" check:
            // Org → Dept CASCADE + Org → Project SetNull + Dept → Project SetNull would form
            // overlapping paths to Project. Org delete now refuses if any Department still
            // exists under it — caller (OrganizationFunction) must clean up Departments first.
            // Gated behind the AllowOrganizationDelete AppSetting anyway, so explicit cleanup
            // before delete is acceptable.
            builder.Entity<Department>()
                .HasOne(d => d.Organization)
                .WithMany(o => o.Departments)
                .HasForeignKey(d => d.OrganizationId)
                .OnDelete(DeleteBehavior.NoAction);

            // Contact
            builder.Entity<Contact>()
                .Property(x => x.ContactId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<Contact>().HasKey(c => c.ContactId);

            builder.Entity<Contact>()
                .HasOne(c => c.Organization)
                .WithMany(o => o.Contacts)
                .HasForeignKey(c => c.OrganizationId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<Contact>()
                .HasOne(c => c.Department)
                .WithMany(d => d.Contacts)
                .HasForeignKey(c => c.DepartmentId)
                .OnDelete(DeleteBehavior.NoAction);

            builder.Entity<Contact>()
                .Property(c => c.RelationshipType)
                .HasMaxLength(50);

            // Project
            builder.Entity<Project>()
                .Property(x => x.ProjectId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<Project>().HasKey(t => t.ProjectId);

            // TrackedTask
            builder.Entity<TrackedTask>()
                .Property(x => x.TaskId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<TrackedTask>()
                .Property(x => x.Details)
                .IsRequired(false)
                .HasMaxLength(500);

            builder.Entity<TrackedTask>()
                .Property(x => x.StartDate)
                .IsRequired();

            builder.Entity<TrackedTask>()
                .Property(x => x.Duration)
                .IsRequired();

            builder.Entity<TrackedTask>().HasKey(t => t.TaskId);

            // Indexes for analytics/dashboard queries
            builder.Entity<TrackedTask>()
                .HasIndex(t => new { t.UserId, t.StartDate });

            builder.Entity<TrackedTask>()
                .HasIndex(t => t.ProjectId);

            builder.Entity<TrackedTask>()
                .HasIndex(t => new { t.StopwatchItemId, t.StartDate });

            // StopwatchItem
            builder.Entity<StopwatchItem>()
                .Property(x => x.StopwatchItemId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<StopwatchItem>().HasKey(i => i.StopwatchItemId);

            builder.Entity<StopwatchItem>()
                .Property(x => x.Details)
                .IsRequired()
                .HasMaxLength(500);

            builder.Entity<StopwatchItem>()
                .HasIndex(i => new { i.UserId, i.LastWorkedAt });

            builder.Entity<StopwatchItem>()
                .HasOne(i => i.User)
                .WithMany()
                .HasForeignKey(i => i.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<StopwatchItem>()
                .HasOne(i => i.Project)
                .WithMany()
                .HasForeignKey(i => i.ProjectId)
                .OnDelete(DeleteBehavior.SetNull);

            // Relationships
            builder.Entity<TrackedTask>()
                .HasOne(p => p.Project)
                .WithMany(t => t.TrackedTasks)
                .HasForeignKey(t => t.ProjectId)
                .OnDelete(DeleteBehavior.SetNull);

            builder.Entity<TrackedTask>()
                .HasOne(t => t.User)
                .WithMany(u => u.TrackedTasks)
                .HasForeignKey(t => t.UserId);

            builder.Entity<TrackedTask>()
                .HasOne(t => t.StopwatchItem)
                .WithMany(i => i.Sessions)
                .HasForeignKey(t => t.StopwatchItemId)
                .OnDelete(DeleteBehavior.NoAction);

            builder.Entity<Project>()
                .HasOne(p => p.Organization)
                .WithMany(o => o.Projects)
                .HasForeignKey(p => p.OrganizationId)
                .OnDelete(DeleteBehavior.SetNull);

            builder.Entity<Project>()
                .HasOne(p => p.Department)
                .WithMany(d => d.Projects)
                .HasForeignKey(p => p.DepartmentId)
                .OnDelete(DeleteBehavior.SetNull);

            builder.Entity<Project>()
                .HasOne(p => p.ProjectGroup)
                .WithMany(g => g.Projects)
                .HasForeignKey(p => p.ProjectGroupId)
                .OnDelete(DeleteBehavior.SetNull);

            builder.Entity<Project>()
                .Property(p => p.Name)
                .IsRequired()
                .HasMaxLength(100);

            builder.Entity<Project>()
                .Property(p => p.Slug)
                .HasMaxLength(10);

            builder.Entity<Project>()
                .Property(p => p.DisplayName)
                .HasMaxLength(100);

            builder.Entity<Project>()
                .Property(p => p.CountsAsTime)
                .HasDefaultValue(true);

            // Project slug is the calendar tag — `[slug]` in a Google Calendar event title
            // routes to this project on inbound sync. Workspace-wide unique. SQL Server's
            // filtered-index syntax skips rows where Slug IS NULL so projects without a
            // calendar tag aren't constrained.
            builder.Entity<Project>()
                .HasIndex(p => p.Slug)
                .IsUnique()
                .HasDatabaseName("IX_Projects_Slug")
                .HasFilter("[Slug] IS NOT NULL");

            // ProjectGroup
            builder.Entity<ProjectGroup>()
                .Property(x => x.ProjectGroupId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<ProjectGroup>().HasKey(g => g.ProjectGroupId);

            builder.Entity<ProjectGroup>()
                .Property(x => x.Name)
                .IsRequired()
                .HasMaxLength(100);

            // UserSettings
            builder.Entity<UserSettings>()
                .Property(x => x.UserSettingsId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<UserSettings>().HasKey(s => s.UserSettingsId);

            builder.Entity<UserSettings>()
                .HasOne(s => s.User)
                .WithOne()
                .HasForeignKey<UserSettings>(s => s.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<UserSettings>()
                .Property(s => s.Use24HourTime)
                .HasDefaultValue(false);

            builder.Entity<UserSettings>()
                .Property(s => s.TimeZone)
                .HasMaxLength(100);

            builder.Entity<UserSettings>()
                .Property(s => s.ExpenseDefaultCurrencyCode)
                .HasMaxLength(8);

            builder.Entity<UserSettings>()
                .Property(s => s.ExpenseEditorView)
                .HasMaxLength(16)
                .HasDefaultValue("Detail");

            builder.Entity<UserSettings>()
                .Property(s => s.ExpenseCurrencyLayout)
                .HasMaxLength(16)
                .HasDefaultValue("Mixed");

            builder.Entity<AppSetting>().HasKey(s => s.Key);

            // TimeSubmission — one row per (User, Year, Month) marks that user
            // submitted that month for completion. Used to lock further edits to
            // tracked tasks falling in that month.
            builder.Entity<TimeSubmission>()
                .Property(x => x.TimeSubmissionId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<TimeSubmission>().HasKey(s => s.TimeSubmissionId);

            builder.Entity<TimeSubmission>()
                .HasOne(s => s.User)
                .WithMany()
                .HasForeignKey(s => s.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<TimeSubmission>()
                .HasIndex(s => new { s.UserId, s.Year, s.Month })
                .IsUnique();

            // TrackedTaskAlias — manager/admin override of a user's submitted task.
            // One alias per TaskId; cascades when the original task is deleted.
            builder.Entity<TrackedTaskAlias>()
                .Property(x => x.TrackedTaskAliasId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<TrackedTaskAlias>().HasKey(a => a.TrackedTaskAliasId);

            builder.Entity<TrackedTaskAlias>()
                .HasOne(a => a.Task)
                .WithMany()
                .HasForeignKey(a => a.TaskId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<TrackedTaskAlias>()
                .HasOne(a => a.Project)
                .WithMany()
                .HasForeignKey(a => a.ProjectId)
                .OnDelete(DeleteBehavior.SetNull);

            builder.Entity<TrackedTaskAlias>()
                .HasIndex(a => a.TaskId)
                .IsUnique();

            // TrackedTaskCorrectionAudit — manager direct correction history (one per TaskId).
            builder.Entity<TrackedTaskCorrectionAudit>()
                .Property(x => x.TrackedTaskCorrectionAuditId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<TrackedTaskCorrectionAudit>().HasKey(a => a.TrackedTaskCorrectionAuditId);

            builder.Entity<TrackedTaskCorrectionAudit>()
                .HasOne(a => a.Task)
                .WithMany()
                .HasForeignKey(a => a.TaskId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<TrackedTaskCorrectionAudit>()
                .HasIndex(a => a.TaskId)
                .IsUnique();

            // === Intranet / Knowledge Base (mini site builder + Drive document library) ===

            // IntranetPage - hierarchical content pages
            builder.Entity<IntranetPage>()
                .Property(x => x.PageId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<IntranetPage>().HasKey(p => p.PageId);

            builder.Entity<IntranetPage>()
                .HasOne(p => p.ParentPage)
                .WithMany(p => p.ChildPages)
                .HasForeignKey(p => p.ParentPageId)
                .OnDelete(DeleteBehavior.Restrict); // prevent cycles on delete

            builder.Entity<IntranetPage>()
                .Property(p => p.Slug)
                .HasMaxLength(200);

            builder.Entity<IntranetPage>()
                .HasIndex(p => p.Slug)
                .IsUnique()
                .HasDatabaseName("IX_IntranetPages_Slug")
                .HasFilter("[Slug] IS NOT NULL");

            builder.Entity<IntranetPage>()
                .Property(p => p.Title)
                .IsRequired()
                .HasMaxLength(200);

            builder.Entity<IntranetPage>()
                .Property(p => p.Visibility)
                .HasMaxLength(50)
                .HasDefaultValue("Default");

            // IntranetDocument - curated Drive file registry + annotations
            builder.Entity<IntranetDocument>()
                .Property(x => x.DocumentId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<IntranetDocument>().HasKey(d => d.DocumentId);

            builder.Entity<IntranetDocument>()
                .HasIndex(d => d.DriveFileId)
                .IsUnique()
                .HasDatabaseName("IX_IntranetDocuments_DriveFileId");

            builder.Entity<IntranetDocument>()
                .Property(d => d.Name)
                .IsRequired()
                .HasMaxLength(500);

            builder.Entity<IntranetDocument>()
                .Property(d => d.Category)
                .HasMaxLength(100);

            // Junction: Page <-> Document (with per-page order + caption)
            builder.Entity<IntranetPageDocument>()
                .HasKey(pd => new { pd.PageId, pd.DocumentId });

            builder.Entity<IntranetPageDocument>()
                .HasOne(pd => pd.Page)
                .WithMany(p => p.PageDocuments)
                .HasForeignKey(pd => pd.PageId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<IntranetPageDocument>()
                .HasOne(pd => pd.Document)
                .WithMany(d => d.PageDocuments)
                .HasForeignKey(pd => pd.DocumentId)
                .OnDelete(DeleteBehavior.Cascade);

            // IntranetNavigationItem - curated top-level (and sub) navigation managed by intranet admins
            builder.Entity<IntranetNavigationItem>()
                .Property(x => x.Id)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<IntranetNavigationItem>().HasKey(n => n.Id);

            builder.Entity<IntranetNavigationItem>()
                .HasOne(n => n.Page)
                .WithMany()
                .HasForeignKey(n => n.PageId)
                .OnDelete(DeleteBehavior.SetNull);

            builder.Entity<IntranetNavigationItem>()
                .HasOne(n => n.Parent)
                .WithMany(n => n.Children)
                .HasForeignKey(n => n.ParentId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<IntranetNavigationItem>()
                .Property(n => n.Title)
                .IsRequired()
                .HasMaxLength(100);

            builder.Entity<IntranetNavigationItem>()
                .Property(n => n.ExternalUrl)
                .HasMaxLength(500);

            builder.Entity<IntranetNavigationItem>()
                .Property(n => n.Icon)
                .HasMaxLength(50);

            builder.Entity<ExpenseReport>()
                .HasKey(r => r.ExpenseReportId);

            builder.Entity<ExpenseReport>()
                .HasIndex(r => new { r.UserId, r.Year, r.Month })
                .HasDatabaseName("IX_ExpenseReports_UserId_Year_Month");

            builder.Entity<ExpenseReport>()
                .HasOne(r => r.User)
                .WithMany()
                .HasForeignKey(r => r.UserId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<ExpenseReport>()
                .HasOne(r => r.Department)
                .WithMany()
                .HasForeignKey(r => r.DepartmentId)
                .OnDelete(DeleteBehavior.SetNull);

            builder.Entity<ExpenseReport>()
                .Property(r => r.MileageRateSnapshot)
                .HasPrecision(18, 4);

            builder.Entity<ExpenseLine>()
                .HasKey(l => l.ExpenseLineId);

            builder.Entity<ExpenseLine>()
                .HasOne(l => l.ExpenseReport)
                .WithMany(r => r.Lines)
                .HasForeignKey(l => l.ExpenseReportId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<ExpenseLine>()
                .Property(l => l.Amount)
                .HasPrecision(18, 2);

            builder.Entity<ExpenseLine>()
                .Property(l => l.SpentAmount)
                .HasPrecision(18, 2)
                .HasDefaultValue(0m);

            builder.Entity<ExpenseLine>()
                .Property(l => l.CurrencyCode)
                .HasMaxLength(8)
                .HasDefaultValue("USD")
                .IsRequired();

            builder.Entity<ExpenseLine>()
                .Property(l => l.ExchangeRateToUsd)
                .HasPrecision(18, 6)
                .HasDefaultValue(1m);

            builder.Entity<ExpenseLine>()
                .Property(l => l.CreditAmount)
                .HasPrecision(18, 2);

            builder.Entity<ExpenseLine>()
                .Property(l => l.CreditCurrencyCode)
                .HasMaxLength(8);

            builder.Entity<ExpenseLine>()
                .Property(l => l.CreditDescription)
                .HasMaxLength(200);

            builder.Entity<ExpenseLine>()
                .Property(l => l.CreditExchangeRate)
                .HasPrecision(18, 6);

            builder.Entity<ExpenseLine>()
                .Property(l => l.Miles)
                .HasPrecision(18, 3);

            builder.Entity<ExpenseCredit>()
                .HasKey(c => c.ExpenseCreditId);

            builder.Entity<ExpenseCredit>()
                .HasOne(c => c.ExpenseReport)
                .WithMany(r => r.FormCredits)
                .HasForeignKey(c => c.ExpenseReportId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<ExpenseCredit>()
                .Property(c => c.Amount)
                .HasPrecision(18, 2);

            builder.Entity<ExpenseCredit>()
                .Property(c => c.ExchangeRateToUsd)
                .HasPrecision(18, 6);

            builder.Entity<ExpenseCredit>()
                .Property(c => c.CurrencyCode)
                .HasMaxLength(8)
                .IsRequired();

            builder.Entity<ExpenseCredit>()
                .Property(c => c.Description)
                .HasMaxLength(200)
                .IsRequired();

            builder.Entity<ExpenseCredit>()
                .Property(c => c.ChargeToOrganizationId)
                .HasMaxLength(450);

            builder.Entity<ExpenseReport>()
                .HasOne(r => r.ChargeToOrganization)
                .WithMany()
                .HasForeignKey(r => r.ChargeToOrganizationId)
                .OnDelete(DeleteBehavior.SetNull);

            builder.Entity<ExpenseCode>()
                .HasKey(c => c.ExpenseCodeId);

            builder.Entity<ExpenseCode>()
                .HasIndex(c => new { c.Kind, c.Code })
                .IsUnique();

            builder.Entity<ExpenseCurrency>()
                .HasKey(c => c.ExpenseCurrencyId);

            builder.Entity<ExpenseCurrency>()
                .HasIndex(c => c.Code)
                .IsUnique();

            builder.Entity<ExpenseCurrency>()
                .Property(c => c.RateToUsd)
                .HasPrecision(18, 6);

            builder.Entity<ExpenseCurrency>().HasData(
                new ExpenseCurrency
                {
                    ExpenseCurrencyId = "e5c00000000000000000000000000001",
                    Code = "USD",
                    Name = "US Dollar",
                    Color = "#1565C0",
                    RateToUsd = 1m,
                    IsActive = true,
                    IsLocked = true,
                    SortOrder = 0
                },
                new ExpenseCurrency
                {
                    ExpenseCurrencyId = "e5c00000000000000000000000000002",
                    Code = "EUR",
                    Name = "Euro",
                    Color = "#F9A825",
                    RateToUsd = 1m,
                    IsActive = true,
                    IsLocked = false,
                    SortOrder = 1
                });

            builder.Entity<ExpenseFiledPdf>()
                .HasKey(f => f.ExpenseFiledPdfId);

            builder.Entity<ExpenseFiledPdf>()
                .HasOne(f => f.ExpenseReport)
                .WithMany(r => r.FiledPdfs)
                .HasForeignKey(f => f.ExpenseReportId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<ExpenseReceipt>()
                .HasKey(r => r.ExpenseReceiptId);

            builder.Entity<ExpenseReceipt>()
                .HasOne(r => r.ExpenseLine)
                .WithMany(l => l.Receipts)
                .HasForeignKey(r => r.ExpenseLineId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<AppDriveCredential>()
                .HasKey(c => c.AppDriveCredentialId);

            builder.Entity<CrmStage>()
                .Property(s => s.CrmStageId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<CrmStage>().HasKey(s => s.CrmStageId);

            builder.Entity<CrmStage>()
                .Property(s => s.Name)
                .IsRequired()
                .HasMaxLength(50);

            builder.Entity<CrmStage>()
                .Property(s => s.Outcome)
                .IsRequired()
                .HasMaxLength(20);

            builder.Entity<CrmStage>()
                .HasIndex(s => s.SortOrder);

            builder.Entity<Potential>()
                .Property(p => p.PotentialId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<Potential>().HasKey(p => p.PotentialId);

            builder.Entity<Potential>()
                .Property(p => p.Name)
                .IsRequired()
                .HasMaxLength(200);

            builder.Entity<Potential>()
                .Property(p => p.Description)
                .HasMaxLength(500);

            builder.Entity<Potential>()
                .Property(p => p.Amount)
                .HasPrecision(18, 2);

            builder.Entity<Potential>()
                .Property(p => p.ExpectedRevenue)
                .HasPrecision(18, 2);

            builder.Entity<Potential>()
                .Property(p => p.ExpectedCloseDate)
                .HasColumnType("date");

            builder.Entity<Potential>()
                .Property(p => p.ActualCloseDate)
                .HasColumnType("date");

            builder.Entity<Potential>()
                .Property(p => p.NextActionDue)
                .HasColumnType("date");

            builder.Entity<Potential>()
                .Property(p => p.OwnerUserId)
                .HasMaxLength(450);

            builder.Entity<Potential>()
                .Property(p => p.CreatedByUserId)
                .HasMaxLength(450);

            builder.Entity<Potential>()
                .Property(p => p.ModifiedByUserId)
                .HasMaxLength(450);

            builder.Entity<Potential>()
                .Property(p => p.ContactId)
                .HasMaxLength(450);

            // SetNull so an organization delete still succeeds. ContactId is intentionally
            // not a foreign key — see Potential.ContactId. Stage delete is refused while
            // a potential, status, discussion, or attachment still points at it.
            builder.Entity<Potential>()
                .HasOne(p => p.Organization)
                .WithMany()
                .HasForeignKey(p => p.OrganizationId)
                .OnDelete(DeleteBehavior.SetNull);

            builder.Entity<Potential>()
                .HasOne(p => p.Stage)
                .WithMany()
                .HasForeignKey(p => p.CrmStageId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<Potential>()
                .HasIndex(p => p.OrganizationId);

            builder.Entity<Potential>()
                .HasIndex(p => p.CrmStageId);

            builder.Entity<PotentialStatus>()
                .Property(s => s.PotentialStatusId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<PotentialStatus>().HasKey(s => s.PotentialStatusId);

            builder.Entity<PotentialStatus>()
                .Property(s => s.Body)
                .IsRequired()
                .HasMaxLength(500);

            builder.Entity<PotentialStatus>()
                .Property(s => s.StatusDate)
                .HasColumnType("date");

            builder.Entity<PotentialStatus>()
                .Property(s => s.CreatedByUserId)
                .HasMaxLength(450);

            builder.Entity<PotentialStatus>()
                .HasOne(s => s.Potential)
                .WithMany(p => p.Statuses)
                .HasForeignKey(s => s.PotentialId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<PotentialStatus>()
                .HasOne(s => s.Stage)
                .WithMany()
                .HasForeignKey(s => s.CrmStageId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<PotentialStatus>()
                .HasIndex(s => s.PotentialId);

            builder.Entity<PotentialStageChange>()
                .Property(c => c.PotentialStageChangeId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<PotentialStageChange>().HasKey(c => c.PotentialStageChangeId);

            builder.Entity<PotentialStageChange>()
                .Property(c => c.ToStageName)
                .IsRequired()
                .HasMaxLength(50);

            builder.Entity<PotentialStageChange>()
                .Property(c => c.FromStageName)
                .HasMaxLength(50);

            builder.Entity<PotentialStageChange>()
                .Property(c => c.ChangedByUserId)
                .HasMaxLength(450);

            builder.Entity<PotentialStageChange>()
                .HasOne(c => c.Potential)
                .WithMany(p => p.StageChanges)
                .HasForeignKey(c => c.PotentialId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<PotentialStageChange>()
                .HasIndex(c => c.PotentialId);

            builder.Entity<CrmDiscussion>()
                .Property(d => d.CrmDiscussionId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<CrmDiscussion>().HasKey(d => d.CrmDiscussionId);

            builder.Entity<CrmDiscussion>()
                .Property(d => d.Message)
                .IsRequired()
                .HasMaxLength(500);

            builder.Entity<CrmDiscussion>()
                .Property(d => d.AuthorUserId)
                .IsRequired()
                .HasMaxLength(450);

            builder.Entity<CrmDiscussion>()
                .HasOne(d => d.Potential)
                .WithMany(p => p.Discussions)
                .HasForeignKey(d => d.PotentialId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<CrmDiscussion>()
                .HasOne(d => d.Stage)
                .WithMany()
                .HasForeignKey(d => d.CrmStageId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<CrmDiscussion>()
                .HasIndex(d => d.PotentialId);

            builder.Entity<CrmDiscussion>()
                .HasOne(d => d.Parent)
                .WithMany()
                .HasForeignKey(d => d.ParentCrmDiscussionId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<CrmDiscussionMention>().HasKey(m => new { m.CrmDiscussionId, m.UserId });

            builder.Entity<CrmDiscussionMention>()
                .Property(m => m.UserId)
                .IsRequired()
                .HasMaxLength(450);

            builder.Entity<CrmDiscussionMention>()
                .HasOne(m => m.Discussion)
                .WithMany(d => d.Mentions)
                .HasForeignKey(m => m.CrmDiscussionId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<BillingProfile>().HasKey(b => b.BillingProfileId);
            builder.Entity<BillingProfile>().HasIndex(b => b.PotentialId).IsUnique();
            builder.Entity<BillingProfile>().HasMany(b => b.Documents).WithOne(d => d.Profile)
                .HasForeignKey(d => d.BillingProfileId).OnDelete(DeleteBehavior.Cascade);
            builder.Entity<BillingProfile>().HasMany(b => b.ScheduleItems).WithOne(i => i.Profile)
                .HasForeignKey(i => i.BillingProfileId).OnDelete(DeleteBehavior.Cascade);
            builder.Entity<BillingDocument>().HasKey(d => d.BillingDocumentId);
            builder.Entity<BillingScheduleItem>().HasKey(i => i.BillingScheduleItemId);
            builder.Entity<BillingScheduleItem>().Property(i => i.ExpectedAmount).HasPrecision(18, 2);

            builder.Entity<PotentialContact>().HasKey(c => new { c.PotentialId, c.ContactId });

            builder.Entity<PotentialContact>()
                .HasOne(c => c.Potential)
                .WithMany(p => p.AdditionalContacts)
                .HasForeignKey(c => c.PotentialId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<CrmFollow>().HasKey(f => new { f.PotentialId, f.UserId });

            builder.Entity<CrmFollow>()
                .Property(f => f.UserId)
                .IsRequired()
                .HasMaxLength(450);

            builder.Entity<CrmFollow>()
                .HasOne(f => f.Potential)
                .WithMany(p => p.Follows)
                .HasForeignKey(f => f.PotentialId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<UserSettings>()
                .Property(s => s.CrmNotifyOnFollowedActivity)
                .HasDefaultValue(true);

            builder.Entity<CrmAttachment>()
                .Property(a => a.CrmAttachmentId)
                .ValueGeneratedOnAdd()
                .IsRequired();

            builder.Entity<CrmAttachment>().HasKey(a => a.CrmAttachmentId);

            builder.Entity<CrmAttachment>()
                .Property(a => a.OriginalFileName)
                .IsRequired()
                .HasMaxLength(200);

            builder.Entity<CrmAttachment>()
                .Property(a => a.MimeType)
                .IsRequired()
                .HasMaxLength(100);

            builder.Entity<CrmAttachment>()
                .Property(a => a.DriveFileId)
                .IsRequired()
                .HasMaxLength(128);

            builder.Entity<CrmAttachment>()
                .Property(a => a.UploadedByUserId)
                .IsRequired()
                .HasMaxLength(450);

            builder.Entity<CrmAttachment>()
                .HasOne(a => a.Potential)
                .WithMany(p => p.Attachments)
                .HasForeignKey(a => a.PotentialId)
                .OnDelete(DeleteBehavior.Cascade);

            builder.Entity<CrmAttachment>()
                .HasOne(a => a.Stage)
                .WithMany()
                .HasForeignKey(a => a.CrmStageId)
                .OnDelete(DeleteBehavior.Restrict);

            builder.Entity<CrmAttachment>()
                .HasIndex(a => a.PotentialId);

            FillDataToDB(builder);
        }

        private static void FillDataToDB(ModelBuilder builder)
        {
            builder.Entity<AppSetting>().HasData(
                new AppSetting
                {
                    Key = "AllowUserDelete",
                    Value = "false",
                    Description = "Allow administrators to delete users"
                },
                new AppSetting
                {
                    Key = "DataRetentionDays",
                    Value = "2555",
                    Description = "Days of data retention before a user can be deleted"
                },
                new AppSetting
                {
                    Key = "AllowOrganizationDelete",
                    Value = "false",
                    Description = "Allow managers to delete organizations"
                },
                new AppSetting
                {
                    Key = "AllowProjectDelete",
                    Value = "false",
                    Description = "Allow managers to delete projects"
                },
                new AppSetting
                {
                    Key = "TymeSubmissionMonthInterval",
                    Value = "1",
                    Description = "How often (in months) employees are expected to submit their time."
                },
                new AppSetting
                {
                    Key = "TymeAllowManagerTimeCorrection",
                    Value = "true",
                    Description = "When enabled, Tyme managers and admins can correct submitted employee time entries."
                },
                new AppSetting
                {
                    Key = "TymeAllowManagerSubmitOnBehalf",
                    Value = "false",
                    Description = "When enabled, Tyme managers and admins can submit an employee's time month on their behalf."
                },
                new AppSetting
                {
                    Key = "TymeAllowUserTeamReports",
                    Value = "false",
                    Description = "When enabled, Tyme users can view other employees' time on Reports (read-only)."
                },
                new AppSetting
                {
                    Key = "TymeManagerCorrectionMode",
                    Value = "Alias",
                    Description = "When manager correction is enabled: Alias (overlay, original preserved) or Direct (in-place edit with audit)."
                },

                new AppSetting
                {
                    Key = "TymeCalendarBackfillDefaultDays",
                    Value = "30",
                    Description = "Default lookback window (in days) when pushing existing tracked tasks onto a newly-connected user's primary Google calendar."
                },
                new AppSetting
                {
                    Key = "TymeCalendarBackfillPromptUser",
                    Value = "true",
                    Description = "When true, users are prompted to choose a date range (or skip) on connect. When false, the default lookback above is applied silently."
                },
                new AppSetting
                {
                    Key = "WorkdayHours",
                    Value = "8",
                    Description = "How many hours count as a full workday. Drives the derived Duration for all-day entries (Vacation/OOO)."
                },
                new AppSetting
                {
                    Key = "TeamAvailabilityCalendarId",
                    Value = "",
                    Description = "Google calendar id of the workspace-shared 'Team Availability' calendar. Empty disables the team-availability dual-publish feature."
                },
                new AppSetting
                {
                    Key = "ContactTypes",
                    Value = "[\"Primary\",\"Billing\",\"Maintenance\"]",
                    Description = "JSON array of allowed contact types for organization and department contacts."
                },
                new AppSetting
                {
                    Key = "IntranetNavigationMaxDepth",
                    Value = "10",
                    Description = "Maximum nesting depth for curated intranet sidebar navigation. Top-level menu entries count as depth 1."
                },
                new AppSetting
                {
                    Key = "HomeOrganizationId",
                    Value = "",
                    Description = "OrganizationId of the home company."
                },
                new AppSetting
                {
                    Key = "ExpensesMileageRatePerMile",
                    Value = "0.555",
                    Description = "Personal-car mileage reimbursement rate in USD per mile."
                },
                new AppSetting
                {
                    Key = "ExpensesDriveParentFolderId",
                    Value = "",
                    Description = "Google Drive folder ID for the private Expenses root. Not shared company-wide."
                },
                new AppSetting
                {
                    Key = "CrmDriveParentFolderId",
                    Value = "",
                    Description = "Google Drive folder ID for the CRM root under the App Shared Drive."
                },
                new AppSetting
                {
                    Key = "CrmRelationshipTypes",
                    Value = My.Shared.Rules.CrmRelationshipTypeRules.DefaultJson,
                    Description = "JSON array of CRM relationship types (name and description) stored on contacts."
                },
                new AppSetting
                {
                    Key = "CrmDiscussionNotifyUserIds",
                    Value = "[]",
                    Description = "JSON array of user ids emailed when someone posts a CRM discussion."
                },
                new AppSetting
                {
                    Key = "ExpensesCreditBucketEnabled",
                    Value = "false",
                    Description = "When true, a returned paid expense line becomes a credit against later expenses."
                });

            builder.Entity<ApplicationRole>().HasData(
                // Global roles
                new ApplicationRole
                {
                    Id = "d1e2f3a4-b5c6-7890-d1e2-f3a4b5c67890",
                    Name = Constants.Roles.User,
                    NormalizedName = Constants.Roles.User.ToUpper(),
                    Description = "Basic role with lowest rights.",
                    ConcurrencyStamp = "d1e2f3a4-b5c6-7890-d1e2-f3a4b5c67890"
                },
                new ApplicationRole
                {
                    Id = "6dec8b09-9fa0-474b-ae23-b4267c2c516a",
                    Name = Constants.Roles.Admin,
                    NormalizedName = Constants.Roles.Admin.ToUpper(),
                    Description = "Admin role with highest rights.",
                    ConcurrencyStamp = "6dec8b09-9fa0-474b-ae23-b4267c2c516a"
                },
                new ApplicationRole
                {
                    Id = "f72e9c7c-2517-427b-b08b-56966c51f5d4",
                    Name = Constants.Roles.Manager,
                    NormalizedName = Constants.Roles.Manager.ToUpper(),
                    Description = "Manager role for for users and reports",
                    ConcurrencyStamp = "f72e9c7c-2517-427b-b08b-56966c51f5d4"
                },
                // Scoped roles for Tyme
                new ApplicationRole
                {
                    Id = "a1b2c3d4-e5f6-7890-a1b2-c3d4e5f67890",
                    Name = Constants.Roles.Scoped(Constants.Roles.User, Constants.Scopes.Tyme),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.User, Constants.Scopes.Tyme).ToUpper(),
                    Description = "Tyme-scoped basic user role.",
                    ConcurrencyStamp = "a1b2c3d4-e5f6-7890-a1b2-c3d4e5f67890"
                },
                new ApplicationRole
                {
                    Id = "b2c3d4e5-f6a7-8901-b2c3-d4e5f6a78901",
                    Name = Constants.Roles.Scoped(Constants.Roles.Manager, Constants.Scopes.Tyme),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.Manager, Constants.Scopes.Tyme).ToUpper(),
                    Description = "Tyme-scoped manager role.",
                    ConcurrencyStamp = "b2c3d4e5-f6a7-8901-b2c3-d4e5f6a78901"
                },
                new ApplicationRole
                {
                    Id = "20a1b2c3-d4e5-4678-9abc-def012345701",
                    Name = Constants.Roles.Scoped(Constants.Roles.UserAccess, Constants.Scopes.Tyme),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.UserAccess, Constants.Scopes.Tyme).ToUpper(),
                    Description = "Tyme User Access — assign Tyme roles on Users. Does not operate Tyme.",
                    ConcurrencyStamp = "20a1b2c3-d4e5-4678-9abc-def012345701"
                },
                // Scoped roles for Intranet (knowledge base / internal pages + Drive docs)
                new ApplicationRole
                {
                    Id = "d4e5f6a7-b8c9-0123-d4e5-f6a7b8c90123",
                    Name = Constants.Roles.Scoped(Constants.Roles.User, Constants.Scopes.Intranet),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.User, Constants.Scopes.Intranet).ToUpper(),
                    Description = "Intranet-scoped basic user role (view published pages and curated navigation).",
                    ConcurrencyStamp = "d4e5f6a7-b8c9-0123-d4e5-f6a7b8c90123"
                },
                new ApplicationRole
                {
                    Id = "e5f6a7b8-c9d0-1234-e5f6-a7b8c9d01234",
                    Name = Constants.Roles.Scoped(Constants.Roles.Editor, Constants.Scopes.Intranet),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.Editor, Constants.Scopes.Intranet).ToUpper(),
                    Description = "Intranet-scoped editor role (create/edit pages and manage documents).",
                    ConcurrencyStamp = "e5f6a7b8-c9d0-1234-e5f6-a7b8c9d01234"
                },
                new ApplicationRole
                {
                    Id = "20a1b2c3-d4e5-4678-9abc-def012345705",
                    Name = Constants.Roles.Scoped(Constants.Roles.Navigation, Constants.Scopes.Intranet),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.Navigation, Constants.Scopes.Intranet).ToUpper(),
                    Description = "Intranet Navigation — curated sidebar tree.",
                    ConcurrencyStamp = "20a1b2c3-d4e5-4678-9abc-def012345705"
                },
                new ApplicationRole
                {
                    Id = "20a1b2c3-d4e5-4678-9abc-def012345702",
                    Name = Constants.Roles.Scoped(Constants.Roles.UserAccess, Constants.Scopes.Intranet),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.UserAccess, Constants.Scopes.Intranet).ToUpper(),
                    Description = "Intranet User Access — assign Intranet roles on Users. Does not operate Intranet.",
                    ConcurrencyStamp = "20a1b2c3-d4e5-4678-9abc-def012345702"
                },
                new ApplicationRole
                {
                    Id = "10a1b2c3-d4e5-4678-9abc-def012345601",
                    Name = Constants.Roles.Scoped(Constants.Roles.User, Constants.Scopes.Expenses),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.User, Constants.Scopes.Expenses).ToUpper(),
                    Description = "Expenses-scoped user role (own reports and receipts).",
                    ConcurrencyStamp = "10a1b2c3-d4e5-4678-9abc-def012345601"
                },
                new ApplicationRole
                {
                    Id = "10a1b2c3-d4e5-4678-9abc-def012345602",
                    Name = Constants.Roles.Scoped(Constants.Roles.Manager, Constants.Scopes.Expenses),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.Manager, Constants.Scopes.Expenses).ToUpper(),
                    Description = "Expenses-scoped manager role (team reports and unsubmit).",
                    ConcurrencyStamp = "10a1b2c3-d4e5-4678-9abc-def012345602"
                },
                new ApplicationRole
                {
                    Id = "20a1b2c3-d4e5-4678-9abc-def012345704",
                    Name = Constants.Roles.Scoped(Constants.Roles.UserAccess, Constants.Scopes.Expenses),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.UserAccess, Constants.Scopes.Expenses).ToUpper(),
                    Description = "Expenses User Access — assign Expenses roles on Users. Does not operate Expenses.",
                    ConcurrencyStamp = "20a1b2c3-d4e5-4678-9abc-def012345704"
                },
                new ApplicationRole
                {
                    Id = "20a1b2c3-d4e5-4678-9abc-def012345707",
                    Name = Constants.Roles.Scoped(Constants.Roles.User, Constants.Scopes.Organizations),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.User, Constants.Scopes.Organizations).ToUpper(),
                    Description = "Organizations-scoped user role (view).",
                    ConcurrencyStamp = "20a1b2c3-d4e5-4678-9abc-def012345707"
                },
                new ApplicationRole
                {
                    Id = "20a1b2c3-d4e5-4678-9abc-def012345708",
                    Name = Constants.Roles.Scoped(Constants.Roles.Editor, Constants.Scopes.Organizations),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.Editor, Constants.Scopes.Organizations).ToUpper(),
                    Description = "Organizations-scoped editor role (create/edit organizations and departments).",
                    ConcurrencyStamp = "20a1b2c3-d4e5-4678-9abc-def012345708"
                },
                new ApplicationRole
                {
                    Id = "20a1b2c3-d4e5-4678-9abc-def012345706",
                    Name = Constants.Roles.Scoped(Constants.Roles.Manager, Constants.Scopes.Organizations),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.Manager, Constants.Scopes.Organizations).ToUpper(),
                    Description = "Organizations-scoped manager role (archive, delete, set active/inactive; includes edit).",
                    ConcurrencyStamp = "20a1b2c3-d4e5-4678-9abc-def012345706"
                },
                new ApplicationRole
                {
                    Id = "20a1b2c3-d4e5-4678-9abc-def012345703",
                    Name = Constants.Roles.Scoped(Constants.Roles.UserAccess, Constants.Scopes.Organizations),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.UserAccess, Constants.Scopes.Organizations).ToUpper(),
                    Description = "Organizations User Access — assign Organizations roles on Users.",
                    ConcurrencyStamp = "20a1b2c3-d4e5-4678-9abc-def012345703"
                },
                new ApplicationRole
                {
                    Id = "30a1b2c3-d4e5-4678-9abc-def012345801",
                    Name = Constants.Roles.Scoped(Constants.Roles.User, Constants.Scopes.Crm),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.User, Constants.Scopes.Crm).ToUpper(),
                    Description = "CRM-scoped user role (view the pipeline and post discussion).",
                    ConcurrencyStamp = "30a1b2c3-d4e5-4678-9abc-def012345801"
                },
                new ApplicationRole
                {
                    Id = "30a1b2c3-d4e5-4678-9abc-def012345802",
                    Name = Constants.Roles.Scoped(Constants.Roles.Editor, Constants.Scopes.Crm),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.Editor, Constants.Scopes.Crm).ToUpper(),
                    Description = "CRM-scoped editor role (create and edit potentials, contacts, status, and attachments).",
                    ConcurrencyStamp = "30a1b2c3-d4e5-4678-9abc-def012345802"
                },
                new ApplicationRole
                {
                    Id = "30a1b2c3-d4e5-4678-9abc-def012345803",
                    Name = Constants.Roles.Scoped(Constants.Roles.Manager, Constants.Scopes.Crm),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.Manager, Constants.Scopes.Crm).ToUpper(),
                    Description = "CRM-scoped manager role (archive, delete, and CRM settings).",
                    ConcurrencyStamp = "30a1b2c3-d4e5-4678-9abc-def012345803"
                },
                new ApplicationRole
                {
                    Id = "30a1b2c3-d4e5-4678-9abc-def012345804",
                    Name = Constants.Roles.Scoped(Constants.Roles.UserAccess, Constants.Scopes.Crm),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.UserAccess, Constants.Scopes.Crm).ToUpper(),
                    Description = "CRM User Access — assign CRM roles on Users. Does not operate CRM.",
                    ConcurrencyStamp = "30a1b2c3-d4e5-4678-9abc-def012345804"
                },
                new ApplicationRole
                {
                    Id = "30a1b2c3-d4e5-4678-9abc-def012345805",
                    Name = Constants.Roles.Scoped(Constants.Roles.Analyst, Constants.Scopes.Crm),
                    NormalizedName = Constants.Roles.Scoped(Constants.Roles.Analyst, Constants.Scopes.Crm).ToUpper(),
                    Description = "CRM Analyst — read the pipeline, report, dashboard, and attachments. Cannot post, upload, or edit.",
                    ConcurrencyStamp = "30a1b2c3-d4e5-4678-9abc-def012345805"
                });

            // Note: If you add/remove roles, AppSettings, or other HasData here,
            // run: dotnet ef migrations add YourMigrationName --project My.DAL --startup-project My.AzureFunction
        }

    }
}
