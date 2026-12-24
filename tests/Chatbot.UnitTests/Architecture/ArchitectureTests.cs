using System.Reflection;
using Chatbot.Application.Abstractions.Retrieval;
using Chatbot.Domain.Common;

namespace Chatbot.UnitTests.Architecture;

/// <summary>
/// Enforces the dependency rule.
/// </summary>
/// <remarks>
/// Layering is the kind of constraint that erodes one convenient using directive at a time, and a
/// reviewer will not catch every instance. Asserting it against the compiled assembly makes the
/// erosion a build failure instead.
/// </remarks>
public sealed class ArchitectureTests
{
    private static readonly Assembly Domain = typeof(DomainException).Assembly;
    private static readonly Assembly Application = typeof(ChunkSearchQuery).Assembly;

    /// <summary>
    /// Frameworks the domain must never reach. Each one, if referenced, would tie the business
    /// rules to a delivery mechanism or a storage technology.
    /// </summary>
    private static readonly string[] ForbiddenInDomain =
    [
        "Microsoft.AspNetCore",
        "Microsoft.EntityFrameworkCore",
        "Npgsql",
        "Anthropic",
        "Serilog",
        "CsvHelper",
        "DocumentFormat.OpenXml",
        "UglyToad",
        "Swashbuckle",
        "Microsoft.Extensions.Http",
    ];

    /// <summary>
    /// The application layer may depend on abstractions but not on any concrete provider,
    /// database or web framework.
    /// </summary>
    private static readonly string[] ForbiddenInApplication =
    [
        "Microsoft.AspNetCore",
        "Microsoft.EntityFrameworkCore",
        "Npgsql",
        "Anthropic",
        "Chatbot.Infrastructure",
        "Chatbot.Api",
    ];

    [Fact]
    public void Domain_DependsOnNothingButTheBaseClassLibrary()
    {
        var referenced = Domain.GetReferencedAssemblies()
            .Select(assembly => assembly.Name ?? string.Empty)
            .ToArray();

        foreach (var forbidden in ForbiddenInDomain)
        {
            Assert.DoesNotContain(
                referenced,
                name => name.StartsWith(forbidden, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Domain_DoesNotReferenceTheApplicationOrAnyOuterLayer()
    {
        var referenced = Domain.GetReferencedAssemblies()
            .Select(assembly => assembly.Name ?? string.Empty)
            .ToArray();

        Assert.DoesNotContain("Chatbot.Application", referenced);
        Assert.DoesNotContain("Chatbot.Infrastructure", referenced);
        Assert.DoesNotContain("Chatbot.Api", referenced);
    }

    [Fact]
    public void Application_DependsOnAbstractionsOnly()
    {
        var referenced = Application.GetReferencedAssemblies()
            .Select(assembly => assembly.Name ?? string.Empty)
            .ToArray();

        foreach (var forbidden in ForbiddenInApplication)
        {
            Assert.DoesNotContain(
                referenced,
                name => name.StartsWith(forbidden, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Application_DoesReferenceTheDomain()
    {
        // The counterpart to the checks above: proving the rule is real, not just that the
        // assembly happens to reference nothing interesting.
        var referenced = Application.GetReferencedAssemblies()
            .Select(assembly => assembly.Name ?? string.Empty);

        Assert.Contains("Chatbot.Domain", referenced);
    }

    [Fact]
    public void NoDomainTypeExposesAPersistenceOrWebTypeInItsPublicSurface()
    {
        var offenders = Domain.GetExportedTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static))
            .Where(method => method.DeclaringType?.Assembly == Domain)
            .SelectMany(method => method.GetParameters()
                .Select(parameter => parameter.ParameterType)
                .Append(method.ReturnType))
            .Select(type => type.Namespace ?? string.Empty)
            .Where(ns =>
                ns.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal)
                || ns.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal)
                || ns.StartsWith("Npgsql", StringComparison.Ordinal))
            .Distinct()
            .ToArray();

        Assert.Empty(offenders);
    }

    [Fact]
    public void TheOnlyWayToSearchChunksRequiresADatasetScope()
    {
        // A "search everything" overload appearing on this interface would silently remove the
        // isolation guarantee, so its shape is asserted rather than assumed.
        var methods = typeof(IChunkSearchIndex).GetMethods();

        var search = Assert.Single(methods);
        Assert.Equal(nameof(IChunkSearchIndex.SearchAsync), search.Name);

        var queryParameter = search.GetParameters()[0];
        Assert.Equal(typeof(ChunkSearchQuery), queryParameter.ParameterType);
    }
}
