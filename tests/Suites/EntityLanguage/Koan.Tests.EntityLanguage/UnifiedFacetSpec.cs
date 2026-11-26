using System.Reflection;
using Koan.Core;
using Koan.Data.Core;
using Koan.Data.Core.Model;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Koan.Tests.EntityLanguage;

/// <summary>
/// Proves that an application file importing ONLY <c>Koan.Core</c> and <c>Koan.Data.Core.Model</c>
/// can declare <c>IConfiguredEntity</c> models and access every entity-facing facet without hunting
/// per-package <c>using</c> namespaces.
/// </summary>
public sealed class UnifiedFacetSpec
{
    public sealed record UnifiedOrderPlaced(string Id);

    public sealed class UnifiedOrder : Entity, IConfiguredEntity
    {
        public string Code { get; set; } = "";

        public static void Configure()
        {
            UnifiedOrder.Lifecycle.Emits(o => new UnifiedOrderPlaced(o.Id));
            UnifiedOrder.EventGateway.On<UnifiedOrderPlaced>((_, _, _) => Task.CompletedTask);
        }

        public static async Task Exercise(UnifiedOrder order, CancellationToken ct)
        {
            using (UnifiedOrder.WithDeleted()) { }
            _ = order.HardDelete(ct);
            _ = order.Restore(ct);
            _ = UnifiedOrder.Cache;
            _ = order.Cache;
            _ = order.Events.Raise<UnifiedOrderPlaced>(ct);
            _ = order.Transport.Send(ct);
            _ = UnifiedOrder.Ai;
            _ = order.Similar(ct: ct);
            _ = Entity.Role;
            await Task.CompletedTask;
        }
    }

    [Fact]
    public void Entity_facets_across_all_modules_compile_with_only_Koan_Core_and_Koan_Data_Core_Model()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.IO;
            using System.Threading;
            using System.Threading.Tasks;
            using Koan.Core;
            using Koan.Data.Core;
            using Koan.Data.Core.Model;

            namespace UnifiedConsumer;

            public sealed record OrderCreated(string Code);

            public sealed class Order : Entity, IConfiguredEntity
            {
                public string Code { get; set; } = "";

                public static void Configure()
                {
                    Order.Lifecycle.Emits(o => new OrderCreated(o.Code));
                    Order.EventGateway.On<OrderCreated>((_, _, _) => Task.CompletedTask);
                }

                public static async Task VerifyFacets(Order order, IEnumerable<Order> batch, CancellationToken ct)
                {
                    using (Order.WithDeleted()) { }
                    _ = order.HardDelete(ct);
                    _ = order.Restore(ct);
                    _ = Order.Cache;
                    _ = order.Cache;
                    _ = batch.Cache;
                    _ = order.Events.Raise(new OrderCreated(order.Code), ct);
                    _ = order.Transport.Send(ct);
                    _ = Order.Ai;
                    _ = order.Similar(ct: ct);
                    _ = Entity.Role;
                    await Task.CompletedTask;
                }
            }

            public sealed class SyncJob : Entity, Koan.Jobs.IKoanJob<SyncJob>, IConfiguredEntity
            {
                public static void Configure()
                {
                    SyncJob.Jobs.Schedule("run", TimeSpan.FromMinutes(1));
                }

                public static Task Execute(SyncJob job, Koan.Jobs.JobContext ctx, CancellationToken ct) => Task.CompletedTask;

                public static void VerifyJobFacets(SyncJob job, IEnumerable<SyncJob> batch)
                {
                    _ = job.Job;
                    _ = SyncJob.Jobs;
                    _ = batch.Submit();
                }
            }

            public sealed class CustomerCanon : Koan.Canon.CanonEntity, IConfiguredEntity
            {
                public static void Configure()
                {
                    CustomerCanon.Canon.OnIntake(c => c);
                }

                public static void VerifyCanonFacets(CustomerCanon c)
                {
                    _ = CustomerCanon.Canon;
                    _ = c.Canonize();
                }
            }

            public sealed class BlobItem : Koan.Storage.Model.StorageEntity
            {
                public static void VerifyStorageFacets()
                {
                    _ = BlobItem.CreateTextFile("hello.txt", "world");
                    _ = BlobItem.Ref("hello.txt");
                }
            }

            public sealed class PhotoItem : Koan.Media.MediaEntity
            {
                public static void VerifyMediaFacets(PhotoItem item, byte[] bytes)
                {
                    _ = PhotoItem.Store(bytes, "photo.bin");
                    _ = PhotoItem.Url("k1");
                    _ = item.Url();
                }
            }
            """;

        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var tree = CSharpSyntaxTree.ParseText(source, parseOptions, "UnifiedConsumer.cs");

        var assemblyPaths = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))!
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(static path => !Path.GetFileNameWithoutExtension(path).StartsWith("Koan.", StringComparison.Ordinal))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        AddAssemblyGraph(typeof(IConfiguredEntity), assemblyPaths);
        AddAssemblyGraph(typeof(Entity), assemblyPaths);
        AddAssemblyGraph(typeof(SoftDeleteExtensions), assemblyPaths);
        AddAssemblyGraph(typeof(JobAccessorExtensions), assemblyPaths);
        AddAssemblyGraph(typeof(CanonEntityExtensions), assemblyPaths);
        AddAssemblyGraph(typeof(EntityCacheFacetExtensions), assemblyPaths);
        AddAssemblyGraph(typeof(EntityCacheEntryFacetExtensions), assemblyPaths);
        AddAssemblyGraph(typeof(EntityEventGatewayExtensions), assemblyPaths);
        AddAssemblyGraph(typeof(EntityAiGatewayExtensions), assemblyPaths);
        AddAssemblyGraph(typeof(StorageEntityExtensions), assemblyPaths);
        AddAssemblyGraph(typeof(MediaEntityModelExtensions), assemblyPaths);
        AddAssemblyGraph(typeof(EntityRoleExtensions), assemblyPaths);

        var compilation = CSharpCompilation.Create(
            "Koan.EntityLanguage.UnifiedConsumer",
            [tree],
            assemblyPaths.Select(static path => MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));

        var errors = compilation.GetDiagnostics()
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();

        errors.Should().BeEmpty(string.Join(Environment.NewLine, errors.Select(static e => e.ToString())));
    }

    private static void AddAssemblyGraph(Type type, ISet<string> paths)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<Assembly>();
        queue.Enqueue(type.Assembly);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var fullName = current.FullName ?? current.GetName().Name ?? "";
            if (!visited.Add(fullName)) continue;

            if (!string.IsNullOrWhiteSpace(current.Location))
            {
                paths.Add(current.Location);
            }

            foreach (var referenced in current.GetReferencedAssemblies())
            {
                if (referenced.Name is null || !referenced.Name.StartsWith("Koan.", StringComparison.Ordinal))
                    continue;
                try
                {
                    queue.Enqueue(Assembly.Load(referenced));
                }
                catch
                {
                    // Skip assemblies not present in the test output graph.
                }
            }
        }
    }
}
