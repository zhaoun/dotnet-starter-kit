import { expect, test, type Page } from "@playwright/test";
import { seedAuthedSession, TEST_USER } from "../helpers/auth-seed";
import { ADMIN_PERMS, installAdminShellMocks, paged } from "../helpers/shell-mocks";
import { mockJsonResponse, mockProblemDetails } from "../helpers/api-mocks";

const TOOLS_URL = "**/api/v1/ai/operator/sandbox/tools*";
const TOOL = {
  toolId: "sdt-office",
  toolName: "office-runtime",
  toolType: "custom",
  status: "ACTIVE",
  statusReason: null,
  description: "Office document runtime",
  defaultTimeoutSeconds: 300,
  networkMode: "PUBLIC",
  image: "ccr.ccs.tencentyun.com/example/office:v1",
  imageRegistryType: "personal",
  command: "/bin/bash",
  args: ["-c", "sleep infinity"],
  environment: { PYTHONUNBUFFERED: "1" },
  cpu: "2",
  memory: "2000Mi",
  storage: "5Gi",
  persistent: false,
  roleArn: "qcs::cam::uin/100007501628:roleName/AGSImagePullRole",
  ports: [{ name: "envd", port: 49983, protocol: "TCP" }],
  probe: {
    path: "/health",
    port: 49983,
    scheme: "HTTP",
    readyTimeoutMs: 30000,
    probeTimeoutMs: 3000,
    probePeriodMs: 1000,
    successThreshold: 1,
    failureThreshold: 5,
  },
  tags: { owner: "fsh" },
  createdAtUtc: "2026-11-20T10:00:00Z",
  updatedAtUtc: "2026-11-20T10:00:00Z",
  isConfigured: true,
};

async function bootstrap(page: Page, permissions: readonly string[] = ADMIN_PERMS) {
  await seedAuthedSession(page, { ...TEST_USER, permissions: [...permissions] });
  await installAdminShellMocks(page, permissions);
}

