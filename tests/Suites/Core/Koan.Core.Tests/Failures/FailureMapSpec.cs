using Koan.Core.Failures;

namespace Koan.Core.Tests.Failures;

/// <summary>The failure kinds and map of core 5.8 of the adapter-convergence specs.</summary>
public sealed class FailureMapSpec
{
    /// <summary>A family's own kinds, as data's <c>DataFailureKind</c> adds a unique conflict over core's conflict.</summary>
    private enum FamilyKind
    {
        UniqueConflict,
        Refused
    }

    public static TheoryData<AdapterFailureKind> CoreKinds()
        => new(Enum.GetValues<AdapterFailureKind>().Where(kind => kind != AdapterFailureKind.Unknown));

    [Theory]
    [MemberData(nameof(CoreKinds))]
    public void Every_core_kind_round_trips_through_a_map(AdapterFailureKind kind)
    {
        var entries = Enum.GetValues<AdapterFailureKind>()
            .Where(candidate => candidate != AdapterFailureKind.Unknown)
            .Select(candidate => ($"code-{candidate}", (FailureMeaning)candidate))
            .ToArray();
        var map = new FailureMap(entries);

        var meaning = map.Classify($"code-{kind}");

        meaning.Kind.Should().Be(kind);
        meaning.FamilyKind.Should().BeNull();
    }

    [Fact]
    public void A_native_code_the_map_does_not_know_is_unknown()
    {
        var map = new FailureMap(("1205", AdapterFailureKind.Transient));

        map.Classify("2627").Kind.Should().Be(AdapterFailureKind.Unknown);
        map.Classify(2627).Kind.Should().Be(AdapterFailureKind.Unknown);
        map.Classify(null).Kind.Should().Be(AdapterFailureKind.Unknown);
        map.Classify("  ").Kind.Should().Be(AdapterFailureKind.Unknown);
        new FailureMap().Classify("1205").Should().Be(default(FailureMeaning));
    }

    [Fact]
    public void A_family_kind_rides_over_the_core_kind_it_refines()
    {
        var map = new FailureMap(
            ("23505", new FailureMeaning(AdapterFailureKind.Conflict, FamilyKind.UniqueConflict)),
            ("40P01", AdapterFailureKind.Transient));

        var unique = map.Classify("23505");
        unique.Kind.Should().Be(AdapterFailureKind.Conflict, "a reader that knows only core still sees a conflict");
        (unique.FamilyKind is FamilyKind.UniqueConflict).Should().BeTrue();
        map.Classify("40P01").FamilyKind.Should().BeNull();
    }

    [Fact]
    public void Codes_compare_ignoring_case_and_surrounding_space_and_numbers_by_invariant_text()
    {
        var map = new FailureMap(
            ("RESOURCE_EXHAUSTED", AdapterFailureKind.RateLimited),
            ("1205", AdapterFailureKind.Transient));

        map.Classify(" resource_exhausted ").Kind.Should().Be(AdapterFailureKind.RateLimited);
        map.Classify(1205).Kind.Should().Be(AdapterFailureKind.Transient);
    }

    [Fact]
    public void A_caught_exception_is_classified_by_its_type_and_the_codes_it_carries()
    {
        var map = new FailureMap()
            .For<StoreException>(
                static failure => failure.Codes,
                ("1205", AdapterFailureKind.Transient),
                ("2627", new FailureMeaning(AdapterFailureKind.Conflict, FamilyKind.UniqueConflict)));

        map.Classify(new StoreException("2627"), out var unique).FamilyKind.Should().Be(FamilyKind.UniqueConflict);
        unique.Should().Be("2627");

        map.Classify(new StoreException("50000", "1205"), out var deadlock).Kind
            .Should().Be(AdapterFailureKind.Transient, "a known code behind an unknown one still decides");
        deadlock.Should().Be("1205");
    }

    [Fact]
    public void An_unknown_code_on_a_known_type_is_unknown_and_still_reports_the_code()
    {
        var map = new FailureMap().For<StoreException>(static failure => failure.Codes, ("1205", AdapterFailureKind.Transient));

        map.Classify(new StoreException("50000"), out var code).Kind.Should().Be(AdapterFailureKind.Unknown);
        code.Should().Be("50000");
        map.Classify(new InvalidOperationException("1205"), out var none).Kind
            .Should().Be(AdapterFailureKind.Unknown, "an undeclared type is never read, and message text is never a code");
        none.Should().BeNull();
    }

