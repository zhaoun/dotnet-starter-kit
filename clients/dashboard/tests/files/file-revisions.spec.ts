import { expect, test } from "@playwright/test";
import { mockJsonResponse } from "../helpers/api-mocks";
import { seedAuthedSession, TEST_USER } from "../helpers/auth-seed";
import { installShellMocks } from "../helpers/shell-mocks";

const FILE_ID = "00000000-0000-0000-0000-0000000f3333";
const REVISION_1 = "00000000-0000-0000-0000-0000000fa001";
const REVISION_3 = "00000000-0000-0000-0000-0000000fa003";

const FILE = {
  id: FILE_ID,
  ownerType: "MyFiles",
  ownerId: null,
  originalFileName: "quarterly-report.pdf",
  contentType: "application/pdf",
  sizeBytes: 300_000,
  visibility: "Private",
  status: "Available",
  scanStatus: 1,
  createdAtUtc: "2026-05-10T10:00:00Z",
  publicUrl: null,
  createdByUserId: TEST_USER.sub,
  currentRevisionId: REVISION_3,
  currentVersionNumber: 3,
};

const REVISIONS = [
  {
    id: REVISION_3,
    fileAssetId: FILE_ID,
    versionNumber: 3,
    originalFileName: FILE.originalFileName,
    contentType: FILE.contentType,
    sizeBytes: 300_000,
    status: "Available",
    scanStatus: 1,
    source: "Replacement",
    restoredFromRevisionId: null,
    note: "Updated forecast",
    createdByUserId: TEST_USER.sub,
    createdAtUtc: "2026-05-12T10:00:00Z",
    isCurrent: true,
  },
  {
    id: REVISION_1,
    fileAssetId: FILE_ID,
    versionNumber: 1,
    originalFileName: FILE.originalFileName,
    contentType: FILE.contentType,
    sizeBytes: 248_000,
    status: "Available",
    scanStatus: 1,
    source: "InitialUpload",
    restoredFromRevisionId: null,
    note: null,
    createdByUserId: TEST_USER.sub,
    createdAtUtc: "2026-05-10T10:00:00Z",
    isCurrent: false,
  },
];

type Revision = Omit<(typeof REVISIONS)[number], "restoredFromRevisionId"> & {
  restoredFromRevisionId: string | null;
};

function revisionsResponse(items: Revision[] = REVISIONS) {
  return { items, pageNumber: 1, pageSize: 20, totalCount: items.length, totalPages: 1 };
}

test.beforeEach(async ({ page }) => {
  await seedAuthedSession(page, TEST_USER);
  await installShellMocks(page);
  await mockJsonResponse(page, `**/api/v1/files/${FILE_ID}/url**`, {
    url: "about:blank",
    expiresAt: "2026-05-12T11:00:00Z",
  });
  await mockJsonResponse(page, "**/api/v1/identity/users/**", {
    id: TEST_USER.sub,
    userName: "owner",
    firstName: "File",
    lastName: "Owner",
  });
});

