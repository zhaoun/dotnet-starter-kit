import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useQuery } from "@tanstack/react-query";
import { Bot, RefreshCw } from "lucide-react";
import { getPlatformUsage, getProviderBalance } from "@/api/ai-monitoring";
import { describeError } from "@/lib/api-client";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Badge } from "@/components/ui/badge";
import { EntityPageHeader, ErrorBand, SettingsSection, Stat, StatStrip } from "@/components/list";
import { cn } from "@/lib/cn";

const REFRESH_INTERVAL_MS = 60_000;
const DEFAULT_PROVIDER = "deepseek";

const fmt = (n: number) => n.toLocaleString();

export function AiMonitoringPage() {
  const { t } = useTranslation("ai");
  const [providerInput, setProviderInput] = useState(DEFAULT_PROVIDER);
  const [providerId, setProviderId] = useState(DEFAULT_PROVIDER);

  const balance = useQuery({
    queryKey: ["ai", "balance", providerId],
    queryFn: () => getProviderBalance(providerId),
    enabled: providerId.trim().length > 0,
    refetchInterval: REFRESH_INTERVAL_MS,
    refetchOnWindowFocus: false,
    retry: 1,
  });

  const usage = useQuery({
    queryKey: ["ai", "usage"],
    queryFn: getPlatformUsage,
    refetchInterval: REFRESH_INTERVAL_MS,
    refetchOnWindowFocus: false,
    retry: 1,
  });

  const isFetching = balance.isFetching || usage.isFetching;
  const refetchAll = () => {
    void balance.refetch();
    void usage.refetch();
  };
  const applyProvider = () => setProviderId(providerInput.trim() || DEFAULT_PROVIDER);

  const b = balance.data;
  const u = usage.data;

  return (
    <div className="space-y-8">
      <EntityPageHeader
        icon={Bot}
        title={t("title")}
        description={t("description", { seconds: REFRESH_INTERVAL_MS / 1000 })}
      >
        <Button variant="outline" size="sm" disabled={isFetching} onClick={refetchAll} className="flex-1 sm:flex-none">
          <RefreshCw className={cn("mr-1.5 h-3.5 w-3.5", isFetching && "animate-spin")} />
          {t("refresh")}
        </Button>
      </EntityPageHeader>

      <SettingsSection title={t("provider.section")} description={t("provider.sectionDescription")}>
        <div className="mb-4 flex flex-col gap-2 sm:flex-row sm:items-center">
          <label className="meta text-[var(--color-muted-foreground)]" htmlFor="ai-provider-id">
            {t("provider.idLabel")}
          </label>
          <Input
            id="ai-provider-id"
            value={providerInput}
            onChange={(e) => setProviderInput(e.target.value)}
            onKeyDown={(e) => {
              if (e.key === "Enter") applyProvider();
            }}
            onBlur={applyProvider}
            placeholder={t("provider.placeholder")}
            className="sm:max-w-xs"
          />
          <Button variant="outline" size="sm" onClick={applyProvider}>
            {t("provider.query")}
          </Button>
        </div>

        {balance.isError ? (
          <ErrorBand kind="balance" message={describeError(balance.error)} />
        ) : balance.isLoading ? (
          <div className="py-6 text-sm text-[var(--color-muted-foreground)]">{t("provider.loading")}</div>
        ) : b ? (
          <>
            <StatStrip cols={4}>
              <Stat
                label={t("provider.available")}
                value={
                  <Badge variant={b.isAvailable ? "success" : "danger"}>
                    {b.isAvailable ? t("provider.availableYes") : t("provider.availableNo")}
                  </Badge>
                }
                tone={b.isAvailable ? "success" : "danger"}
              />
              <Stat label={t("provider.total")} value={`${b.currency} ${b.totalBalance}`} tone="signal" />
              <Stat label={t("provider.granted")} value={`${b.currency} ${b.grantedBalance}`} />
              <Stat label={t("provider.toppedUp")} value={`${b.currency} ${b.toppedUpBalance}`} />
            </StatStrip>
            <div className="mt-2 text-[12px] text-[var(--color-muted-foreground)]">
              {t("provider.retrievedAt", { time: new Date(b.retrievedAtUtc).toLocaleString() })}
            </div>
          </>
        ) : (
          <div className="py-6 text-sm text-[var(--color-muted-foreground)]">{t("provider.empty")}</div>
        )}
      </SettingsSection>

      <SettingsSection title={t("usage.section")} description={t("usage.sectionDescription")}>
        {usage.isError ? (
          <ErrorBand kind="usage" message={describeError(usage.error)} />
        ) : usage.isLoading ? (
          <div className="py-6 text-sm text-[var(--color-muted-foreground)]">{t("usage.loading")}</div>
        ) : u ? (
          <div className="space-y-6">
            <StatStrip cols={3}>
              <Stat label={t("usage.input")} value={fmt(u.totalInputTokens)} />
              <Stat label={t("usage.output")} value={fmt(u.totalOutputTokens)} />
              <Stat label={t("usage.cached")} value={fmt(u.totalCachedReadTokens)} />
            </StatStrip>

            <div>
              <div className="meta mb-2 text-[var(--color-muted-foreground)]">{t("usage.byModel")}</div>
              {u.byModel.length === 0 ? (
                <EmptyRow text={t("usage.empty")} />
              ) : (
                <UsageTable
                  head={t("usage.model")}
                  rows={u.byModel.map((m) => ({
                    key: m.model,
                    input: m.inputTokens,
                    output: m.outputTokens,
                    cached: m.cachedReadTokens,
                    calls: m.callCount,
                  }))}
                />
              )}
            </div>

            <div>
              <div className="meta mb-2 text-[var(--color-muted-foreground)]">{t("usage.byDay")}</div>
              {u.byDay.length === 0 ? (
                <EmptyRow text={t("usage.empty")} />
              ) : (
                <UsageTable
                  head={t("usage.date")}
                  rows={u.byDay.map((d) => ({
                    key: d.date.slice(0, 10),
                    input: d.inputTokens,
                    output: d.outputTokens,
                    cached: d.cachedReadTokens,
                    calls: d.callCount,
                  }))}
                />
              )}
            </div>
          </div>
        ) : null}
      </SettingsSection>
    </div>
  );
}

