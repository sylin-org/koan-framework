using Koan.Core;
using Koan.Core.Hosting.Bootstrap;
using Koan.Core.Modules;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Koan.AI.Connector.Onnx.Initialization;

/// <summary>
/// Registers the in-process ONNX embedding source (Reference = Intent). The AI layer elects it only when a model is
/// configured, so referencing the package is safe even before a model is supplied.
/// </summary>
public sealed class OnnxAiModule : KoanModule
{
    public override void Register(IServiceCollection services)
    {
        services.AddKoanOptions<OnnxOptions>(OnnxOptions.Section);
        services.AddAiProvider(sp => new OnnxEmbeddingAdapter(sp.GetRequiredService<IOptions<OnnxOptions>>().Value));
    }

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
