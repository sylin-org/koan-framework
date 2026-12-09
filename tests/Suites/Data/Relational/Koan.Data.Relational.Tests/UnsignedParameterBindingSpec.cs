using AwesomeAssertions;
using Koan.Data.Relational.Mapping;
using Koan.Data.Relational.Npgsql.Runtime;
using Xunit;

namespace Koan.Data.Relational.Tests;

public sealed class UnsignedParameterBindingSpec
{
    [Fact]
    public void Unsigned_integers_bind_as_the_signed_value_the_store_holds()
    {
        RelationalUnsignedBinding.Widen((sbyte)-5).Should().Be((short)-5).And.BeOfType<short>();
        RelationalUnsignedBinding.Widen((ushort)65535).Should().Be(65535).And.BeOfType<int>();
        RelationalUnsignedBinding.Widen(uint.MaxValue).Should().Be(4294967295L).And.BeOfType<long>();
        RelationalUnsignedBinding.Widen(5UL).Should().Be(5L).And.BeOfType<long>();
        RelationalUnsignedBinding.Widen(ulong.MaxValue).Should().Be(18446744073709551615m).And.BeOfType<decimal>();
    }

    [Fact]
    public void Other_values_pass_through()
    {
        RelationalUnsignedBinding.Widen(null).Should().BeNull();
        RelationalUnsignedBinding.Widen("x").Should().Be("x");
        RelationalUnsignedBinding.Widen(7).Should().Be(7).And.BeOfType<int>();
    }

    [Fact]
    public void Npgsql_binds_a_window_seek_value_of_an_unsigned_member_widened()
    {
        NpgsqlDialectHelper.Bind((ushort)2).Should().Be(2).And.BeOfType<int>();
    }
}
