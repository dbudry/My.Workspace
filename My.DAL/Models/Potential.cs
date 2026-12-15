using System.ComponentModel.DataAnnotations;

namespace My.DAL.Models
{
    /// <summary>
    /// A CRM deal. Not a Tyme project — time entry never reads this table.
    /// </summary>
    public class Potential
    {
        public string PotentialId { get; set; } = null!;

        [Required, MaxLength(200)]
        public string Name { get; set; } = null!;

        public string? Description { get; set; }

        public string CrmStageId { get; set; } = null!;
        public CrmStage? Stage { get; set; }

        public int Probability { get; set; }

        public decimal? Amount { get; set; }

        public decimal? ExpectedRevenue { get; set; }

        /// <summary>True once a person has typed directly into Expected Revenue; it then stops auto-calculating.</summary>
        public bool ExpectedRevenueIsManual { get; set; }

        /// <summary>What happens next on this potential. Blank when nobody has set it.</summary>
        [MaxLength(200)]
        public string? NextAction { get; set; }

        public DateTime? NextActionDue { get; set; }

        /// <summary>Where the lead came from. A name from the Sources list in CRM settings.</summary>
        [MaxLength(100)]
        public string? Source { get; set; }

        /// <summary>Why the deal was lost. Set only while the stage outcome is Closed Lost.</summary>
        [MaxLength(100)]
        public string? LostReason { get; set; }

        public DateTime? ExpectedCloseDate { get; set; }

        public DateTime? ActualCloseDate { get; set; }

        /// <summary>AspNetUsers.Id of the creator. No FK, so deleting a user is unchanged.</summary>
        [MaxLength(450)]
        public string? OwnerUserId { get; set; }

        [MaxLength(450)]
        public string? CreatedByUserId { get; set; }

        [MaxLength(450)]
        public string? ModifiedByUserId { get; set; }

        public string? OrganizationId { get; set; }
        public Organization? Organization { get; set; }

        /// <summary>
        /// Optional department inside <see cref="OrganizationId"/>, shown with it as the account ("Sample Org - Planning").
        /// Stored without a foreign key, like <see cref="ContactId"/>. Delete paths clear it.
        /// </summary>
        [MaxLength(450)]
        public string? DepartmentId { get; set; }

        /// <summary>
        /// Contact id, stored without a foreign key. SQL Server cannot SET NULL on both
        /// this and <see cref="OrganizationId"/> while contacts cascade from the organization.
        /// Delete paths clear the value before the contact row goes away.
        /// </summary>
        [MaxLength(450)]
        public string? ContactId { get; set; }

        public bool IsActive { get; set; } = true;

        public bool IsArchived { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public ICollection<PotentialStatus> Statuses { get; set; } = new List<PotentialStatus>();

        public ICollection<PotentialStageChange> StageChanges { get; set; } = new List<PotentialStageChange>();

        public ICollection<CrmDiscussion> Discussions { get; set; } = new List<CrmDiscussion>();

        public ICollection<CrmAttachment> Attachments { get; set; } = new List<CrmAttachment>();

        /// <summary>Contacts besides <see cref="ContactId"/>, in display order.</summary>
        public ICollection<PotentialContact> AdditionalContacts { get; set; } = new List<PotentialContact>();

        public ICollection<CrmFollow> Follows { get; set; } = new List<CrmFollow>();
    }
}
