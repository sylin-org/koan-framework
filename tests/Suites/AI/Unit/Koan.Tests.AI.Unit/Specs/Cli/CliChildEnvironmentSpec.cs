using AwesomeAssertions;
using Koan.AI.Cli;
using Xunit;

namespace Koan.Tests.AI.Unit.Specs.Cli;

/// <summary>
/// AI-0050: a CLI child starts with an environment the CLI sub-layer declares, not this process's. The builder takes the
/// declared names from what it reads and nothing else: a cloud credential, a database string or an unrelated vendor
/// key in the parent's environment never reaches the child.
/// </summary>
public sealed class CliChildEnvironmentSpec
{
    private static readonly string HomeVariable = OperatingSystem.IsWindows() ? "USERPROFILE" : "HOME";

    [Fact]
    public void The_child_environment_holds_only_declared_variables_from_the_parent()
    {
        var parent = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PATH"] = "/usr/bin",
            [HomeVariable] = "/home/someone",
            ["AWS_SECRET_ACCESS_KEY"] = "aws-secret-from-parent",
            ["ANTHROPIC_API_KEY"] = "sk-ant-from-parent",
            ["ConnectionStrings__Default"] = "Server=db;Password=parent",
            ["KOAN_UNRELATED"] = "unrelated"
        };

        var declared = CliAdapterBase.DeclaredEnvironment(name => parent.GetValueOrDefault(name));

        declared.Keys.Should().OnlyContain(name => CliAdapterBase.InheritedVariables.Contains(name),
            "a child gets only the names the sub-layer declares");
        declared.Should().Contain("PATH", "/usr/bin").And.Contain(HomeVariable, "/home/someone");
        declared.Keys.Should().NotContain(new[] { "AWS_SECRET_ACCESS_KEY", "ANTHROPIC_API_KEY", "ConnectionStrings__Default", "KOAN_UNRELATED" });
        declared.Values.Should().NotContain(value => value.Contains("parent", StringComparison.Ordinal));
    }

    [Fact]
    public void A_declared_variable_the_parent_does_not_set_is_absent_from_the_child()
    {
        var declared = CliAdapterBase.DeclaredEnvironment(name => name == "PATH" ? "/usr/bin" : null);

        declared.Should().ContainSingle().Which.Key.Should().Be("PATH");
    }

    [Fact]
    public void The_declared_names_carry_the_search_path_and_the_home_a_cli_reads_its_sign_in_under()
        => CliAdapterBase.InheritedVariables.Should().Contain(new[] { "PATH", HomeVariable });
}
