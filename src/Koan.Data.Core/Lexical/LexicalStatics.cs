using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Core.Model;

namespace Koan.Data.Core.Lexical
{
    /// <summary>
    /// Type-scoped lexical search for one Entity kind: <c>Post.Lexical.Search("running shoes", s => s.Top(20))</c>.
    /// Thin router over <see cref="EntityShape{T}"/>'s operations bridge, present on every Entity regardless of key type.
    /// </summary>
    public readonly struct LexicalStatics<T> where T : class, IEntity
    {
        /// <summary>
        /// The ranked matches for <paramref name="text"/>: identities with scores, best first, and a snippet when the
        /// declaration asks for one. Every term is optional and a row holding more of them ranks higher. The declaration
        /// must bound the answer with <c>Top</c> or <c>Page</c>, and may narrow it with <c>Within</c> and read the text as
        /// still being typed with <c>AsTyped</c>.
        /// </summary>
        public Task<IReadOnlyList<LexicalMatch<object>>> Search(
            string text,
            Action<LexicalSearchQuery<T>> configure,
            CancellationToken ct = default)
        {
            var declaration = Declare(configure);
            return EntityShape<T>.Current.Ops.LexicalSearchBoxed(declaration.Build(text), declaration.Scope, ct);
        }

        /// <summary>Typed-key overload of <see cref="Search"/>.</summary>
        public async Task<IReadOnlyList<LexicalMatch<TKey>>> Search<TKey>(
            string text,
            Action<LexicalSearchQuery<T>> configure,
            CancellationToken ct = default)
            where TKey : notnull
        {
            var declaration = Declare(configure);
            var matches = await EntityShape<T>.Current.Ops
                .LexicalSearchBoxed(declaration.Build(text), declaration.Scope, ct)
                .ConfigureAwait(false);
            return matches
                .Select(static m => new LexicalMatch<TKey>((TKey)m.Id, m.Score, m.Snippet))
                .ToArray();
        }

        /// <summary>The entities behind <see cref="Search"/>, loaded in rank order through the ordinary read path.</summary>
        public async Task<IReadOnlyList<T>> Find(
            string text,
            Action<LexicalSearchQuery<T>> configure,
            CancellationToken ct = default)
        {
            var declaration = Declare(configure);
            var ops = EntityShape<T>.Current.Ops;
            var matches = await ops.LexicalSearchBoxed(declaration.Build(text), declaration.Scope, ct).ConfigureAwait(false);
            if (matches.Count == 0) return [];
            var loaded = await ops.GetManyBoxed(matches.Select(static match => match.Id), ct).ConfigureAwait(false);
            return loaded.Where(static entity => entity is not null).ToArray()!;
        }

        /// <summary>
        /// Indexes every row of this kind, including rows that existed before the declaration, and answers how many
        /// rows the index now covers.
        /// </summary>
        public Task<long> Rebuild(CancellationToken ct = default)
            => EntityShape<T>.Current.Ops.LexicalRebuild(ct);

        /// <summary>What the routed store holds of this kind's lexical index now.</summary>
        public Task<LexicalIndexStatus> Status(CancellationToken ct = default)
            => EntityShape<T>.Current.Ops.LexicalStatus(ct);

        private static LexicalSearchQuery<T> Declare(Action<LexicalSearchQuery<T>> configure)
        {
            ArgumentNullException.ThrowIfNull(configure);
            var declaration = new LexicalSearchQuery<T>();
            configure(declaration);
            return declaration;
        }
    }
}

namespace Koan.Data.Core.Model
{
    using Koan.Data.Core.Lexical;

    /// <summary>
    /// Delivers the type-scoped <c>Post.Lexical</c> accessor as a C# 14 static extension member (ARCH-0135): every
    /// Entity kind gains it with <c>Sylin.Koan.Data.Core</c>, dispatching through <see cref="EntityShape{T}.Current"/>.
    /// </summary>
    public static class EntityLexicalExtensions
    {
        extension<T>(T) where T : class, IEntity
        {
            /// <summary>Lexical search over this Entity kind's <c>[Lexical]</c> properties: search, find, rebuild, status.</summary>
            public static LexicalStatics<T> Lexical => default;
        }
    }
}