test.describe("AI sandbox tools", () => {
  test("lists tools and shows the configured runtime", async ({ page }) => {
    await bootstrap(page);
    await mockJsonResponse(page, TOOLS_URL, paged([TOOL]));

    await page.goto("/ai/sandbox-tools");

    const main = page.getByRole("main");
    await expect(main.getByRole("heading", { name: "Sandbox Tools", exact: true })).toBeVisible();
    await expect(main.getByText("office-runtime", { exact: true })).toBeVisible();
    await expect(main.getByText("sdt-office", { exact: true })).toBeVisible();
    await expect(main.getByText("ACTIVE", { exact: true })).toBeVisible();
    await expect(main.getByText("Configured", { exact: true })).toBeVisible();
    await expect(main.getByText("300s", { exact: true })).toBeVisible();
  });

  test("creates a custom tool with image and environment", async ({ page }) => {
    await bootstrap(page);
    await mockJsonResponse(page, TOOLS_URL, paged([]));
    let created: Record<string, unknown> | null = null;
    await page.route("**/api/v1/ai/operator/sandbox/tools", async (route) => {
      if (route.request().method() !== "POST") {
        await route.fallback();
        return;
      }
      created = route.request().postDataJSON() as Record<string, unknown>;
      await route.fulfill({ status: 201, json: TOOL });
    });

    await page.goto("/ai/sandbox-tools");
    await page.getByRole("button", { name: "Create tool" }).click();
    await page.getByRole("textbox", { name: "Name", exact: true }).fill("office-runtime");
    await page.getByRole("button", { name: "code-interpreter", exact: true }).click();
    await page.getByRole("menuitem", { name: "custom", exact: true }).click();
    await page.getByRole("textbox", { name: "Container image", exact: true }).fill("ccr.ccs.tencentyun.com/example/office:v1");
    await page.getByRole("textbox", { name: "RoleArn", exact: true }).fill("qcs::cam::uin/100007501628:roleName/AGSImagePullRole");
    await page.getByRole("textbox", { name: "Startup command", exact: true }).fill("/bin/bash");
    await page.getByRole("textbox", { name: "Startup arguments", exact: true }).fill("-c\nsleep infinity");
    await page.getByRole("textbox", { name: "Environment variables (JSON)", exact: true }).fill('{"PYTHONUNBUFFERED":"1"}');
    await page.getByRole("button", { name: "Save", exact: true }).click();

    await expect(page.getByText("Sandbox tool created.", { exact: true })).toBeVisible();
    expect(created).toMatchObject({
      toolName: "office-runtime",
      toolType: "custom",
      image: "ccr.ccs.tencentyun.com/example/office:v1",
      roleArn: "qcs::cam::uin/100007501628:roleName/AGSImagePullRole",
      command: "/bin/bash",
      args: ["-c", "sleep infinity"],
      environment: { PYTHONUNBUFFERED: "1" },
      ports: [{ name: "envd", port: 49983, protocol: "TCP" }],
      probe: {
        path: "/health",
        port: 49983,
        scheme: "HTTP",
        readyTimeoutMs: 30000,
        probeTimeoutMs: 3000,
        probePeriodMs: 1000,
        successThreshold: 1,
        failureThreshold: 5,
      },
    });
  });

  test("updates mutable tool settings without changing name or type", async ({ page }) => {
    await bootstrap(page);
    await mockJsonResponse(page, TOOLS_URL, paged([{ ...TOOL, toolType: "browser", image: null, imageRegistryType: null, command: null, args: [], environment: {}, cpu: null, memory: null, storage: null }]));
    let updated: Record<string, unknown> | null = null;
    await page.route("**/api/v1/ai/operator/sandbox/tools/sdt-office", async (route) => {
      updated = route.request().postDataJSON() as Record<string, unknown>;
      await route.fulfill({ json: { ...TOOL, description: "Updated runtime" } });
    });

    await page.goto("/ai/sandbox-tools");
    await page.getByRole("button", { name: "Edit office-runtime" }).click();
    await expect(page.getByRole("textbox", { name: "Name", exact: true })).toBeDisabled();
    await page.getByRole("textbox", { name: "Description", exact: true }).fill("Updated runtime");
    await page.getByRole("button", { name: "Save", exact: true }).click();

    await expect(page.getByText("Sandbox tool updated.", { exact: true })).toBeVisible();
    expect(updated).toMatchObject({ description: "Updated runtime", networkMode: "PUBLIC" });
    expect(updated).not.toHaveProperty("toolName");
    expect(updated).not.toHaveProperty("toolType");
    expect(updated).not.toHaveProperty("image");
    expect(updated).not.toHaveProperty("environment");
  });

  test("deletes a tool after confirmation", async ({ page }) => {
    await bootstrap(page);
    await mockJsonResponse(page, TOOLS_URL, paged([TOOL]));
    await page.route("**/api/v1/ai/operator/sandbox/tools/sdt-office", async (route) => {
      await route.fulfill({ json: true });
    });

    await page.goto("/ai/sandbox-tools");
    await page.getByRole("button", { name: "Delete office-runtime" }).click();
    await expect(page.getByRole("heading", { name: "Delete sandbox tool" })).toBeVisible();
    await page.getByRole("button", { name: "Delete tool" }).click();

    await expect(page.getByText("Sandbox tool deleted.", { exact: true })).toBeVisible();
  });

  test("surfaces vendor conflicts", async ({ page }) => {
    await bootstrap(page);
    await mockJsonResponse(page, TOOLS_URL, paged([TOOL]));
    await mockProblemDetails(page, "**/api/v1/ai/operator/sandbox/tools/sdt-office", 409, {
      detail: "Sandbox tool is in use. Stop the instances that use it before deleting it.",
    });

    await page.goto("/ai/sandbox-tools");
    await page.getByRole("button", { name: "Delete office-runtime" }).click();
    await page.getByRole("button", { name: "Delete tool" }).click();

    await expect(page.getByText("Sandbox tool is in use. Stop the instances that use it before deleting it.", { exact: true })).toBeVisible();
  });

  test("blocks the route without ManageSandboxTools", async ({ page }) => {
    const permissions = ADMIN_PERMS.filter((permission) => permission !== "Permissions.Ai.ManageSandboxTools");
    await bootstrap(page, permissions);

    await page.goto("/ai/sandbox-tools");

    await expect(page.getByRole("heading", { name: "You don't hold the permissions to view this surface." })).toBeVisible();
    await expect(page.getByRole("link", { name: "Sandbox Tools", exact: true })).toHaveCount(0);
  });
});
