using System.Collections.Frozen;
using System.Globalization;

namespace Koan.Core.Failures;

/// <summary>
/// An adapter's declaration of what its store's failures mean (ARCH-0151, core layer 5.8 and 9). Its keys are an
/// exception type and a native code: an error number, a SQLSTATE, an HTTP status, a vendor error code. Codes that
/// arrive without an exception (an error event inside a successful stream, a process exit code, a status read
/// before any exception exists) are keyed by the code alone. Classification is a lookup and never reads message
/// text; the adapter does not catch in order to classify, the layer that wraps its call does.
/// </summary>
/// <remarks>
/// <para>Codes compare ordinally, ignoring case and surrounding white space, because vendors are not consistent about
/// either (<c>RESOURCE_EXHAUSTED</c>, <c>rate_limit_error</c>). A code has one meaning within its key: a code mapped
/// twice, or mapped to <see cref="AdapterFailureKind.Unknown"/>, is a declaration error and is refused when the map is
/// built. A number is written as its invariant decimal text.</para>
/// <para>The map is immutable: each <c>For</c> returns a new map. Build it once, as part of the adapter's declared
/// profile, and share it.</para>
/// </remarks>
public sealed class FailureMap
{
    private readonly FrozenDictionary<string, FailureMeaning> _codes;
    private readonly Rule[] _rules;

    /// <summary>Builds a map of the codes that arrive without an exception.</summary>
    /// <param name="codes">Each native code with its meaning. A core kind converts to a meaning implicitly; a family
    /// kind is written <c>new FailureMeaning(coreKind, familyKind)</c>.</param>
    /// <exception cref="ArgumentException">A code is blank, appears twice, or is mapped to Unknown.</exception>
    public FailureMap(params ReadOnlySpan<(string NativeCode, FailureMeaning Meaning)> codes)
        : this(Freeze(codes, nameof(codes)), [])
    {
    }

    private FailureMap(FrozenDictionary<string, FailureMeaning> codes, Rule[] rules)
    {
        _codes = codes;
        _rules = rules;
    }

    /// <summary>
    /// A map that also knows the codes an exception of type <typeparamref name="TException"/> carries.
    /// </summary>
    /// <typeparam name="TException">The exception type. Types are tried in the order they were declared, so declare a
    /// derived type before its base.</typeparam>
    /// <param name="readCodes">Reads the native codes from the exception, most significant first (a driver that
    /// reports several errors yields each).</param>
    /// <param name="codes">Each native code with its meaning.</param>
    /// <exception cref="ArgumentException">The type is already declared, or a code is blank, appears twice, or is
    /// mapped to Unknown.</exception>
    public FailureMap For<TException>(
        Func<TException, IEnumerable<string>> readCodes,
        params ReadOnlySpan<(string NativeCode, FailureMeaning Meaning)> codes)
        where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(readCodes);
        return Add(new Rule(
            typeof(TException),
            failure => failure is TException typed ? readCodes(typed) : null,
            Freeze(codes, nameof(codes)),
            default));
    }

    /// <summary>A map that also gives every exception of type <typeparamref name="TException"/> one meaning, for an
    /// exception whose type alone says what happened.</summary>
    /// <exception cref="ArgumentException">The type is already declared, or the meaning is Unknown.</exception>
    public FailureMap For<TException>(FailureMeaning meaning)
        where TException : Exception
    {
        if (meaning.Kind == AdapterFailureKind.Unknown)
        {
            throw new ArgumentException(
                $"{typeof(TException).Name} is mapped to Unknown. Leave a type the adapter cannot interpret out of the map.",
                nameof(meaning));
        }

        return Add(new Rule(typeof(TException), failure => failure is TException ? [] : null, null, meaning));
    }

    /// <summary>What a code that arrived without an exception means, or <see cref="AdapterFailureKind.Unknown"/> when
    /// the map does not know it (including a null or blank code).</summary>
    public FailureMeaning Classify(string? nativeCode) => Lookup(_codes, nativeCode);

    /// <summary>What a numeric code that arrived without an exception means, looked up as its invariant decimal text.</summary>
    public FailureMeaning Classify(int nativeCode) => Classify(nativeCode.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// What a caught exception means. The exception and then each inner exception are matched against the declared
    /// types in order; for a matching type, each code it carries is looked up until one is known.
    /// </summary>
    /// <param name="failure">The caught exception.</param>
    /// <param name="nativeCode">The code the meaning came from; when nothing was known, the first code read, so the
    /// failure still reports what the store said; null when no code was read.</param>
    /// <returns>The meaning, or <see cref="AdapterFailureKind.Unknown"/>.</returns>
    public FailureMeaning Classify(Exception failure, out string? nativeCode)
    {
        ArgumentNullException.ThrowIfNull(failure);
        string? firstRead = null;
        for (var current = failure; current is not null; current = current.InnerException)
        {
            foreach (var rule in _rules)
            {
                if (rule.Read(current) is not { } read)
                {
                    continue;
                }

                if (rule.Codes is null)
                {
                    nativeCode = null;
                    return rule.Meaning;
                }

                foreach (var code in read)
                {
                    if (string.IsNullOrWhiteSpace(code))
                    {
                        continue;
                    }

                    var trimmed = code.Trim();
                    firstRead ??= trimmed;
                    if (rule.Codes.TryGetValue(trimmed, out var meaning))
                    {
                        nativeCode = trimmed;
                        return meaning;
                    }
                }
            }
        }

        nativeCode = firstRead;
        return AdapterFailureKind.Unknown;
    }

    private FailureMap Add(Rule rule)
    {
        if (Array.Exists(_rules, existing => existing.Type == rule.Type))
        {
            throw new ArgumentException($"{rule.Type.Name} is declared twice. An exception type has one entry.");
        }

        return new FailureMap(_codes, [.. _rules, rule]);
    }

    private static FailureMeaning Lookup(FrozenDictionary<string, FailureMeaning> codes, string? nativeCode)
        => !string.IsNullOrWhiteSpace(nativeCode) && codes.TryGetValue(nativeCode.Trim(), out var meaning)
            ? meaning
            : AdapterFailureKind.Unknown;

    private static FrozenDictionary<string, FailureMeaning> Freeze(
        ReadOnlySpan<(string NativeCode, FailureMeaning Meaning)> entries,
        string parameter)
    {
        var meanings = new Dictionary<string, FailureMeaning>(entries.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var (nativeCode, meaning) in entries)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(nativeCode, parameter);
            if (meaning.Kind == AdapterFailureKind.Unknown)
            {
                throw new ArgumentException(
                    $"Native code '{nativeCode}' is mapped to Unknown. Leave a code the adapter cannot interpret out of the map.",
                    parameter);
            }

            if (!meanings.TryAdd(nativeCode.Trim(), meaning))
            {
                throw new ArgumentException($"Native code '{nativeCode}' is mapped twice. A code has one meaning.", parameter);
            }
        }

        return meanings.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    /// <param name="Type">The declared exception type.</param>
    /// <param name="Read">The codes of an exception of that type, or null for any other exception.</param>
    /// <param name="Codes">The meaning of each code, or null when the type alone decides.</param>
    /// <param name="Meaning">The meaning of the type alone, when <paramref name="Codes"/> is null.</param>
    private readonly record struct Rule(
        Type Type,
        Func<Exception, IEnumerable<string>?> Read,
        FrozenDictionary<string, FailureMeaning>? Codes,
        FailureMeaning Meaning);
}
