using FSH.Framework.Core.Exceptions;
using FSH.Modules.Ai;
using FSH.Modules.Ai.Contracts.Dtos;
using FSH.Modules.Ai.Contracts.v1.Ai.SandboxTools;
using FSH.Modules.Ai.Services.Sandboxes;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;
using TencentCloud.Ags.V20250920.Models;
using Xunit;

namespace Ai.Tests.Services.Sandboxes;

public sealed class AiSandboxToolManagerTests
{
    private static AiOptions Settings() => new()
    {
        Sandbox = new AiSandboxOptions
        {
            Backend = AiSandboxOptions.AgsxBackend,
            SecretId = "test-secret-id",
            SecretKey = "test-secret-key",
            Template = "office-runtime",
            AllowPublicNetwork = true,
        },
    };

    [Fact]
    public async Task ListAsync_Should_Filter_And_Paginate_Tools()
    {
        IAgsSandboxToolGateway gateway = Substitute.For<IAgsSandboxToolGateway>();
        gateway.ListAsync(Arg.Any<DescribeSandboxToolListRequest>()).Returns(new DescribeSandboxToolListResponse
        {
            TotalCount = 2,
            SandboxToolSet =
            [
                Tool("sdt-office", "office-runtime", "custom"),
                Tool("sdt-browser", "browser-runtime", "browser"),
            ],
        });
        AiSandboxToolManager manager = new(gateway, Options.Create(Settings()));

        var result = await manager.ListAsync(new ListAiSandboxToolsQuery
        {
            Search = "office",
            PageNumber = 1,
            PageSize = 10,
        });

        result.TotalCount.ShouldBe(1);
        result.Items.Single().ToolId.ShouldBe("sdt-office");
        result.Items.Single().IsConfigured.ShouldBeTrue();
        result.Items.Single().RoleArn.ShouldBe("qcs::cam::uin/100007501628:roleName/AGSImagePullRole");
        result.Items.Single().Probe!.Path.ShouldBe("/health");
        result.Items.Single().Tags["owner"].ShouldBe("fsh");
    }

    [Fact]
    public async Task CreateAsync_Should_Map_Custom_Image_And_Environment()
    {
        IAgsSandboxToolGateway gateway = Substitute.For<IAgsSandboxToolGateway>();
        gateway.CreateAsync(Arg.Any<CreateSandboxToolRequest>()).Returns(new CreateSandboxToolResponse
        {
            ToolId = "sdt-office",
        });
        gateway.ListAsync(Arg.Any<DescribeSandboxToolListRequest>()).Returns(new DescribeSandboxToolListResponse
        {
            SandboxToolSet = [Tool("sdt-office", "office-runtime", "custom")],
        });
        AiSandboxToolManager manager = new(gateway, Options.Create(Settings()));

        AiSandboxToolDto result = await manager.CreateAsync(new CreateAiSandboxToolCommand(
            "office-runtime",
            "custom",
            "Office runtime",
            300,
            "PUBLIC",
            "ccr.ccs.tencentyun.com/example/office:v1",
            "personal",
            "/bin/bash",
            ["-c", "sleep infinity"],
            new Dictionary<string, string> { ["PYTHONUNBUFFERED"] = "1" },
            "2",
            "2000Mi",
            "5Gi",
            false,
            "qcs::cam::uin/100007501628:roleName/AGSImagePullRole",
            [new AiSandboxPortDto("envd", 49983, "TCP")],
            new AiSandboxProbeDto("/health", 49983, "HTTP", 30000, 3000, 1000, 1, 5),
            new Dictionary<string, string> { ["owner"] = "fsh" }));

        result.ToolId.ShouldBe("sdt-office");
        await gateway.Received(1).CreateAsync(Arg.Is<CreateSandboxToolRequest>(request =>
            request.ToolName == "office-runtime"
            && request.ToolType == "custom"
            && request.CustomConfiguration!.Image!.EndsWith("office:v1", StringComparison.Ordinal)
            && request.CustomConfiguration.Env!.Single().Name == "PYTHONUNBUFFERED"
            && request.CustomConfiguration.Ports!.Single().Port == 49983
            && request.CustomConfiguration.Probe!.HttpGet!.Path == "/health"
            && request.RoleArn == "qcs::cam::uin/100007501628:roleName/AGSImagePullRole"
            && request.Tags!.Single().Key == "owner"
            && request.DefaultTimeout == "300s"));
    }

