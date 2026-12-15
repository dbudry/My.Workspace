using System.ComponentModel.DataAnnotations;

namespace My.DAL.Models
{
    /// <summary>
    /// An additional contact on a potential. The main contact stays in <see cref="Potential.ContactId"/>;
    /// these are the others, in the order the user listed them. ContactId has no foreign key for the same
    /// reason as <see cref="Potential.ContactId"/>; delete paths remove the rows first.
    /// </summary>
    public class PotentialContact
    {
        public string PotentialId { get; set; } = null!;
        public Potential? Potential { get; set; }

        [Required, MaxLength(450)]
        public string ContactId { get; set; } = null!;

        public int SortOrder { get; set; }
    }
}
