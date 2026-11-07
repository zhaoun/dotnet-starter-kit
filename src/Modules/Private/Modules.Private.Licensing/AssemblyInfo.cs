using System.Runtime.CompilerServices;
using FSH.Framework.Web.Modules;

// Order 900 — higher than every module that exists today (the maximum is Chat at 800), so the license
// gate is the last module middleware registered and the last MapEndpoints pass in the pipeline.
[assembly: FshModule(typeof(FSH.Modules.Private.Licensing.LicensingModule), 900)]
[assembly: InternalsVisibleTo("Private.Tests")]
// The vendor signer must canonicalize the payload with this exact code, not with a second copy that can
// drift: a signer/verifier mismatch is invisible until a paying customer's license stops working.
[assembly: InternalsVisibleTo("FSH.Licensing.Signer")]