test.describe("files — version history", () => {
  test("keeps one file row and shows complete version metadata", async ({ page }) => {
    await mockJsonResponse(page, "**/api/v1/files/mine**", [FILE]);
    await mockJsonResponse(page, `**/api/v1/files/${FILE_ID}`, FILE);
    await mockJsonResponse(page, `**/api/v1/files/${FILE_ID}/revisions?**`, revisionsResponse());

    await page.goto("/files");
    await expect(page.getByText(FILE.originalFileName).last()).toBeVisible();
    await expect(page.getByText("v3").last()).toBeVisible();
    await page.getByText(FILE.originalFileName).last().click();

    const dialog = page.getByRole("dialog");
    await expect(dialog.getByRole("heading", { name: "Version history" })).toBeVisible();
    await expect(dialog.getByText("Version 3")).toBeVisible();
    await expect(dialog.getByText("Version 1")).toBeVisible();
    await expect(dialog.getByText("Updated forecast")).toBeVisible();
    await expect(dialog.getByText("Content replacement")).toBeVisible();
    await expect(dialog.getByText("Initial upload")).toBeVisible();
  });

  test("downloads the selected historical revision", async ({ page }) => {
    await mockJsonResponse(page, "**/api/v1/files/mine**", [FILE]);
    await mockJsonResponse(page, `**/api/v1/files/${FILE_ID}`, FILE);
    await mockJsonResponse(page, `**/api/v1/files/${FILE_ID}/revisions?**`, revisionsResponse());
    await mockJsonResponse(page, `**/api/v1/files/${FILE_ID}/revisions/${REVISION_1}/url**`, {
      url: "about:blank",
      expiresAt: "2026-05-12T11:00:00Z",
    });

    await page.goto("/files");
    await page.getByText(FILE.originalFileName).last().click();
    const row = page.getByRole("dialog").locator("article").filter({ hasText: "Version 1" });
    const popupPromise = page.waitForEvent("popup");
    await row.getByRole("button", { name: "Download" }).click();
    await popupPromise;
  });

  test("restores a historical version as a new current version", async ({ page }) => {
    let currentFile = FILE;
    let revisions: Revision[] = REVISIONS;
    await mockJsonResponse(page, "**/api/v1/files/mine**", [FILE]);
    await page.route((url) => new URL(url).pathname === `/api/v1/files/${FILE_ID}`, async (route) => {
      await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(currentFile) });
    });
    await page.route((url) => new URL(url).pathname === `/api/v1/files/${FILE_ID}/revisions`, async (route) => {
      await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(revisionsResponse(revisions)) });
    });

    await page.route((url) => new URL(url).pathname === `/api/v1/files/${FILE_ID}/revisions/${REVISION_1}/restore`, async (route) => {
      const body = route.request().postDataJSON() as { note?: string };
      expect(body.note).toBe("Revert forecast");
      expect(route.request().headers()["idempotency-key"]).toBeTruthy();
      currentFile = { ...FILE, currentVersionNumber: 4, currentRevisionId: "revision-4", sizeBytes: 248_000 };
      revisions = [
        {
          ...REVISIONS[0],
          id: "revision-4",
          versionNumber: 4,
          source: "Restore",
          restoredFromRevisionId: REVISION_1,
          note: "Revert forecast",
          sizeBytes: 248_000,
          isCurrent: true,
        },
        ...REVISIONS.map((revision) => ({ ...revision, isCurrent: false })),
      ];
      await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(currentFile) });
    });

    await page.goto("/files");
    await page.getByText(FILE.originalFileName).last().click();
    const row = page.getByRole("dialog").locator("article").filter({ hasText: "Version 1" });
    await row.getByRole("button", { name: "Restore", exact: true }).click();
    await row.getByLabel("Restore note (optional)").fill("Revert forecast");
    await row.getByRole("button", { name: "Restore as new version" }).click();

    await expect(page.getByRole("dialog").getByText("Current v4")).toBeVisible();
    await expect(page.getByRole("dialog").getByText("Version 4")).toBeVisible();
    await expect(page.getByRole("dialog").getByText("Restored version")).toBeVisible();
  });

  test("hides mutation controls from a reader who is not the uploader", async ({ page }) => {
    const shared = { ...FILE, createdByUserId: "u-other-1" };
    await mockJsonResponse(page, "**/api/v1/files/mine**", [shared]);
    await mockJsonResponse(page, `**/api/v1/files/${FILE_ID}`, shared);
    await mockJsonResponse(page, `**/api/v1/files/${FILE_ID}/revisions?**`, revisionsResponse());

    await page.goto("/files");
    await page.getByText(FILE.originalFileName).last().click();
    const dialog = page.getByRole("dialog");
    await expect(dialog.getByRole("button", { name: "Upload new version" })).toHaveCount(0);
    await expect(dialog.getByRole("button", { name: "Restore", exact: true })).toHaveCount(0);
  });

  test("warns that making a multi-version file public exposes all history", async ({ page }) => {
    let currentFile = FILE;
    await mockJsonResponse(page, "**/api/v1/files/mine**", [FILE]);
    await mockJsonResponse(page, `**/api/v1/files/${FILE_ID}`, currentFile);
    await mockJsonResponse(page, `**/api/v1/files/${FILE_ID}/revisions?**`, revisionsResponse());
    let visibilityCalls = 0;
    await page.route(`**/api/v1/files/${FILE_ID}/visibility`, async (route) => {
      visibilityCalls += 1;
      currentFile = { ...FILE, visibility: "Public" };
      await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(currentFile) });
    });

    await page.goto("/files");
    await page.getByText(FILE.originalFileName).last().click();
    await page.getByRole("switch", { name: "Toggle public visibility" }).click();
    await expect(page.getByText("Making this file public also makes every historical version public to the tenant.")).toBeVisible();
    expect(visibilityCalls).toBe(0);
    await page.getByRole("button", { name: "Make all versions public" }).click();
    await expect.poll(() => visibilityCalls).toBe(1);
  });
});
