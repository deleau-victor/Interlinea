using AwesomeAssertions;
using NetArchTest.Rules;

namespace Architecture.UnitTests;

/// <summary>
/// The dependencies allowed between the bounded contexts of the domain, as CLAUDE.md lists them:
/// Common depends on nothing; Reference, Fares and TravelRules on Common only; Search on all.
/// Read from the IL, so a dependency inside a method body counts too.
/// </summary>
public sealed class BoundedContextsTests
{
    private const string Common = "Domain.Common";
    private const string Reference = "Domain.Reference";
    private const string Fares = "Domain.Fares";
    private const string TravelRules = "Domain.TravelRules";
    private const string Search = "Domain.Search";

    private static readonly System.Reflection.Assembly Domain = typeof(Domain.Common.DateRange).Assembly;

    public static TheoryData<string, string[]> ForbiddenDependencies => new()
    {
        { Common, [Reference, Fares, TravelRules, Search] },
        { Reference, [Fares, TravelRules, Search] },
        { Fares, [Reference, TravelRules, Search] },
        { TravelRules, [Reference, Fares, Search] },
    };

    [Theory]
    [MemberData(nameof(ForbiddenDependencies))]
    public void Context_DependsOnlyOnTheContextsItIsAllowed(string context, string[] forbidden)
    {
        // Arrange — a rule over an empty namespace passes for nothing: the context must exist.
        Types.InAssembly(Domain).That().ResideInNamespace(context).GetTypes().Should().NotBeEmpty();

        // Act
        NetArchTest.Rules.TestResult result = Types.InAssembly(Domain)
            .That().ResideInNamespace(context)
            .ShouldNot().HaveDependencyOnAny(forbidden)
            .GetResult();

        // Assert
        result.IsSuccessful.Should().BeTrue(
            $"{context} may not depend on {string.Join(", ", forbidden)}; offending types: "
            + string.Join(", ", result.FailingTypes?.Select(type => type.FullName) ?? []));
    }
}
