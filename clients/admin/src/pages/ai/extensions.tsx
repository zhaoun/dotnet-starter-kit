import { useTranslation } from "react-i18next";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { LoaderCircle, PackageOpen, Puzzle } from "lucide-react";
import { toast } from "sonner";
import {
  getAiExtensions,
  setAiExtensionEnabled,
  type AiExtensionCapabilityDto,
  type AiExtensionDto,
} from "@/api/ai-extensions";
import { ApiRequestError, describeError } from "@/lib/api-client";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent } from "@/components/ui/card";
import { Skeleton } from "@/components/ui/skeleton";
import { Switch } from "@/components/ui/switch";
import { EntityPageHeader, ErrorBand } from "@/components/list";

const QUERY_KEY = ["ai", "extensions"] as const;

const LIST_LABELS = {
  triggers: "extensions.capability.triggers",
  inputs: "extensions.capability.inputs",
  outputs: "extensions.capability.outputs",
  environment: "extensions.capability.environment",
  permissions: "extensions.capability.permissions",
  tools: "extensions.capability.tools",
  scripts: "extensions.capability.scripts",
  steps: "extensions.capability.steps",
  validation: "extensions.capability.validation",
} as const;

type ListField = keyof typeof LIST_LABELS;

export function AiExtensionsPage() {
  const { t } = useTranslation("ai");
  const queryClient = useQueryClient();
  const query = useQuery({ queryKey: QUERY_KEY, queryFn: getAiExtensions });
  const extensions = query.data ?? [];

  const mutation = useMutation({
    mutationFn: ({ extensionId, enabled }: { extensionId: string; enabled: boolean }) =>
      setAiExtensionEnabled(extensionId, { enabled }),
    onSuccess: (updated, { extensionId }) => {
      queryClient.setQueryData<AiExtensionDto[]>(QUERY_KEY, (current) =>
        current?.map((extension) => (extension.id === extensionId ? updated : extension)),
      );
      void queryClient.invalidateQueries({ queryKey: QUERY_KEY });
      toast.success(t(updated.enabled ? "extensions.enabledToast" : "extensions.disabledToast", { name: updated.name }));
    },
    onError: (error) => {
      toast.error(error instanceof ApiRequestError ? describeError(error) : t("extensions.saveError"));
    },
  });

  return (
    <div className="space-y-6">
      <EntityPageHeader
        icon={Puzzle}
        title={t("extensions.title")}
        description={t("extensions.description")}
      />

      {query.isLoading ? (
        <div role="status" aria-busy="true" aria-label={t("extensions.loading")} className="space-y-4">
          <span className="sr-only">{t("extensions.loading")}</span>
          {Array.from({ length: 3 }, (_, index) => (
            <Skeleton key={index} className="h-64 w-full rounded-xl" />
          ))}
        </div>
      ) : query.isError ? (
        <div className="space-y-3">
          <ErrorBand
            kind={t("extensions.errorTitle")}
            message={query.error instanceof ApiRequestError ? describeError(query.error) : t("extensions.loadError")}
          />
          <Button variant="outline" size="sm" onClick={() => void query.refetch()}>
            {t("extensions.retry")}
          </Button>
        </div>
      ) : extensions.length === 0 ? (
        <div role="status" className="flex flex-col items-center gap-3 rounded-xl border border-[var(--color-border)] bg-[var(--color-card)] px-6 py-16 text-center">
          <PackageOpen className="size-8 text-[var(--color-muted-foreground)]" aria-hidden />
          <h2 className="text-base font-semibold">{t("extensions.emptyTitle")}</h2>
          <p className="max-w-md text-sm text-[var(--color-muted-foreground)]">{t("extensions.emptyDescription")}</p>
        </div>
      ) : (
        <div className="space-y-4">
          {extensions.map((extension) => {
            const isSaving = mutation.isPending && mutation.variables?.extensionId === extension.id;
            return (
              <Card key={extension.id}>
                <CardContent className="space-y-5 pt-6">
                  <div className="flex flex-col gap-4 sm:flex-row sm:items-start sm:justify-between">
                    <div className="min-w-0 space-y-2">
                      <div className="flex flex-wrap items-center gap-2">
                        <h2 className="break-words text-lg font-semibold">{extension.name}</h2>
                        <Badge variant={extension.enabled ? "success" : "default"}>
                          {t(extension.enabled ? "extensions.enabled" : "extensions.disabled")}
                        </Badge>
                        {extension.builtIn && <Badge variant="outline">{t("extensions.builtIn")}</Badge>}
                      </div>
                      <p className="max-w-3xl text-sm text-[var(--color-muted-foreground)]">{extension.description}</p>
                      <div className="flex flex-wrap gap-x-4 gap-y-1 text-xs text-[var(--color-muted-foreground)]">
                        <span>{t("extensions.version", { version: extension.version })}</span>
                        <span>{t("extensions.updatedAt", { date: extension.updatedAtUtc ?? t("extensions.notUpdated") })}</span>
                      </div>
                    </div>
                    <div className="flex shrink-0 items-center gap-3">
                      {isSaving && (
                        <span role="status" className="flex items-center gap-1.5 text-xs text-[var(--color-muted-foreground)]">
                          <LoaderCircle className="size-3.5 animate-spin" aria-hidden />
                          {t("extensions.saving", { name: extension.name })}
                        </span>
                      )}
                      <Switch
                        checked={extension.enabled}
                        disabled={mutation.isPending}
                        onCheckedChange={(enabled) => mutation.mutate({ extensionId: extension.id, enabled })}
                        aria-label={t("extensions.toggle", { name: extension.name })}
                      />
                    </div>
                  </div>

                  <dl className="grid gap-2 border-t border-[var(--color-border)] pt-4 text-xs sm:grid-cols-[auto_1fr]">
                    <dt className="font-medium text-[var(--color-muted-foreground)]">{t("extensions.extensionId")}</dt>
                    <dd className="break-all font-mono">{extension.id}</dd>
                    <dt className="font-medium text-[var(--color-muted-foreground)]">{t("extensions.fingerprint")}</dt>
                    <dd className="break-all font-mono">{extension.fingerprint}</dd>
                  </dl>

                  <CapabilityContracts capabilities={extension.capabilities} />
                </CardContent>
              </Card>
            );
          })}
        </div>
      )}
    </div>
  );
}

