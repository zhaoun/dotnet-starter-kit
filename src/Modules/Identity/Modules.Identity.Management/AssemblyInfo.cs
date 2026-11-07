using FSH.Framework.Web.Modules;
using System.Runtime.CompilerServices;

// Order 101 = core Identity (100) + 1, so this half's registrations land immediately after core's.
// That keeps PermissionConstants._all in the exact sequence it had while impersonation lived in core.
[assembly: FshModule(typeof(FSH.Modules.Identity.Management.IdentityManagementModule), 101)]
[assembly: InternalsVisibleTo("Identity.Tests")]
