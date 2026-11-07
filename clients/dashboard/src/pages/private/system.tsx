import { useQuery } from "@tanstack/react-query";
import { getDeploymentInfo } from "@/api/system";

/**
 * Private-edition System settings page: what is running and how it is wired.
 *
 * Read-only on purpose. Editing SMTP or object storage from the browser would mean persisting those
 * secrets to a file on the customer's disk, which is a weaker store than the environment variables and
 * secret managers the deployment already has; so this surface reports the effective configuration with
 * credentials masked as booleans, and changing it stays a configuration act.
 */
export function SystemPage() {
  const info = useQuery({ queryKey: ["system", "deployment"], queryFn: getDeploymentInfo });
  const data = info.data;

  return (
    <div className="space-y-6">
      <header className="space-y-1">
        <h1 className="text-2xl font-semibold">System</h1>
        <p className="text-sm opacity-70">
          Version and integration status for this installation. Credential values are never displayed —
          only whether they are set — so this page can be screenshotted into a support ticket.
        </p>
      </header>

      <section className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Row label="Product version" value={data?.productVersion} />
        <Row label="Build" value={data?.informationalVersion} />
        <Row label=".NET runtime" value={data?.runtimeVersion} />
        <Row label="Operating system" value={data?.operatingSystem} />
      </section>

      <section className="space-y-2">
        <h2 className="text-sm font-semibold">Data</h2>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Row label="Provider" value={data?.databaseProvider} />
          <Row label="Database" value={data?.databaseName} />
          <Row label="Migrations assembly" value={data?.coreMigrationsAssembly} />
          <Row label="Redis" value={data ? (data.redisConfigured ? "configured" : "not configured (in-process cache)") : undefined} />
        </div>
      </section>

      <section className="space-y-2">
        <h2 className="text-sm font-semibold">Outbound mail</h2>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Row label="SMTP" value={data ? (data.smtpConfigured ? "configured" : "not configured — mail is skipped") : undefined} />
          <Row label="From address" value={data?.mailFrom} />
        </div>
      </section>

      <section className="space-y-2">
        <h2 className="text-sm font-semibold">File storage</h2>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Row label="Provider" value={data?.storageProvider} />
          <Row label="Bucket" value={data?.storageBucket} />
          <Row label="Credentials" value={data ? (data.storageCredentialsConfigured ? "configured" : "not configured") : undefined} />
        </div>
      </section>

      <p className="text-xs opacity-70">
        Schema readiness (including whether a migration is still pending) is reported by the Health page,
        which reads <code>/health/ready</code>; the licence itself lives at{" "}
        <code>{data?.licenseEndpoint ?? "/api/v1/licensing"}</code>.
      </p>
    </div>
  );
}

function Row({ label, value }: { label: string; value?: string | null }) {
  return (
    <div className="rounded-xl border bg-card p-3">
      <div className="text-xs uppercase tracking-wide opacity-60">{label}</div>
      <div className="mt-1 break-words text-sm font-medium">{value || "—"}</div>
    </div>
  );
}