    [Fact]
    public async Task CreateAsync_Should_Reject_Public_Network_By_Default()
    {
        IAgsSandboxToolGateway gateway = Substitute.For<IAgsSandboxToolGateway>();
        AiOptions settings = Settings();
        settings.Sandbox.AllowPublicNetwork = false;
        AiSandboxToolManager manager = new(gateway, Options.Create(settings));

        CustomException ex = await Should.ThrowAsync<CustomException>(() => manager.CreateAsync(
            new CreateAiSandboxToolCommand(
                "office-runtime",
                "custom",
                null,
                300,
                "PUBLIC",
                "ccr.ccs.tencentyun.com/example/office:v1",
                "personal",
                null,
                null,
                null,
                null,
                null,
                null,
                false,
                null,
                null,
                null,
                null),
            CancellationToken.None).AsTask());

        ex.MessageKey.ShouldBe("Ai.SandboxPublicNetworkDisabled");
        await gateway.DidNotReceive().CreateAsync(Arg.Any<CreateSandboxToolRequest>());
    }

    [Fact]
    public async Task CreateAsync_Should_Reject_Custom_Tool_Without_Image()
    {
        IAgsSandboxToolGateway gateway = Substitute.For<IAgsSandboxToolGateway>();
        AiSandboxToolManager manager = new(gateway, Options.Create(Settings()));

        await Should.ThrowAsync<CustomException>(async () => await manager.CreateAsync(
            new CreateAiSandboxToolCommand(
                "office-runtime",
                "custom",
                null,
                300,
                "PUBLIC",
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                false,
                null,
                null,
                null,
                null)));

        await gateway.DidNotReceive().CreateAsync(Arg.Any<CreateSandboxToolRequest>());
    }

    [Fact]
    public async Task UpdateAsync_Should_Send_Only_Mutable_Fields()
    {
        IAgsSandboxToolGateway gateway = Substitute.For<IAgsSandboxToolGateway>();
        gateway.UpdateAsync(Arg.Any<UpdateSandboxToolRequest>()).Returns(new UpdateSandboxToolResponse());
        gateway.ListAsync(Arg.Any<DescribeSandboxToolListRequest>()).Returns(new DescribeSandboxToolListResponse
        {
            SandboxToolSet = [Tool("sdt-office", "office-runtime", "custom")],
        });
        AiSandboxToolManager manager = new(gateway, Options.Create(Settings()));

        await manager.UpdateAsync(new UpdateAiSandboxToolCommand(
            "Updated description",
            "SANDBOX",
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null) { ToolId = "sdt-office" });

        await gateway.Received(1).UpdateAsync(Arg.Is<UpdateSandboxToolRequest>(request =>
            request.ToolId == "sdt-office"
            && request.Description == "Updated description"
            && request.NetworkConfiguration!.NetworkMode == "SANDBOX"));
    }

    [Fact]
    public async Task DeleteAsync_Should_Forward_Tool_Id()
    {
        IAgsSandboxToolGateway gateway = Substitute.For<IAgsSandboxToolGateway>();
        gateway.DeleteAsync(Arg.Any<DeleteSandboxToolRequest>()).Returns(new DeleteSandboxToolResponse());
        AiSandboxToolManager manager = new(gateway, Options.Create(Settings()));

        (await manager.DeleteAsync("sdt-office")).ShouldBeTrue();

        await gateway.Received(1).DeleteAsync(Arg.Is<DeleteSandboxToolRequest>(request => request.ToolId == "sdt-office"));
    }

    [Fact]
    public async Task ListAsync_Should_Fail_When_Management_Credentials_Are_Missing()
    {
        AiOptions settings = Settings();
        settings.Sandbox.SecretId = null;
        AiSandboxToolManager manager = new(Substitute.For<IAgsSandboxToolGateway>(), Options.Create(settings));

        await Should.ThrowAsync<CustomException>(async () => await manager.ListAsync(new ListAiSandboxToolsQuery()));
    }

    private static SandboxTool Tool(string id, string name, string type) => new()
    {
        ToolId = id,
        ToolName = name,
        ToolType = type,
        Status = "ACTIVE",
        DefaultTimeoutSeconds = 300,
        NetworkConfiguration = new NetworkConfiguration { NetworkMode = "PUBLIC" },
        RoleArn = "qcs::cam::uin/100007501628:roleName/AGSImagePullRole",
        CustomConfiguration = new CustomConfigurationDetail
        {
            Image = "ccr.ccs.tencentyun.com/example/office:v1",
            ImageRegistryType = "personal",
            Command = ["/bin/bash"],
            Args = ["-c", "sleep infinity"],
            Env = [new EnvVar { Name = "PYTHONUNBUFFERED", Value = "1" }],
            Ports = [new PortConfiguration { Name = "envd", Port = 49983, Protocol = "TCP" }],
            Probe = new ProbeConfiguration
            {
                HttpGet = new HttpGetAction { Path = "/health", Port = 49983, Scheme = "HTTP" },
                ReadyTimeoutMs = 30000,
                ProbeTimeoutMs = 3000,
                ProbePeriodMs = 1000,
                SuccessThreshold = 1,
                FailureThreshold = 5,
            },
            Resources = new ResourceConfiguration { CPU = "2", Memory = "2000Mi", Storage = "5Gi" },
        },
        Tags = [new Tag { Key = "owner", Value = "fsh" }],
    };
}
