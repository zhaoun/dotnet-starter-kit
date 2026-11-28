using FSH.Framework.Shared.Constants;

namespace FSH.Modules.Ai.Contracts.Authorization;

/// <summary>
/// Permissions for the AI module. One resource with fine-grained actions, mirroring the shape used by
/// Tickets/Chat. <see cref="Ai.View"/> is basic so every authenticated tenant user can open the assistant;
/// the rest are granted explicitly.
/// </summary>
public static class AiPermissions
{
    public static class Ai
    {
        public const string Resource = "Ai";
        public const string View    = $"Permissions.{Resource}.View";
        public const string Create  = $"Permissions.{Resource}.Create";
        public const string Update  = $"Permissions.{Resource}.Update";
        public const string Delete  = $"Permissions.{Resource}.Delete";
        public const string Send    = $"Permissions.{Resource}.Send";
        public const string Approve = $"Permissions.{Resource}.Approve";
        public const string Usage   = $"Permissions.{Resource}.Usage";
        public const string Monitor = $"Permissions.{Resource}.Monitor";
        public const string MonitorPlatform = $"Permissions.{Resource}.MonitorPlatform";
        public const string MonitorSandboxes = $"Permissions.{Resource}.MonitorSandboxes";
        public const string ManageSandboxTools = $"Permissions.{Resource}.ManageSandboxTools";
        public const string ManageSettings = $"Permissions.{Resource}.ManageSettings";
        public const string ManageExtensions = $"Permissions.{Resource}.ManageExtensions";
        public const string ManageTenant = $"Permissions.{Resource}.ManageTenant";
        public const string ManageUsers  = $"Permissions.{Resource}.ManageUsers";
    }

    public static IReadOnlyList<FshPermission> All { get; } =
    [
        new("View AI conversations",    ActionConstants.View,   Ai.Resource, IsBasic: true),
        new("Create AI conversations",  ActionConstants.Create, Ai.Resource),
        new("Update AI conversations",  ActionConstants.Update, Ai.Resource),
        new("Delete AI conversations",  ActionConstants.Delete, Ai.Resource),
        new("Send AI messages",         "Send",                 Ai.Resource),
        new("Resolve AI approvals",     "Approve",              Ai.Resource),
        new("View AI usage",            "Usage",                Ai.Resource),
        new("Monitor AI providers",     "Monitor",              Ai.Resource),
        new("Monitor AI providers and usage across tenants", "MonitorPlatform", Ai.Resource, IsRoot: true),
        new("Monitor sandboxes across tenants", "MonitorSandboxes", Ai.Resource, IsRoot: true),
        new("Manage Tencent AGSX sandbox tools", "ManageSandboxTools", Ai.Resource, IsRoot: true),
        new("Manage AI operator settings", "ManageSettings", Ai.Resource, IsRoot: true),
        new("Manage AI extensions", "ManageExtensions", Ai.Resource, IsRoot: true),
        new("Manage tenant AI models",  "ManageTenant",         Ai.Resource, IsRoot: true),
        new("Manage user AI models",    "ManageUsers",          Ai.Resource),
    ];
}
