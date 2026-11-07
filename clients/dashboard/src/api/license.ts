import { apiFetch } from "@/lib/api-client";

export type LicenseState =
  | "Missing"
  | "Valid"
  | "NotYetValid"
  | "HardExpired"
  | "WrongDeployment"
  | "UnknownKey"
  | "InvalidSignature"
  | "Malformed";

// Mirrors FSH.Modules.Private.Licensing.Contracts.Dtos.LicenseStatusDto. Enums travel as names because
// the API registers JsonStringEnumConverter.
export type LicenseStatus = {
  state: LicenseState;
  reason: string;
  isReadOnly: boolean;
  isBlocked: boolean;
  deploymentId: string;
  edition?: string | null;
  modules: string[];
  seats: number;
  keyId?: string | null;
  issuedUtc?: string | null;
  notBeforeUtc?: string | null;
  hardExpiresUtc?: string | null;
  supportEndsUtc?: string | null;
  updatesEndsUtc?: string | null;
  hasSupportExpired: boolean;
  hasUpdatesExpired: boolean;
  checkedAtUtc: string;
};

export function getLicenseStatus(): Promise<LicenseStatus> {
  return apiFetch<LicenseStatus>("/api/v1/licensing/");
}

export function getDeploymentId(): Promise<{ deploymentId: string; state: LicenseState }> {
  return apiFetch<{ deploymentId: string; state: LicenseState }>("/api/v1/licensing/deployment-id");
}

/**
 * Installs a vendor-signed document. The request body IS the document, byte for byte: the endpoint reads
 * raw text rather than a wrapper object, so nothing here may re-serialize it — re-ordering the payload
 * would break the signature the vendor signed over.
 *
 * A rejected document leaves the installed license untouched and the response carries the reason, so the
 * caller must render the returned status rather than assume success.
 */
export function importLicense(documentText: string): Promise<LicenseStatus> {
  return apiFetch<LicenseStatus>("/api/v1/licensing/import", {
    method: "POST",
    body: documentText,
    headers: { "Content-Type": "application/json" },
  });
}
