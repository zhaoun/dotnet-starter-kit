namespace FSH.Modules.Multitenancy;

/// <summary>
/// Tenant validity knobs (config section <c>"Billing"</c>): the plan a tenant falls back to when
/// created without one, how long past <c>ValidUpto</c> a tenant keeps working before being
/// hard-blocked, and the reminder lead time used by the expiry scan.
///
/// This type deliberately lives in the CORE plane even though its section is called <c>Billing</c>:
/// <c>GetTenantStatus</c> — a core endpoint the tenant dashboard reads, in every edition — needs
/// <see cref="GracePeriodDays"/> to compute the Active / InGrace / Expired badge. The plan and term
/// knobs (<see cref="DefaultPlanKey"/>) are only consumed by the platform lifecycle handlers in
/// <c>Modules.Multitenancy.Management</c>, and no billing runtime ships in the private edition.
///
/// <see cref="SectionName"/> stays <c>"Billing"</c> because the shipped appsettings files — and
/// Identity's <c>TenantGraceOptions</c>, which binds the same section — use that wire format.
/// </summary>
public sealed class TenantValidityOptions
{
    public const string SectionName = "Billing";

    /// <summary>Plan key assigned when CreateTenant is called without an explicit plan.</summary>
    public string DefaultPlanKey { get; set; } = "free";

    /// <summary>Days past <c>ValidUpto</c> during which requests/logins still succeed.</summary>
    public int GracePeriodDays { get; set; } = 7;

    /// <summary>How many days before <c>ValidUpto</c> the daily scan starts sending "nearing expiry" reminders.</summary>
    public int ExpiryNotificationLeadDays { get; set; } = 7;
}
