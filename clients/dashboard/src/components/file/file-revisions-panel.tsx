import { useState } from "react";
import { useTranslation } from "react-i18next";
import type { TFunction } from "i18next";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Download, History, Loader2, RotateCcw, Upload } from "lucide-react";
import { toast } from "sonner";
import {
  FileAssetStatus,
  FileRevisionSource,
  FileRevisionStatus,
  getFileRevisionDownloadUrl,
  listFileRevisions,
  restoreFileRevision,
  type FileAssetDto,
  type FileRevisionDto,
  type FileRevisionSourceValue,
} from "@/api/files";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { ErrorBand } from "@/components/list";
import { formatBytes, useFileUpload } from "@/hooks/use-file-upload";
import { formatDateTimeMono } from "@/lib/list-helpers";
import { useUserDisplay } from "@/lib/use-user-display";
import { ApiRequestError } from "@/lib/api-client";

type Props = {
  file: FileAssetDto;
  canModify: boolean;
  categoryFor: (file: File) => string;
  allowedExtensions: string[];
  maxBytes: number;
  onCurrentChanged: (file: FileAssetDto) => void;
};

export function FileRevisionsPanel({
  file,
  canModify,
  categoryFor,
  allowedExtensions,
  maxBytes,
  onCurrentChanged,
}: Props) {
  const { t } = useTranslation("files");
  const queryClient = useQueryClient();
  const [page, setPage] = useState(1);
  const [note, setNote] = useState("");
  const [restoreNote, setRestoreNote] = useState("");
  const [confirmingRevisionId, setConfirmingRevisionId] = useState<string | null>(null);
  const pageSize = 20;

  const revisionsQuery = useQuery({
    queryKey: ["files", "revisions", file.id, page],
    queryFn: () => listFileRevisions(file.id, page, pageSize),
  });

  const upload = useFileUpload({
    ownerType: file.ownerType,
    ownerId: file.ownerId,
    category: categoryFor,
    visibility: file.visibility,
    allowedExtensions,
    maxBytes,
  });

  const restoreMutation = useMutation({
    mutationFn: (variables: { revisionId: string; note?: string; idempotencyKey: string }) =>
      restoreFileRevision(file.id, variables.revisionId, variables.note, variables.idempotencyKey),
    onSuccess: (dto) => {
      setConfirmingRevisionId(null);
      setRestoreNote("");
      void queryClient.invalidateQueries({ queryKey: ["files", "revisions", file.id] });
      onCurrentChanged(dto);
      toast.success(t("revisions.toastRestored", { version: dto.currentVersionNumber ?? 0 }));
    },
    onError: (error, variables) => {
      toast.error(t("revisions.toastRestoreFailed"), {
        description: error instanceof ApiRequestError ? error.problem?.detail ?? error.message : error.message,
      });
      if (variables.revisionId === confirmingRevisionId) {
        setConfirmingRevisionId(null);
      }
    },
  });

  const refreshAfterUpload = (dto: FileAssetDto) => {
    setNote("");
    void queryClient.invalidateQueries({ queryKey: ["files", "revisions", file.id] });
    onCurrentChanged(dto);
    toast.success(t("revisions.toastUploaded", { version: dto.currentVersionNumber ?? 0 }));
  };

  const data = revisionsQuery.data;

  return (
    <section className="space-y-4 rounded-xl border border-border bg-[var(--color-muted)] p-4">
      <div className="flex items-center justify-between gap-3">
        <div>
          <h3 className="flex items-center gap-2 text-sm font-semibold text-[var(--color-foreground)]">
            <History className="size-4" />
            {t("revisions.title")}
          </h3>
          <p className="mt-1 text-xs text-[var(--color-muted-foreground)]">{t("revisions.description")}</p>
        </div>
        {file.currentVersionNumber ? (
          <span className="rounded-full bg-[var(--color-primary)] px-2.5 py-1 text-[11px] font-semibold text-white">
            {t("revisions.currentBadge", { version: file.currentVersionNumber })}
          </span>
        ) : null}
      </div>

      {canModify && file.status === FileAssetStatus.Available ? (
        <div className="space-y-3 rounded-lg border border-[var(--color-border)] bg-[var(--color-card)] p-3">
          <Label htmlFor={`revision-note-${file.id}`} className="text-xs">
            {t("revisions.uploadNoteLabel")}
          </Label>
          <Input
            id={`revision-note-${file.id}`}
            value={note}
            onChange={(event) => setNote(event.target.value)}
            maxLength={500}
            placeholder={t("revisions.uploadNotePlaceholder")}
            disabled={upload.isUploading}
          />
          <div className="flex items-center justify-between gap-3">
            <span className="text-[11px] text-[var(--color-muted-foreground)]">
              {t("revisions.uploadHint", { extensions: allowedExtensions.join(", ") })}
            </span>
            <Button
              size="sm"
              variant="outline"
              disabled={upload.isUploading}
              onClick={() => {
                const input = document.createElement("input");
                input.type = "file";
                input.accept = allowedExtensions.join(",");
                input.onchange = () => {
                  const selected = input.files?.[0];
                  if (selected) {
                    void upload.upload(selected, { fileAssetId: file.id, note: note.trim() || undefined })
                      .then(refreshAfterUpload)
                      .catch(() => undefined);
                  }
                };
                input.click();
              }}
            >
              {upload.isUploading ? <Loader2 className="size-3.5 animate-spin" /> : <Upload className="size-3.5" />}
              {upload.isUploading ? t("revisions.uploading") : t("revisions.uploadNew")}
            </Button>
          </div>
          {upload.progress?.status === "error" ? (
            <p className="text-xs text-[var(--color-destructive)]">{upload.progress.error}</p>
          ) : null}
        </div>
      ) : null}

      {revisionsQuery.isLoading ? (
        <div className="flex items-center justify-center py-8 text-[var(--color-muted-foreground)]">
          <Loader2 className="size-5 animate-spin" />
        </div>
      ) : revisionsQuery.isError ? (
        <ErrorBand message={t("revisions.loadFailed")} />
      ) : data && data.items.length > 0 ? (
        <div className="space-y-2">
          {data.items.map((revision) => (
            <RevisionRow
              key={revision.id}
              revision={revision}
              canModify={canModify}
              confirming={confirmingRevisionId === revision.id}
              restoreNote={restoreNote}
              restorePending={restoreMutation.isPending}
              onRestoreNoteChange={setRestoreNote}
              onAskRestore={() => {
                setRestoreNote("");
                setConfirmingRevisionId(revision.id);
              }}
              onCancelRestore={() => setConfirmingRevisionId(null)}
              onConfirmRestore={() => {
                if (!confirmingRevisionId) return;
                restoreMutation.mutate({
                  revisionId: confirmingRevisionId,
                  note: restoreNote.trim() || undefined,
                  idempotencyKey: crypto.randomUUID(),
                });
              }}
            />
          ))}
        </div>
      ) : (
        <p className="py-6 text-center text-sm text-[var(--color-muted-foreground)]">{t("revisions.empty")}</p>
      )}

      {data && data.totalPages > 1 ? (
        <div className="flex items-center justify-between border-t border-[var(--color-border)] pt-3">
          <Button size="sm" variant="outline" disabled={page <= 1} onClick={() => setPage((value) => value - 1)}>
            {t("revisions.previous")}
          </Button>
          <span className="text-xs text-[var(--color-muted-foreground)]">
            {t("revisions.page", { page: data.pageNumber, total: data.totalPages })}
          </span>
          <Button
            size="sm"
            variant="outline"
            disabled={page >= data.totalPages}
            onClick={() => setPage((value) => value + 1)}
          >
            {t("revisions.next")}
          </Button>
        </div>
      ) : null}
    </section>
  );
}