function EmptyRow({ text }: { text: string }) {
  return <div className="py-4 text-sm text-[var(--color-muted-foreground)]">{text}</div>;
}

function UsageTable({
  head,
  rows,
}: {
  head: string;
  rows: { key: string; input: number; output: number; cached: number; calls: number }[];
}) {
  const { t } = useTranslation("ai");
  return (
    <div className="overflow-x-auto rounded-lg border border-[var(--color-border)]">
      <table className="w-full text-[13px]">
        <thead>
          <tr className="border-b border-[var(--color-border)] text-left text-[var(--color-muted-foreground)]">
            <th className="px-3 py-2 font-medium">{head}</th>
            <th className="px-3 py-2 text-right font-medium">{t("usage.input")}</th>
            <th className="px-3 py-2 text-right font-medium">{t("usage.output")}</th>
            <th className="px-3 py-2 text-right font-medium">{t("usage.cached")}</th>
            <th className="px-3 py-2 text-right font-medium">{t("usage.calls")}</th>
          </tr>
        </thead>
        <tbody className="font-mono tabular-nums">
          {rows.map((r) => (
            <tr key={r.key} className="border-b border-[var(--color-border)] last:border-0">
              <td className="px-3 py-2">{r.key}</td>
              <td className="px-3 py-2 text-right">{fmt(r.input)}</td>
              <td className="px-3 py-2 text-right">{fmt(r.output)}</td>
              <td className="px-3 py-2 text-right">{fmt(r.cached)}</td>
              <td className="px-3 py-2 text-right">{fmt(r.calls)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}