    [Fact]
    public void Inner_exceptions_are_classified_and_a_type_alone_can_decide()
    {
        var map = new FailureMap()
            .For<StoreException>(static failure => failure.Codes, ("1205", AdapterFailureKind.Transient))
            .For<TimeoutException>(AdapterFailureKind.Timeout);

        map.Classify(new InvalidOperationException("wrapper", new StoreException("1205")), out var code).Kind
            .Should().Be(AdapterFailureKind.Transient);
        code.Should().Be("1205");
        map.Classify(new InvalidOperationException("wrapper", new TimeoutException()), out var none).Kind
            .Should().Be(AdapterFailureKind.Timeout);
        none.Should().BeNull();
    }

    [Fact]
    public void Codes_without_an_exception_and_codes_of_an_exception_are_separate_keys()
    {
        var map = new FailureMap(("429", AdapterFailureKind.RateLimited))
            .For<StoreException>(static failure => failure.Codes, ("1205", AdapterFailureKind.Transient));

        map.Classify("1205").Kind.Should().Be(AdapterFailureKind.Unknown);
        map.Classify(new StoreException("429"), out _).Kind.Should().Be(AdapterFailureKind.Unknown);
        map.Classify(429).Kind.Should().Be(AdapterFailureKind.RateLimited);
    }

    [Fact]
    public void A_type_declared_twice_is_refused()
    {
        var map = new FailureMap().For<TimeoutException>(AdapterFailureKind.Timeout);

        var twice = () => map.For<TimeoutException>(static _ => [], ("1", AdapterFailureKind.Transient));
        var unknown = () => new FailureMap().For<TimeoutException>(AdapterFailureKind.Unknown);

        twice.Should().Throw<ArgumentException>().WithMessage("*declared twice*");
        unknown.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_code_with_two_meanings_or_mapped_to_unknown_is_refused_when_the_map_is_built()
    {
        var twice = () => new FailureMap(
            ("429", AdapterFailureKind.RateLimited),
            (" 429", AdapterFailureKind.Overloaded));
        var unknown = () => new FailureMap(("999", AdapterFailureKind.Unknown));
        var blank = () => new FailureMap(("", AdapterFailureKind.Conflict));

        twice.Should().Throw<ArgumentException>().WithMessage("*mapped twice*");
        unknown.Should().Throw<ArgumentException>().WithMessage("*mapped to Unknown*");
        blank.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_family_kind_must_refine_a_core_kind_and_cannot_be_a_core_kind()
    {
        var overUnknown = () => new FailureMeaning(AdapterFailureKind.Unknown, FamilyKind.Refused);
        var coreAsFamily = () => new FailureMeaning(AdapterFailureKind.Conflict, AdapterFailureKind.Conflict);

        overUnknown.Should().Throw<ArgumentException>();
        coreAsFamily.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void The_exception_carries_kind_native_code_retry_safety_and_retry_after()
    {
        var inner = new InvalidOperationException("native");
        var failure = new AdapterFailureException(
            AdapterFailureKind.RateLimited, " 429 ", retrySafe: true, "Slow down.", TimeSpan.FromSeconds(-3), inner);

        failure.Kind.Should().Be(AdapterFailureKind.RateLimited);
        failure.NativeCode.Should().Be("429");
        failure.RetrySafe.Should().BeTrue();
        failure.RetryAfter.Should().Be(TimeSpan.Zero, "a negative wait is no wait");
        failure.InnerException.Should().BeSameAs(inner);
        new AdapterFailureException(AdapterFailureKind.Unknown, "  ", retrySafe: false, "x").NativeCode.Should().BeNull();
    }

    /// <summary>A driver exception that reports several native codes, as SQL Server reports a collection.</summary>
    private sealed class StoreException(params string[] codes) : Exception("store failed")
    {
        public IReadOnlyList<string> Codes { get; } = codes;
    }
}
