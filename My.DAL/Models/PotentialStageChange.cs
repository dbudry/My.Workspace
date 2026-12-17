using System.ComponentModel.DataAnnotations;

namespace My.DAL.Models
{
    /// <summary>
    /// One move of a potential from a stage to another. Stage names are copied in, not linked,
    /// so the history stays readable after a stage is renamed or deleted.
    /// </summary>
    public class PotentialStageChange
    {
        public string PotentialStageChangeId { get; set; } = null!;

        public string PotentialId { get; set; } = null!;
        public Potential? Potential { get; set; }

        [MaxLength(50)]
        public string? FromStageName { get; set; }

        [Required, MaxLength(50)]
        public string ToStageName { get; set; } = null!;

        public DateTimeOffset ChangedAt { get; set; }

        [MaxLength(450)]
        public string? ChangedByUserId { get; set; }
    }
}
