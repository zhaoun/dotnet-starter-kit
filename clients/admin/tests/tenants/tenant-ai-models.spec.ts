import { expect, test } from "@playwright/test";
import { mockJsonResponse } from "../helpers/api-mocks";
import { seedAuthedSession, TEST_USER } from "../helpers/auth-seed";
import { installAdminShellMocks, ADMIN_PERMS } from "../helpers/shell-mocks";

// The AI models card on the tenant detail page: catalog checkboxes, default-model select,
// save payload, and the ManageTenant permission gate.

const TENANT_ID = "acme";

const TENANT = {
  id: TENANT_ID,
  name: "Acme Corp",
  adminEmail: "admin@acme.com",
  isActive: true,
  validUpto: "2027-01-01T00:00:00Z",
  issuer: "fsh.demo.acme",
};

const PROVISIONING = {
  tenantId: TENANT_ID,
  status: "Completed",
  currentStep: "CacheWarm",
  correlationId: "abc-123",
  createdUtc: "2026-05-10T10:00:00Z",
  startedUtc: "2026-05-10T10:00:00Z",
  completedUtc: "2026-05-10T10:00:08Z",
  error: null,
  steps: [],
};

const THEME_DEFAULT = {
  lightPalette: {},
  darkPalette: {},
  brandAssets: {},
  typography: { fontFamily: "Inter", headingFontFamily: "Inter", fontSizeBase: 14, lineHeightBase: 1.5 },
  layout: { borderRadius: "4px", defaultElevation: 1 },
  isDefault: true,
};

const AI_MODELS = {
  allowedModels: ["model-a", "model-b"],
  defaultModel: null,
  isInherited: true,
  catalog: [
    { id: "model-a", displayName: "Model A", isConfigured: true },
    { id: "model-b", displayName: "Model B", isConfigured: true },
    { id: "model-c", displayName: "Model C", isConfigured: false },
  ],
};

test.beforeEach(async ({ page }) => {
  await seedAuthedSession(page, { ...TEST_USER, permissions: [...ADMIN_PERMS] });
  await installAdminShellMocks(page);
  await mockJsonResponse(page, `**/api/v1/tenants/${TENANT_ID}/status`, TENANT);
  await mockJsonResponse(page, `**/api/v1/tenants/${TENANT_ID}/provisioning`, PROVISIONING);
  await mockJsonResponse(page, "**/api/v1/tenants/theme", THEME_DEFAULT);
  await mockJsonResponse(page, "**/api/v1/identity/impersonation/grants**", []);
  await mockJsonResponse(page, "**/api/v1/ai/tenant-models", AI_MODELS);
});

test.describe("tenant AI models card", () => {
  test("renders the catalog with the inherited badge and configured flags", async ({ page }) => {
    await page.goto(`/tenants/${TENANT_ID}`);

    await expect(
      page.getByRole("heading", { level: 2, name: "AI models", exact: true }),
    ).toBeVisible({ timeout: 10_000 });
    await expect(page.getByText("Model A", { exact: true })).toBeVisible();
    await expect(page.getByText("Model B", { exact: true })).toBeVisible();
    await expect(page.getByText("Model C", { exact: true })).toBeVisible();
    await expect(page.getByText("inherits all", { exact: true })).toBeVisible();
    await expect(page.getByText("not configured", { exact: true })).toBeVisible();
  });

  test("saves the toggled selection and the chosen default", async ({ page }) => {
    let putBody: { allowedModels: string[]; defaultModel: string | null } | null = null;
    // Registered after the beforeEach mock, so this handler wins for the same glob.
    await page.route("**/api/v1/ai/tenant-models", async (route) => {
      if (route.request().method() === "PUT") {
        putBody = route.request().postDataJSON();
        await route.fulfill({
          status: 200,
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({
            ...AI_MODELS,
            allowedModels: putBody!.allowedModels,
            defaultModel: putBody!.defaultModel,
            isInherited: false,
          }),
        });
        return;
      }
      await route.fulfill({
        status: 200,
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(AI_MODELS),
      });
    });

    await page.goto(`/tenants/${TENANT_ID}`);
    await expect(page.getByText("Model A", { exact: true })).toBeVisible({ timeout: 10_000 });

    // Uncheck Model B by clicking its label text (the checkbox itself is sr-only).
    await page.getByText("Model B", { exact: true }).click();
    await expect(page.getByText("unsaved", { exact: true })).toBeVisible();

    // The default select only offers checked models.
    await page.getByRole("button", { name: "No default" }).click();
    await expect(page.getByRole("menuitem", { name: /Model B/ })).toHaveCount(0);
    await page.getByRole("menuitem", { name: /Model A/ }).click();

    await page.getByRole("button", { name: "Save model access" }).click();

    await expect(page.getByText("Model access saved", { exact: true })).toBeVisible();
    expect(putBody).toEqual({ allowedModels: ["model-a"], defaultModel: "model-a" });
  });

  test("warns when the selection is emptied", async ({ page }) => {
    await page.goto(`/tenants/${TENANT_ID}`);
    await expect(page.getByText("Model A", { exact: true })).toBeVisible({ timeout: 10_000 });

    await page.getByText("Model A", { exact: true }).click();
    await page.getByText("Model B", { exact: true }).click();

    await expect(
      page.getByText("No models selected — AI is disabled for this tenant.", { exact: true }),
    ).toBeVisible();
  });

  test("hides the card without ManageTenant", async ({ page }) => {
    const perms = ADMIN_PERMS.filter((p) => p !== "Permissions.Ai.ManageTenant");
    await seedAuthedSession(page, { ...TEST_USER, permissions: perms });
    await installAdminShellMocks(page, perms);

    await page.goto(`/tenants/${TENANT_ID}`);
    await expect(
      page.getByRole("heading", { level: 2, name: "Acme Corp", exact: true }),
    ).toBeVisible({ timeout: 10_000 });

    await expect(
      page.getByRole("heading", { level: 2, name: "AI models", exact: true }),
    ).toHaveCount(0);
  });
});