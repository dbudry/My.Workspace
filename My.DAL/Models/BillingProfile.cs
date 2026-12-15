using System.ComponentModel.DataAnnotations;

namespace My.DAL.Models
{
    /// <summary>
    /// Billing details for one CRM potential. Keyed by <see cref="PotentialId"/> as a plain string with no
    /// foreign key, so billing can move out of the CRM later without untangling EF navigation.
    /// </summary>
    public class BillingProfile
    {
        public string BillingProfileId { get; set; } = null!;

        [Required, MaxLength(450)]
        public string PotentialId { get; set; } = null!;

        [MaxLength(100)]
        public string? PoNumber { get; set; }

        /// <summary>A name from the Invoicing methods list in CRM settings.</summary>
        [MaxLength(100)]
        public string? InvoicingMethod { get; set; }

        [MaxLength(200)]
        public string? BillableContactName { get; set; }

        [MaxLength(200)]
        public string? BillableContactEmail { get; set; }

        [MaxLength(30)]
        public string? BillableContactPhone { get; set; }

        /// <summary>A CRM Manager marked this potential billable without meeting the readiness conditions.</summary>
        public bool ReadinessOverride { get; set; }

        [MaxLength(500)]
        public string? OverrideReason { get; set; }

        [MaxLength(450)]
        public string? OverriddenByUserId { get; set; }

        public DateTimeOffset? OverriddenAt { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset UpdatedAt { get; set; }

        [MaxLength(450)]
        public string? UpdatedByUserId { get; set; }

        public ICollection<BillingDocument> Documents { get; set; } = new List<BillingDocument>();
        public ICollection<BillingScheduleItem> ScheduleItems { get; set; } = new List<BillingScheduleItem>();
    }

    /// <summary>An agreement or purchase order file. Bytes live in Drive.</summary>
    public class BillingDocument
    {
        public string BillingDocumentId { get; set; } = null!;

        public string BillingProfileId { get; set; } = null!;
        public BillingProfile? Profile { get; set; }

        /// <summary>Agreement or PurchaseOrder.</summary>
        [Required, MaxLength(20)]
        public string Kind { get; set; } = null!;

        /// <summary>Agreement only. A signed or unsigned agreement both count as present.</summary>
        public bool IsSigned { get; set; }

        [Required, MaxLength(200)]
        public string OriginalFileName { get; set; } = null!;

        [Required, MaxLength(100)]
        public string MimeType { get; set; } = null!;

        public int SizeBytes { get; set; }

        [Required, MaxLength(128)]
        public string DriveFileId { get; set; } = null!;

        public DateTimeOffset UploadedAt { get; set; }

        [MaxLength(450)]
        public string UploadedByUserId { get; set; } = null!;
    }

    /// <summary>One expected invoice on the billing schedule.</summary>
    public class BillingScheduleItem
    {
        public string BillingScheduleItemId { get; set; } = null!;

        public string BillingProfileId { get; set; } = null!;
        public BillingProfile? Profile { get; set; }

        public DateTime ExpectedDate { get; set; }

        public decimal ExpectedAmount { get; set; }

        [MaxLength(200)]
        public string? Milestone { get; set; }

        public int SortOrder { get; set; }
    }
}
