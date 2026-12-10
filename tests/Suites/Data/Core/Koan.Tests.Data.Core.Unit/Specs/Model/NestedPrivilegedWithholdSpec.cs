using Koan.Data.Abstractions.Annotations;
using Koan.Data.Core.Model;
using Xunit;

namespace Koan.Tests.Data.Core.Specs.Model;

/// <summary>
/// A privileged member nested where no path can express it is not dropped: the descriptor still withholds it on every
/// egress its declaration closes.
/// </summary>
public sealed class NestedPrivilegedWithholdSpec
{
    [Fact]
    public void A_write_only_member_under_a_dictionary_value_does_not_leave_on_the_wire()
    {
        var descriptor = EntityDescriptor.For<Directory>();

        var withheld = descriptor.Withholds(Egress.Wire);

        Assert.NotNull(withheld);
        Assert.Contains("Contacts", withheld);
        Assert.Contains("Token", withheld);
    }

    [Fact]
    public void A_member_with_no_privileged_content_under_a_dictionary_value_withholds_nothing()
    {
        Assert.Null(EntityDescriptor.For<OpenDirectory>().Withholds(Egress.Wire));
    }

    private sealed class Directory : Entity
    {
        public Dictionary<string, Contact> Contacts { get; set; } = [];
    }

    private sealed class Contact
    {
        public string Label { get; set; } = "";

        [Privileged(Wire = WirePolicy.WriteOnly)]
        public string Token { get; set; } = "";
    }

    private sealed class OpenDirectory : Entity
    {
        public Dictionary<string, OpenContact> Contacts { get; set; } = [];
    }

    private sealed class OpenContact
    {
        public string Label { get; set; } = "";
    }
}