function RevisionRow({
  revision,
  canModify,
  confirming,
  restoreNote,
  restorePending,
  onRestoreNoteChange,
  onAskRestore,
  onCancelRestore,
  onConfirmRestore,
}: {
  revision: FileRevisionDto;
  canModify: boolean;
  confirming: boolean;
  restoreNote: string;
  restorePending: boolean;
  onRestoreNoteChange: (value: string) => void;
  onAskRestore: () => void;
  onCancelRestore: () => void;
  onConfirmRestore: () => void;
}) {
  const { t } = useTranslation("files");
  const user = useUserDisplay(revision.createdByUserId);
  const [downloading, setDownloading] = useState(false);

  const download = async () => {
    setDownloading(true);
    const popup = window.open("", "_blank");
    if (popup) popup.opener = null;
    try {
      const response = await getFileRevisionDownloadUrl(revision.fileAssetId, revision.id);
      if (popup) {
        popup.location.href = response.url;
      } else {
        window.location.assign(response.url);
      }
    } catch (error) {
      popup?.close();
      toast.error(t("revisions.toastDownloadFailed"), {
        description: error instanceof ApiRequestError
          ? error.problem?.detail ?? error.message
          : error instanceof Error
            ? error.message
            : t("revisions.toastDownloadFailed"),
      });
    } finally {
      setDownloading(false);
    }
  };

  return (
    <article className="rounded-lg border border-[var(--color-border)] bg-[var(--color-card)] p-3">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div className="min-w-0">
          <div className="flex flex-wrap items-center gap-2">
            <span className="font-mono text-xs font-semibold text-[var(--color-foreground)]">
              {t("revisions.version", { version: revision.versionNumber })}
            </span>
            {revision.isCurrent ? (
              <span className="rounded-full bg-[var(--color-primary)] px-2 py-0.5 text-[10px] font-semibold text-white">
                {t("revisions.current")}
              </span>
            ) : null}
            <span className="text-[11px] text-[var(--color-muted-foreground)]">
              {sourceLabel(revision.source, t)}
            </span>
          </div>
          <p className="mt-1 truncate text-sm font-medium text-[var(--color-foreground)]">{revision.originalFileName}</p>
          <p className="mt-1 text-[11px] text-[var(--color-muted-foreground)]">
            {formatDateTimeMono(revision.createdAtUtc)} · {formatBytes(revision.sizeBytes)} · {user.loading ? t("preview.meta.uploaderLoading") : user.name}
          </p>
          {revision.note ? <p className="mt-1 text-xs text-[var(--color-muted-foreground)]">{revision.note}</p> : null}
        </div>
        <div className="flex items-center gap-2">
          <Button size="sm" variant="outline" onClick={download} disabled={downloading}>
            {downloading ? <Loader2 className="size-3.5 animate-spin" /> : <Download className="size-3.5" />}
            {t("revisions.download")}
          </Button>
          {canModify && !revision.isCurrent && revision.status === FileRevisionStatus.Available ? (
            <Button size="sm" variant="outline" onClick={onAskRestore} disabled={restorePending}>
              <RotateCcw className="size-3.5" />
              {t("revisions.restore")}
            </Button>
          ) : null}
        </div>
      </div>

      {confirming ? (
        <div className="mt-3 space-y-2 border-t border-[var(--color-border)] pt-3">
          <Label htmlFor={`restore-note-${revision.id}`} className="text-xs">
            {t("revisions.restoreNoteLabel")}
          </Label>
          <Input
            id={`restore-note-${revision.id}`}
            value={restoreNote}
            onChange={(event) => onRestoreNoteChange(event.target.value)}
            maxLength={500}
            placeholder={t("revisions.restoreNotePlaceholder")}
            disabled={restorePending}
          />
          <div className="flex items-center justify-end gap-2">
            <Button size="sm" variant="outline" onClick={onCancelRestore} disabled={restorePending}>
              {t("preview.cancel")}
            </Button>
            <Button size="sm" onClick={onConfirmRestore} disabled={restorePending}>
              {restorePending ? <Loader2 className="size-3.5 animate-spin" /> : <RotateCcw className="size-3.5" />}
              {t("revisions.confirmRestore")}
            </Button>
          </div>
        </div>
      ) : null}
    </article>
  );
}

function sourceLabel(source: FileRevisionSourceValue, t: TFunction<"files">): string {
  switch (source) {
    case FileRevisionSource.InitialUpload:
      return t("revisions.source.initial");
    case FileRevisionSource.Replacement:
      return t("revisions.source.replacement");
    case FileRevisionSource.Restore:
      return t("revisions.source.restore");
    default:
      return source;
  }
}
