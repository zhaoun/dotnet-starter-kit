using System.Runtime.CompilerServices;
using FSH.Framework.Web.Modules;

// Order 910 — after Licensing (900) and after every module that exists today, so the Owner console's
// diagnostics are mapped last and can describe a pipeline that is already fully assembled.
[assembly: FshModule(typeof(FSH.Modules.Private.Owner.OwnerModule), 910)]
[assembly: InternalsVisibleTo("Private.Tests")]
