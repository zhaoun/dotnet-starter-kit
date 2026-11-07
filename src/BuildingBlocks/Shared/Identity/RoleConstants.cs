using System.Collections.ObjectModel;

namespace FSH.Framework.Shared.Constants;

public static class RoleConstants
{
    public const string Admin = nameof(Admin);
    public const string Basic = nameof(Basic);

    // The private/on-prem edition's role pair. They are NOT added to DefaultRoles: that list is what
    // the SaaS seeder consumes (Admin + Basic), and it must stay exactly that. The private edition
    // seeds Owner/User through its own IIdentitySeedPolicy, and reuses the framework's system-role
    // protection - which is keyed off IsDefault - so deleting/renaming those roles is refused here too.
    public const string Owner = nameof(Owner);
    public const string User = nameof(User);

    /// <summary>
    /// The base roles provided by the framework, as consumed by the SaaS seeder.
    /// </summary>
    public static IReadOnlyList<string> DefaultRoles { get; } = new ReadOnlyCollection<string>(new[]
    {
        Admin,
        Basic
    });

    /// <summary>
    /// Determines whether the role is a framework-defined default. Covers the SaaS pair
    /// (<see cref="Admin"/>/<see cref="Basic"/>) and the private-edition pair
    /// (<see cref="Owner"/>/<see cref="User"/>), so system-role protection applies to both editions
    /// even though only the SaaS roles come from <see cref="DefaultRoles"/>.
    /// </summary>
    public static bool IsDefault(string roleName) =>
        DefaultRoles.Contains(roleName)
        || roleName == Owner
        || roleName == User;
}