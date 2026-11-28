import { useEffect } from "react";
import { useForm, useWatch } from "react-hook-form";
import { zodResolver } from "@hookform/resolvers/zod";
import { z } from "zod";
import { useTranslation } from "react-i18next";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Bot, RotateCcw, Save } from "lucide-react";
import { toast } from "sonner";
import {
  getAiOperatorSettings,
  updateAiOperatorSettings,
  type AiOperatorSettingsDto,
} from "@/api/ai-settings";
import { describeError } from "@/lib/api-client";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Badge } from "@/components/ui/badge";
import {
  EntityPageHeader,
  ErrorBand,
  Field,
  LoadingRow,
  SettingsSection,
} from "@/components/list";

type SettingsForm = { maxIterations: number };

export function AiSettingsPage() {
  const { t } = useTranslation("ai");
  const queryClient = useQueryClient();
  const settings = useQuery({
    queryKey: ["ai", "operator", "settings"],
    queryFn: getAiOperatorSettings,
  });

  const save = useMutation({
    mutationFn: (maxIterations: number | null) => updateAiOperatorSettings(maxIterations),
    onSuccess: async (saved) => {
      queryClient.setQueryData<AiOperatorSettingsDto>(["ai", "operator", "settings"], saved);
      await queryClient.invalidateQueries({ queryKey: ["ai", "operator", "settings"] });
      toast.success(t("settings.saved"));
    },
    onError: (error) => toast.error(describeError(error)),
  });

  if (settings.isLoading) return <LoadingRow label={t("settings.loading")} />;
  if (settings.isError) return <ErrorBand message={describeError(settings.error)} />;
  if (!settings.data) return null;

  return (
    <div className="space-y-6">
      <EntityPageHeader
        icon={Bot}
        title={t("settings.title")}
        description={t("settings.description")}
      />

      <SettingsSection
        title={t("settings.runtime.title")}
        description={t("settings.runtime.description")}
      >
        <SettingsFormContent
          settings={settings.data}
          saving={save.isPending}
          onSave={(value) => save.mutate(value)}
          onReset={() => save.mutate(null)}
        />
      </SettingsSection>

      <p className="text-xs leading-relaxed text-[var(--color-muted-foreground)]">
        {t("settings.runtime.note")}
      </p>
    </div>
  );
}

function SettingsFormContent({
  settings,
  saving,
  onSave,
  onReset,
}: {
  settings: AiOperatorSettingsDto;
  saving: boolean;
  onSave: (value: number | null) => void;
  onReset: () => void;
}) {
  const { t } = useTranslation("ai");
  const schema = z.object({
    maxIterations: z
      .number({ error: t("settings.validation.number") })
      .int()
      .min(settings.minimumIterations, t("settings.validation.range"))
      .max(settings.maximumIterations, t("settings.validation.range")),
  });
  const form = useForm<SettingsForm>({
    resolver: zodResolver(schema),
    defaultValues: { maxIterations: settings.maxIterations },
  });

  useEffect(() => {
    form.reset({ maxIterations: settings.maxIterations });
  }, [form, settings.maxIterations]);

  const value = useWatch({ control: form.control, name: "maxIterations" });
  const isDirty = value !== settings.maxIterations;

  return (
    <form
      className="space-y-5"
      noValidate
      onSubmit={form.handleSubmit(({ maxIterations }) => onSave(maxIterations))}
    >
      <div className="flex flex-wrap items-center gap-2">
        <Badge variant={settings.isDatabaseOverride ? "info" : "muted"}>
          {settings.isDatabaseOverride ? t("settings.source.database") : t("settings.source.configuration")}
        </Badge>
        {settings.updatedAtUtc && (
          <span className="text-xs text-[var(--color-muted-foreground)]">
            {t("settings.updatedAt", {
              time: new Date(settings.updatedAtUtc).toLocaleString(),
            })}
          </span>
        )}
      </div>

      <Field
        id="ai-max-iterations"
        label={t("settings.maxIterations")}
        hint={t("settings.maxIterationsHint", {
          min: settings.minimumIterations,
          max: settings.maximumIterations,
          default: settings.configuredDefault,
        })}
        error={form.formState.errors.maxIterations?.message}
      >
        <Input
          id="ai-max-iterations"
          type="number"
          min={settings.minimumIterations}
          max={settings.maximumIterations}
          step={1}
          disabled={saving}
          aria-invalid={Boolean(form.formState.errors.maxIterations)}
          {...form.register("maxIterations", { valueAsNumber: true })}
        />
      </Field>

      <div className="flex flex-wrap gap-2">
        <Button type="submit" disabled={saving || !isDirty}>
          <Save className="mr-1.5 size-4" />
          {saving ? t("settings.saving") : t("settings.save")}
        </Button>
        <Button
          type="button"
          variant="outline"
          disabled={saving || !settings.isDatabaseOverride}
          onClick={onReset}
        >
          <RotateCcw className="mr-1.5 size-4" />
          {t("settings.reset")}
        </Button>
      </div>
    </form>
  );
}
