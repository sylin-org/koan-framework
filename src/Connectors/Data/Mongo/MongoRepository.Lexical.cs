using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Koan.Data.Abstractions;
using Koan.Data.Abstractions.Filtering;
using Koan.Data.Abstractions.Lexical;
using Koan.Data.Abstractions.Pipeline;
using Koan.Data.Abstractions.Sources;
using Koan.Data.Core;
using Koan.Data.Core.Scope;
using Koan.Data.Connector.Mongo.Runtime;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;

namespace Koan.Data.Connector.Mongo;

internal sealed partial class MongoRepository<TEntity, TKey>
{
    private const string LexicalScoreField = "__koanScore";

    private readonly ConcurrentDictionary<string, byte> _lexicalHeld = new(StringComparer.Ordinal);

    public async Task<IReadOnlyList<LexicalMatch<TKey>>> Search(
        LexicalQuery query,
        Filter? scope,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var spec = RequireLexical();
        var collection = await Collection(ct).ConfigureAwait(false);
        await RequireTextIndex(collection, ct).ConfigureAwait(false);

        var render = new RenderArgs<BsonDocument>(collection.DocumentSerializer, BsonSerializer.SerializerRegistry);
        var matchClauses = new List<BsonDocument>();
        if (scope is not null)
        {
            var scopeDoc = _queries.Predicate(scope).Render(render);
            if (scopeDoc.ElementCount > 0) matchClauses.Add(scopeDoc);
        }
        if (ManagedFieldWriteScope.Current is { Count: > 0 })
        {
            var guardDoc = _entity.WriteGuard().Render(render);
            if (guardDoc.ElementCount > 0) matchClauses.Add(guardDoc);
        }

        var stages = new List<BsonDocument>(5);
        if (query.Typing is null)
        {
            matchClauses.Insert(0, new BsonDocument("$text", new BsonDocument("$search", FormatMongoTextSearch(query))));
            stages.Add(new BsonDocument("$match", CombineAnd(matchClauses)));
            stages.Add(new BsonDocument("$addFields", new BsonDocument(LexicalScoreField, new BsonDocument("$meta", "textScore"))));
        }
        else
        {
            var fields = ResolveSearchableFields(spec);
            var (textMatch, scoreExpr) = BuildTypingRegexSearch(query, fields);
            matchClauses.Insert(0, textMatch);
            stages.Add(new BsonDocument("$match", CombineAnd(matchClauses)));
            stages.Add(new BsonDocument("$addFields", new BsonDocument(LexicalScoreField, scoreExpr)));
        }

        stages.Add(new BsonDocument("$sort", BuildLexicalSort()));
        if (query.Offset > 0) stages.Add(new BsonDocument("$skip", query.Offset));
        stages.Add(new BsonDocument("$limit", query.Limit));

        var documents = await collection
            .Aggregate<BsonDocument>(PipelineDefinition<BsonDocument, BsonDocument>.Create(stages), cancellationToken: ct)
            .ToListAsync(ct).ConfigureAwait(false);

        var matches = new List<LexicalMatch<TKey>>(documents.Count);
        foreach (var document in documents)
        {
            var score = document.TryGetValue(LexicalScoreField, out var scoreVal) && scoreVal.IsNumeric
                ? scoreVal.ToDouble()
                : 0.0;
            document.Remove(LexicalScoreField);
            matches.Add(new LexicalMatch<TKey>(_entity.Read(document).Id, score, Snippet: null));
        }
        return matches;
    }

