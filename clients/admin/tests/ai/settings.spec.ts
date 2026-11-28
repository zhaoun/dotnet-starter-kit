import { expect, test } from "@playwright/test";
import { seedAuthedSession, TEST_USER } from "../helpers/auth-seed";
import { ADMIN_PERMS, installAdminShellMocks } from "../helpers/shell-mocks";
import { mockJsonResponse } from "../helpers/api-mocks";

type AiOperatorSettingsDto = {
  maxIterations: number;
  configuredDefault: number;
  isDatabaseOverride: boolean;
  minimumIterations: number;
  maximumIterations: number;
  updatedAtUtc: string | null;
};

const SETTINGS: AiOperatorSettingsDto = {
  maxIterations: 8,
  configuredDefault: 8,
  isDatabaseOverride: false,
  minimumIterations: 1,
  maximumIterations: 50,
  updatedAtUtc: null,
};

test.beforeEach(async ({ page }) => {
  await seedAuthedSession(page, { ...TEST_USER, permissions: [...ADMIN_PERMS] });
  await installAdminShellMocks(page);
});

test.describe("AI settings", () => {
  test("renders the effective limit and configuration default", async ({ page }) => {
    await mockJsonResponse(page, "**/api/v1/ai/operator/settings", SETTINGS);

    await page.goto("/ai/settings");

    const main = page.getByRole("main");
    await expect(main.getByRole("heading", { name: "AI Settings", exact: true })).toBeVisible();
    await expect(main.getByLabel("Iteration limit", { exact: true })).toHaveValue("8");
    await expect(main.getByText("Configuration default", { exact: true })).toBeVisible();
    await expect(main.getByRole("button", { name: "Restore configuration default" })).toBeDisabled();
  });

  test("saves a database override and refreshes the effective value", async ({ page }) => {
    let current = SETTINGS;
    await page.route("**/api/v1/ai/operator/settings", async (route) => {
      if (route.request().method() === "PUT") {
        current = { ...current, maxIterations: 20, isDatabaseOverride: true, updatedAtUtc: "2026-11-26T12:00:00Z" };
      }
      await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(current) });
    });

    await page.goto("/ai/settings");
    const input = page.getByLabel("Iteration limit", { exact: true });
    await input.fill("20");
    await page.getByRole("button", { name: "Save changes", exact: true }).click();

    await expect(page.getByText("Database override", { exact: true })).toBeVisible();
    await expect(input).toHaveValue("20");
  });

  test("restores the configured default with a null override", async ({ page }) => {
    let current: AiOperatorSettingsDto = {
      ...SETTINGS,
      maxIterations: 30,
      isDatabaseOverride: true,
      updatedAtUtc: "2026-11-26T11:00:00Z",
    };
    await page.route("**/api/v1/ai/operator/settings", async (route) => {
      if (route.request().method() === "PUT") {
        current = { ...SETTINGS, maxIterations: 8 };
      }
      await route.fulfill({ status: 200, contentType: "application/json", body: JSON.stringify(current) });
    });

    await page.goto("/ai/settings");
    await page.getByRole("button", { name: "Restore configuration default" }).click();

    await expect(page.getByText("Configuration default", { exact: true })).toBeVisible();
    await expect(page.getByLabel("Iteration limit", { exact: true })).toHaveValue("8");
  });

  test("rejects a value above the server limit", async ({ page }) => {
    await mockJsonResponse(page, "**/api/v1/ai/operator/settings", SETTINGS);

    await page.goto("/ai/settings");
    await page.getByLabel("Iteration limit", { exact: true }).fill("51");
    await page.getByRole("button", { name: "Save changes", exact: true }).click();

    await expect(page.getByRole("alert")).toContainText("between");
  });

  test("requires the operator settings permission", async ({ page }) => {
    const permissions = ADMIN_PERMS.filter((permission) => permission !== "Permissions.Ai.ManageSettings");
    await seedAuthedSession(page, { ...TEST_USER, permissions });
    await installAdminShellMocks(page, permissions);

    await page.goto("/ai/settings");

    await expect(page.getByText("Permissions.Ai.ManageSettings", { exact: true })).toBeVisible();
    await expect(page.getByRole("heading", { name: "AI Settings", exact: true })).toHaveCount(0);
  });
});
