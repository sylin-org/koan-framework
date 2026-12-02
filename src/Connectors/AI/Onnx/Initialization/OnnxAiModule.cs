using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Koan.AI.Providers;
using Koan.Core.Semantics.Contributions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Koan.AI.Connector.Onnx.Initialization;

/// <summary>
/// Auto-registers the in-process ONNX embedding contributor (Reference = Intent). It only produces an
/// adapter when a model is configured, so referencing the package is safe even before a model is supplied.
/// </summary>
public sealed class OnnxAiModule : KoanModule, IContributeTo<AiProviderContributionTarget>
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<OnnxOptions>(OnnxOptions.Section);
        services.TryAddSingleton(sp => OnnxAdapterContributor.CreateAdapter(sp));
    }

    public void Contribute(AiProviderContributionTarget target) =>
        target.Add<OnnxAdapterContributor>(Infrastructure.Constants.Adapter.Type);

    public override void Report(Koan.Core.Provenance.ProvenanceModuleWriter module, IConfiguration cfg, IHostEnvironment env)
    {
        module.Describe(Version);
        var modelPath = cfg[$"{OnnxOptions.Section}:ModelPath"];
        var evaluatorModelPath = cfg[$"{OnnxOptions.Section}:EvaluatorModelPath"];
        var rerankModelPath = cfg[$"{OnnxOptions.Section}:RerankModelPath"];
        module.AddSetting("Capabilities", "Embedding, Evaluate (System-1 JEV), Rerank");
        module.AddSetting("Model", string.IsNullOrWhiteSpace(modelPath) ? "(not configured)" : modelPath);
        if (!string.IsNullOrWhiteSpace(evaluatorModelPath))
        {
            module.AddSetting("EvaluatorModel", evaluatorModelPath);
        }
        if (!string.IsNullOrWhiteSpace(rerankModelPath))
        {
            module.AddSetting("RerankModel", rerankModelPath);
        }
        module.AddNote(string.IsNullOrWhiteSpace(modelPath)
            ? "Set Koan:Ai:Onnx:ModelPath to activate in-process embeddings, JEV evaluation, and reranking."
            : "In-process ONNX active (Priority=60) — no model server required.");
    }
}
