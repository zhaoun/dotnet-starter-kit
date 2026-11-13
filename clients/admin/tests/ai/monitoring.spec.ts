import { expect, test } from "@playwright/test";
import { seedAuthedSession, TEST_USER } from "../helpers/auth-seed";
import { installAdminShellMocks, ADMIN_PERMS } from "../helpers/shell-mocks";
import { mockJsonResponse, mockProblemDetails } from "../helpers/api-mocks";

const BALANCE = {
  providerId: "deepseek",
  isAvailable: true,
  currency: "CNY",
  totalBalance: "110.00",
  grantedBalance: "10.00",
  toppedUpBalance: "100.00",
  retrievedAtUtc: "2026-06-15T12:00:00Z",
};

const USAGE = {
  fromUtc: "2026-05-16T12:00:00Z",
  toUtc: "2026-06-15T12:00:00Z",
  totalInputTokens: 150,
  totalOutputTokens: 15,
  totalCachedReadTokens: 5,
  byModel: [{ model: "deepseek-chat", inputTokens: 150, outputTokens: 15, cachedReadTokens: 5, callCount: 2 }],
  byDay: [
    { date: "2026-06-13T00:00:00Z", inputTokens: 50, outputTokens: 5, cachedReadTokens: 0, callCount: 1 },
    { date: "2026-06-14T00:00:00Z", inputTokens: 100, outputTokens: 10, cachedReadTokens: 5, callCount: 1 },
  ],
};

test.beforeEach(async ({ page }) => {
  await seedAuthedSession(page, { ...TEST_USER, permissions: [...ADMIN_PERMS] });
  await installAdminShellMocks(page);
});

test.describe("AI monitoring", () => {
  test("renders provider balance and platform usage", async ({ page }) => {
    await mockJsonResponse(page, "**/api/v1/ai/providers/deepseek/balance", BALANCE);
    await mockJsonResponse(page, "**/api/v1/ai/usage/platform", USAGE);

    await page.goto("/ai/monitoring");

    const main = page.getByRole("main");
    await expect(main.getByRole("heading", { name: "AI Monitoring", exact: true })).toBeVisible({ timeout: 10_000 });

    // Balance cards: the vendor's decimal strings are shown verbatim with the currency.
    await expect(main.getByText("CNY 110.00", { exact: true })).toBeVisible();
    await expect(main.getByText("CNY 10.00", { exact: true })).toBeVisible();
    await expect(main.getByText("Available", { exact: true })).toBeVisible();

    // Platform usage: the model row and the KPI labels.
    await expect(main.getByText("deepseek-chat", { exact: true })).toBeVisible();
    const kpiLabel = (text: string) => main.locator("div.meta", { hasText: text });
    await expect(kpiLabel("Input tokens")).toBeVisible();
    await expect(kpiLabel("Output tokens")).toBeVisible();
  });

  test("surfaces a localized balance error when the provider is not configured", async ({ page }) => {
    await mockProblemDetails(page, "**/api/v1/ai/providers/deepseek/balance", 400, {
      title: "Bad Request",
      detail: "AI provider 'deepseek' is not configured. Set its endpoint and API key before monitoring it.",
    });
    await mockJsonResponse(page, "**/api/v1/ai/usage/platform", USAGE);

    await page.goto("/ai/monitoring");

    const main = page.getByRole("main");
    await expect(main.getByRole("heading", { name: "AI Monitoring", exact: true })).toBeVisible({ timeout: 10_000 });
    await expect(
      main.getByText("AI provider 'deepseek' is not configured. Set its endpoint and API key before monitoring it."),
    ).toBeVisible({ timeout: 10_000 });
  });
});