function CapabilityContracts({ capabilities }: { capabilities: AiExtensionCapabilityDto[] }) {
  const { t } = useTranslation("ai");
  if (capabilities.length === 0) {
    return <p className="text-sm text-[var(--color-muted-foreground)]">{t("extensions.noCapabilities")}</p>;
  }

  return (
    <section className="space-y-4 border-t border-[var(--color-border)] pt-4" aria-label={t("extensions.capabilityContract")}>
      <h3 className="text-sm font-semibold">{t("extensions.capabilityContract")}</h3>
      {capabilities.map((capability) => (
        <div key={capability.id} className="space-y-3 rounded-lg bg-[var(--color-muted)]/40 p-4">
          <div className="flex flex-wrap items-center gap-2">
            <h4 className="break-all font-mono text-sm font-medium">{capability.id}</h4>
            <Badge variant="outline">{capability.kind}</Badge>
          </div>
          <dl className="grid gap-x-4 gap-y-3 sm:grid-cols-2">
            {(Object.keys(LIST_LABELS) as ListField[]).map((field) => (
              <ContractField key={field} label={t(LIST_LABELS[field])} values={capability[field]} />
            ))}
            <ContractField label={t("extensions.capability.skill")} values={[capability.skill]} />
            <ContractField label={t("extensions.capability.recovery")} values={[capability.recovery]} />
            <ContractField label={t("extensions.capability.autonomy")} values={[capability.autonomy]} />
          </dl>
        </div>
      ))}
    </section>
  );
}

function ContractField({ label, values }: { label: string; values: string[] }) {
  const { t } = useTranslation("ai");
  const present = values.filter((value) => value.trim().length > 0);
  return (
    <div className="min-w-0 space-y-1.5">
      <dt className="text-[11px] font-semibold uppercase tracking-wide text-[var(--color-muted-foreground)]">{label}</dt>
      <dd className="flex flex-wrap gap-1.5">
        {present.length === 0 ? (
          <span className="text-xs text-[var(--color-muted-foreground)]">{t("extensions.none")}</span>
        ) : (
          present.map((value, index) => (
            <span key={`${value}-${index}`} className="max-w-full break-words rounded border border-[var(--color-border)] bg-[var(--color-card)] px-2 py-0.5 font-mono text-[11px]">
              {value}
            </span>
          ))
        )}
      </dd>
    </div>
  );
}