    public async Task<long> Rebuild(CancellationToken ct = default)
    {
        _ = RequireLexical();
        if (_route.Access == DataSourceAccess.ReadOnly)
            throw new InvalidOperationException(
                $"MongoDB source '{_route.Source}' is ReadOnly and cannot rebuild lexical index.");
        var collection = await Collection(ct).ConfigureAwait(false);
        await RequireTextIndex(collection, ct).ConfigureAwait(false);
        return await collection.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty, cancellationToken: ct)
            .ConfigureAwait(false);
    }

    public async Task<LexicalIndexStatus> Status(CancellationToken ct = default)
    {
        var spec = RequireLexical();
        var collection = await Collection(ct).ConfigureAwait(false);
        using var cursor = await collection.Indexes.ListAsync(ct).ConfigureAwait(false);
        var indexes = await cursor.ToListAsync(ct).ConfigureAwait(false);
        var exists = indexes.Any(MongoSchema<TEntity, TKey>.IsTextIndex);
        var rows = await collection.CountDocumentsAsync(FilterDefinition<BsonDocument>.Empty, cancellationToken: ct)
            .ConfigureAwait(false);
        var indexed = exists ? rows : 0L;
        return new LexicalIndexStatus(
            Infrastructure.Constants.Provider.Name,
            spec.FieldNames,
            spec.Language,
            exists,
            rows,
            indexed,
            exists && indexed == rows);
    }

    private static SearchableSpec RequireLexical()
    {
        var spec = Koan.Data.Core.Model.EntityDescriptor.For(typeof(TEntity)).Search;
        if (spec is { HasExplicitAttribute: true } && spec.Fields.Count > 0)
            return spec;
        throw new NotSupportedException(
            $"{typeof(TEntity).Name} declares no [Searchable] property. Place [Searchable] on the string properties to search.");
    }

    private async Task RequireTextIndex(IMongoCollection<BsonDocument> collection, CancellationToken ct)
    {
        var name = collection.CollectionNamespace.CollectionName;
        if (_lexicalHeld.ContainsKey(name)) return;
        using var cursor = await collection.Indexes.ListAsync(ct).ConfigureAwait(false);
        var indexes = await cursor.ToListAsync(ct).ConfigureAwait(false);
        if (!indexes.Any(MongoSchema<TEntity, TKey>.IsTextIndex))
            throw new NotSupportedException(
                $"{typeof(TEntity).Name} declares [Searchable] properties, but MongoDB collection '{_route.Database}/{name}' " +
                $"on route '{_route.Source}' does not hold its text index. Allow StorageLifecycle=Managed and ReadWrite access " +
                "so the next use creates it, or create the text index yourself.");
        _lexicalHeld.TryAdd(name, 0);
    }

    private IReadOnlyList<(string Field, double Weight)> ResolveSearchableFields(SearchableSpec spec)
    {
        var resolvedFields = new List<(string, double)>(spec.Fields.Count);
        foreach (var field in spec.Fields)
        {
            var path = FieldPath.Of(field.Property.Name);
            var resolved = FieldPathResolver.Resolve(typeof(TEntity), path);
            resolvedFields.Add((_entity.Field(path, resolved, MappingConsumer.Index), field.Weight));
        }
        return resolvedFields;
    }

    private BsonDocument BuildLexicalSort()
    {
        var sort = new BsonDocument(LexicalScoreField, -1);
        if (!_entity.IsMapped)
        {
            sort[Infrastructure.Constants.Storage.Identity] = 1;
            return sort;
        }
        foreach (var part in _entity.Mapping!.Identity.Parts)
            sort[MongoValues.Path(part.PhysicalPath)] = 1;
        return sort;
    }

    private static BsonDocument CombineAnd(List<BsonDocument> clauses) =>
        clauses.Count == 1 ? clauses[0] : new BsonDocument("$and", new BsonArray(clauses));

    private static (BsonDocument Match, BsonDocument Score) BuildTypingRegexSearch(
        LexicalQuery query,
        IReadOnlyList<(string Field, double Weight)> fields)
    {
        var termClauses = new BsonArray();
        var scoreTerms = new BsonArray();

        foreach (var term in query.Terms)
        {
            var escaped = Regex.Escape(term);
            var pattern = query.IsTyping(term) ? $@"\b{escaped}" : $@"\b{escaped}\b";
            var fieldOr = new BsonArray();
            foreach (var (field, weight) in fields)
            {
                fieldOr.Add(new BsonDocument(field, new BsonDocument("$regex", pattern).Add("$options", "i")));
                var safeString = new BsonDocument("$cond", new BsonArray
                {
                    new BsonDocument("$eq", new BsonArray { new BsonDocument("$type", "$" + field), "string" }),
                    "$" + field,
                    string.Empty
                });
                scoreTerms.Add(new BsonDocument("$cond", new BsonArray
                {
                    new BsonDocument("$regexMatch", new BsonDocument
                    {
                        ["input"] = safeString,
                        ["regex"] = pattern,
                        ["options"] = "i"
                    }),
                    weight,
                    0.0
                }));
            }
            termClauses.Add(fieldOr.Count == 1 ? fieldOr[0] : new BsonDocument("$or", fieldOr));
        }

        var match = termClauses.Count == 1 ? termClauses[0].AsBsonDocument : new BsonDocument("$or", termClauses);
        var score = scoreTerms.Count == 1 ? scoreTerms[0].AsBsonDocument : new BsonDocument("$add", scoreTerms);
        return (match, score);
    }

    private static string FormatMongoTextSearch(LexicalQuery query)
    {
        var text = query.Text;
        var tokens = new List<string>();
        var index = 0;

        while (index < text.Length)
        {
            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
            if (index >= text.Length) break;

            var negated = false;
            if (text[index] == '-' && index + 1 < text.Length &&
                (text[index + 1] == '"' || char.IsLetterOrDigit(text[index + 1])))
            {
                negated = true;
                index++;
            }

            if (text[index] == '"')
            {
                index++;
                var close = text.IndexOf('"', index);
                var end = close < 0 ? text.Length : close;
                var words = ExtractWords(text.AsSpan(index, end - index));
                if (words.Count == 1)
                    tokens.Add((negated ? "-" : string.Empty) + words[0]);
                else if (words.Count > 1)
                    tokens.Add((negated ? "-" : string.Empty) + $"\"{string.Join(' ', words)}\"");
                index = close < 0 ? text.Length : close + 1;
                continue;
            }

            var start = index;
            while (index < text.Length && !char.IsWhiteSpace(text[index]) && text[index] != '"') index++;
            var wordsInSegment = ExtractWords(text.AsSpan(start, index - start));
            for (var i = 0; i < wordsInSegment.Count; i++)
                tokens.Add((i == 0 && negated ? "-" : string.Empty) + wordsInSegment[i]);
        }

        return tokens.Count == 0 ? string.Join(' ', query.Terms) : string.Join(' ', tokens);
    }

    private static List<string> ExtractWords(ReadOnlySpan<char> span)
    {
        var words = new List<string>();
        var start = -1;
        for (var i = 0; i <= span.Length; i++)
        {
            var inWord = i < span.Length && char.IsLetterOrDigit(span[i]);
            if (inWord && start < 0) start = i;
            if (inWord || start < 0) continue;
            words.Add(span[start..i].ToString());
            start = -1;
        }
        return words;
    }
}
