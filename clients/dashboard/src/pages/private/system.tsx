import { useTranslation } from "react-i18next";
import { useQuery } from "@tanstack/react-query";
import { getDeploymentInfo } from "@/api/system";

export function SystemPage() {
  const { t } = useTranslation("system");
  const info = useQuery({ queryKey: ["system", "deployment"], queryFn: getDeploymentInfo });
  const data = info.data;

  return (
    <div className="space-y-6">
      <header className="space-y-1">
        <h1 className="text-2xl font-semibold">{t("private.system.title")}</h1>
        <p className="text-sm opacity-70">{t("private.system.description")}</p>
      </header>

      <section className="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <Row label={t("private.system.productVersion")} value={data?.productVersion} />
        <Row label={t("private.system.build")} value={data?.informationalVersion} />
        <Row label={t("private.system.runtime")} value={data?.runtimeVersion} />
        <Row label={t("private.system.os")} value={data?.operatingSystem} />
      </section>

      <section className="space-y-2">
        <h2 className="text-sm font-semibold">{t("private.system.data")}</h2>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Row label={t("private.system.provider")} value={data?.databaseProvider} />
          <Row label={t("private.system.database")} value={data?.databaseName} />
          <Row label={t("private.system.migrationsAssembly")} value={data?.coreMigrationsAssembly} />
          <Row label="Redis" value={data ? (data.redisConfigured ? t("private.system.redisConfigured") : t("private.system.redisLocal")) : undefined} />
        </div>
      </section>

      <section className="space-y-2">
        <h2 className="text-sm font-semibold">{t("private.system.mail")}</h2>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Row label={t("private.system.smtp")} value={data ? (data.smtpConfigured ? t("private.system.smtpConfigured") : t("private.system.smtpMissing")) : undefined} />
          <Row label={t("private.system.fromAddress")} value={data?.mailFrom} />
        </div>
      </section>

      <section className="space-y-2">
        <h2 className="text-sm font-semibold">{t("private.system.storage")}</h2>
        <div className="grid grid-cols-1 gap-3 sm:grid-cols-2">
          <Row label={t("private.system.provider")} value={data?.storageProvider} />
          <Row label={t("private.system.bucket")} value={data?.storageBucket} />
          <Row label={t("private.system.credentials")} value={data ? (data.storageCredentialsConfigured ? t("private.system.credentialsConfigured") : t("private.system.credentialsMissing")) : undefined} />
        </div>
      </section>

      <p className="text-xs opacity-70">
        {t("private.system.schemaReadinessPre")} <code>/health/ready</code>; {t("private.system.schemaReadinessPost")}{" "}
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
