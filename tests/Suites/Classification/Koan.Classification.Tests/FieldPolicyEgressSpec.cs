using AwesomeAssertions;
using Koan.Data.Abstractions.Annotations;
using Xunit;

namespace Koan.Classification.Tests;

/// <summary>
/// SEC-0045 §3: one question, asked by every egress. <see cref="FieldPolicy.MayLeave(Egress)"/> answers it from the
/// member's declaration; the wire and AI predicates are two of its answers.
/// </summary>
public sealed class FieldPolicyEgressSpec
{
    private sealed class Declared
    {
        public string Open { get; set; } = "";
        [Privileged] public string Privileged { get; set; } = "";
        [Privileged(Wire = WirePolicy.Redact)] public string Redacted { get; set; } = "";
        [Privileged(Wire = WirePolicy.WriteOnly)] public string WriteOnly { get; set; } = "";
        [Pii] public string Pii { get; set; } = "";
        [Pii(Wire = WirePolicy.Redact)] public string RedactedPii { get; set; } = "";
        [Secret] public string Secret { get; set; } = "";
        [ServerOwned] public string ServerOwned { get; set; } = "";
    }

    // Member, then Wire, Agent, Index, Message, Cache.
    public static TheoryData<string, bool, bool, bool, bool, bool> Table => new()
    {
        { nameof(Declared.Open), true, true, true, true, true },
        { nameof(Declared.Privileged), true, false, false, true, true },
        { nameof(Declared.Redacted), false, false, false, true, true },
        { nameof(Declared.WriteOnly), false, false, false, false, true },
        { nameof(Declared.Pii), true, false, false, false, false },
        { nameof(Declared.RedactedPii), false, false, false, false, false },
        { nameof(Declared.Secret), false, false, false, false, false },
        { nameof(Declared.ServerOwned), true, true, true, true, true },
    };

    [Theory]
    [MemberData(nameof(Table))]
    public void A_member_may_leave_on_each_egress_as_its_declaration_says(
        string member, bool wire, bool agent, bool index, bool message, bool cache)
    {
        var policy = Policy(member);

        policy.MayLeave(Egress.Wire).Should().Be(wire, "Wire for {0}", member);
        policy.MayLeave(Egress.Agent).Should().Be(agent, "Agent for {0}", member);
        policy.MayLeave(Egress.Index).Should().Be(index, "Index for {0}", member);
        policy.MayLeave(Egress.Message).Should().Be(message, "Message for {0}", member);
        policy.MayLeave(Egress.Cache).Should().Be(cache, "Cache for {0}", member);
    }

    [Theory]
    [MemberData(nameof(Table))]
    public void The_wire_predicate_is_the_wire_answer(
        string member, bool wire, bool agent, bool index, bool message, bool cache)
    {
        _ = (agent, index, message, cache);
        Policy(member).IsWireReadDenied.Should().Be(!wire);
    }

    [Fact]
    public void A_member_that_is_never_for_ai_may_not_leave_to_an_agent()
    {
        foreach (var member in new[] { nameof(Declared.WriteOnly), nameof(Declared.Secret) })
        {
            var policy = Policy(member);
            policy.IsNeverForAi.Should().BeTrue();
            policy.MayLeave(Egress.Agent).Should().BeFalse();
        }
    }

    [Fact]
    public void An_egress_outside_the_closed_set_is_refused()
    {
        var act = () => FieldPolicy.Open.MayLeave((Egress)99);

        act.Should().Throw<ArgumentOutOfRangeException>().WithMessage("*Wire, Agent, Index, Message, Cache*");
    }

    private static FieldPolicy Policy(string member)
        => FieldPolicy.Resolve(typeof(Declared).GetProperty(member)!);
}
