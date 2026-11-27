using Koan.AI.Connector.ComfyUi.Infrastructure;
using Koan.Core.Services;

namespace Koan.AI.Connector.ComfyUi;

[KoanService(ServiceKind.Ai, shortCode: "comfyui", name: "ComfyUI",
    DeploymentKind = DeploymentKind.External,
    DefaultPorts = [Constants.Discovery.DefaultPort],
    Capabilities = ["protocol=http", "imagine=true", "edit=true"],
    HealthEndpoint = Constants.Discovery.SystemStatsPath,
    Scheme = "http",
    Host = Constants.Discovery.WellKnownServiceName,
    EndpointPort = Constants.Discovery.DefaultPort,
    UriPattern = "http://{host}:{port}",
    LocalScheme = "http",
    LocalHost = Constants.Discovery.Localhost,
    LocalPort = Constants.Discovery.DefaultPort,
    LocalPattern = "http://{host}:{port}")]
internal sealed class ComfyUiServiceDescriptor;
