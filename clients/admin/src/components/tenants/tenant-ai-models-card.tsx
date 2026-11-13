import { useMemo, useState } from "react";
import { useTranslation } from "react-i18next";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { toast } from "sonner";
import { Loader2, Save, Sparkles } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Badge } from "@/components/ui/badge";
import { Select } from "@/components/ui/select";
import { ErrorBand, LoadingRow, SettingsSection } from "@/components/list";
import {
  getTenantAiModels,
  updateTenantAiModels,
  type AiTenantModelsDto,
  type UpdateTenantAiModelsInput,
} from "@/api/ai-models";
import { ApiRequestError } from "@/lib/api-client";
import { cn } from "@/lib/cn";

/**
 * TenantAiModelsCard — operator-facing model access editor for a single tenant.
 *
 * Scopes every API call to `tenantId` via the `tenant:` header override, like TenantBrandingCard:
 * the endpoints are current-tenant-scoped server-side and only root operators get past the
 * override middleware. No saved row means the tenant inherits the whole platform catalog;
 * saving an empty selection disables AI for the tenant.
 */
export function TenantAiModelsCard({ tenantId }: { tenantId: string }) {
  const { t } = useTranslation("tenants");
  const queryClient = useQueryClient();

  const queryKey = useMemo(() => ["tenant", tenantId, "ai-models"] as const, [tenantId]);

  const modelsQuery = useQuery({
    queryKey,
    queryFn: () => getTenantAiModels(tenantId),
    refetchOnWindowFocus: true,
  });

  const [draft, setDraft] = useState<UpdateTenantAiModelsInput | null>(null);

  // Seed the draft from the server payload, replacing it on every fresh fetch so other operators'
  // edits land in the editor (same "adjusting state during render" pattern as TenantBrandingCard).
  const [seededFrom, setSeededFrom] = useState<AiTenantModelsDto | undefined>(undefined);
  if (modelsQuery.data && modelsQuery.data !== seededFrom) {
    setSeededFrom(modelsQuery.data);
    setDraft({
      allowedModels: modelsQuery.data.allowedModels,
      defaultModel: modelsQuery.data.defaultModel,
    });
  }

  const saveMutation = useMutation({
    mutationFn: (input: UpdateTenantAiModelsInput) => updateTenantAiModels(tenantId, input),
    onSuccess: () => {
      toast.success(t("detail.aiModels.toast.saved"));
      void queryClient.invalidateQueries({ queryKey });
    },
    onError: (err) =>
      toast.error(t("detail.aiModels.toast.saveFailed"), {
        description: apiErr(err, t("detail.aiModels.unknownError")),
      }),
  });

  if (modelsQuery.isLoading) {
    return (
      <SettingsSection title={t("detail.aiModels.title")} icon={Sparkles}>
        <LoadingRow label={t("detail.aiModels.loading")} />
      </SettingsSection>
    );
  }

  if (modelsQuery.isError) {
    return (
      <SettingsSection title={t("detail.aiModels.title")} icon={Sparkles}>
        <ErrorBand message={apiErr(modelsQuery.error, t("detail.aiModels.unknownError"))} />
      </SettingsSection>
    );
  }

  const server = modelsQuery.data;
  if (!server || !draft) return null;

  const dirty =
    server.defaultModel !== draft.defaultModel ||
    server.allowedModels.length !== draft.allowedModels.length ||
    draft.allowedModels.some((id) => !server.allowedModels.includes(id));

  const toggle = (id: string) =>
    setDraft((d) => {
      if (!d) return d;
      const has = d.allowedModels.includes(id);
      return {
        allowedModels: has ? d.allowedModels.filter((m) => m !== id) : [...d.allowedModels, id],
        // Unchecking the default model clears it — the server rejects a default outside the list.
        defaultModel: has && d.defaultModel === id ? null : d.defaultModel,
      };
    });

  const defaultOptions = server.catalog
    .filter((item) => draft.allowedModels.includes(item.id))
    .map((item) => ({ value: item.id, label: item.displayName, hint: item.id }));

  const footer = (
    <div className="flex flex-wrap items-center justify-between gap-2">
      <div className="flex items-center gap-2">
        {server.isInherited && !dirty && (
          <Badge variant="outline" className="font-mono uppercase tracking-[0.14em]">
            {t("detail.aiModels.inherited")}
          </Badge>
        )}
        {dirty && (
          <Badge variant="warning" className="font-mono uppercase tracking-[0.14em]">
            {t("detail.aiModels.unsaved")}
          </Badge>
        )}
      </div>
      <div className="flex items-center gap-2">
        <Button
          type="button"
          variant="ghost"
          onClick={() =>
            setDraft({ allowedModels: server.allowedModels, defaultModel: server.defaultModel })
          }
          disabled={!dirty || saveMutation.isPending}
        >
          {t("detail.aiModels.discard")}
        </Button>
        <Button
          type="button"
          variant="signal"
          onClick={() => saveMutation.mutate(draft)}
          disabled={!dirty || saveMutation.isPending}
        >
          {saveMutation.isPending ? (
            <Loader2 className="mr-1.5 h-3.5 w-3.5 animate-spin" />
          ) : (
            <Save className="mr-1.5 h-3.5 w-3.5" />
          )}
          {saveMutation.isPending ? t("detail.aiModels.saving") : t("detail.aiModels.save")}
        </Button>
      </div>
    </div>
  );

  return (
    <SettingsSection
      title={t("detail.aiModels.title")}
      icon={Sparkles}
      description={t("detail.aiModels.description")}
      footer={footer}
    >
      {server.catalog.length === 0 ? (
        <p className="py-4 text-[12.5px] text-[var(--color-muted-foreground)]">
          {t("detail.aiModels.emptyCatalog")}
        </p>
      ) : (
        <div className="space-y-4">
          <ul className="grid grid-cols-1 divide-y divide-[var(--color-border)] sm:grid-cols-2 sm:divide-y-0">
            {server.catalog.map((item) => {
              const checked = draft.allowedModels.includes(item.id);
              return (
                <li
                  key={item.id}
                  className="border-b border-[oklch(from_var(--color-border)_l_c_h_/_0.5)] last:border-b-0"
                >
                  <label
                    className={cn(
                      "flex cursor-pointer items-start gap-3 px-4 py-3 text-[12.5px] transition-colors",
                      checked
                        ? "bg-[oklch(from_var(--color-primary)_l_c_h_/_0.04)] hover:bg-[oklch(from_var(--color-primary)_l_c_h_/_0.07)]"
                        : "hover:bg-[var(--color-accent)]",
                    )}
                  >
                    <span
                      aria-hidden
                      className={cn(
                        "mt-0.5 grid size-4 shrink-0 place-items-center rounded border transition-all",
                        checked
                          ? "border-[var(--color-primary)] bg-[var(--color-primary)] text-[var(--color-primary-foreground)]"
                          : "border-[var(--color-input)] bg-transparent",
                      )}
                    >
                      {checked && (
                        <svg width="10" height="10" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="3" strokeLinecap="round" strokeLinejoin="round" aria-hidden><polyline points="20 6 9 17 4 12"/></svg>
                      )}
                    </span>
                    <input
                      type="checkbox"
                      checked={checked}
                      onChange={() => toggle(item.id)}
                      className="sr-only"
                      aria-label={item.displayName}
                    />
                    <div className="min-w-0 flex-1">
                      <div className="flex flex-wrap items-baseline gap-1.5">
                        <span
                          className={cn(
                            "text-[13px] font-medium",
                            checked
                              ? "text-[var(--color-foreground)]"
                              : "text-[var(--color-muted-foreground)]",
                          )}
                        >
                          {item.displayName}
                        </span>
                        <span className="font-mono text-[11px] text-[var(--color-muted-foreground)]">
                          {item.id}
                        </span>
                        {!item.isConfigured && (
                          <Badge variant="outline" className="font-mono uppercase tracking-[0.1em]">
                            {t("detail.aiModels.notConfigured")}
                          </Badge>
                        )}
                      </div>
                    </div>
                  </label>
                </li>
              );
            })}
          </ul>

          {draft.allowedModels.length === 0 && (
            <p className="text-[12.5px] text-[var(--color-warning)]">
              {t("detail.aiModels.disabledWarning")}
            </p>
          )}

          <Select
            label={t("detail.aiModels.defaultLabel")}
            value={draft.defaultModel ?? ""}
            onChange={(value) =>
              setDraft((d) => (d ? { ...d, defaultModel: value || null } : d))
            }
            options={defaultOptions}
            placeholder={t("detail.aiModels.defaultNone")}
            disabled={draft.allowedModels.length === 0}
            minWidth="16rem"
          />
        </div>
      )}
    </SettingsSection>
  );
}

function apiErr(err: unknown, fallback: string): string {
  if (err instanceof ApiRequestError) {
    return err.problem?.detail ?? err.problem?.title ?? err.message;
  }
  if (err instanceof Error) return err.message;
  return fallback;
}