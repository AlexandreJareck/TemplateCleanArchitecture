#nullable disable
using Microsoft.AspNetCore.Identity;

namespace Template.Infrastructure.Identity.Models;
public class ApplicationUser : IdentityUser<Guid>
{
    public string Name { get; set; }
    public DateTime Created { get; set; } = DateTime.UtcNow;

    /// <summary>USR-002: the password is temporary; the user holds no permission until it is changed.</summary>
    public bool MustChangePassword { get; set; }
}
