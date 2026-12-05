using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace konstitech.DotNetDeck.Foundation.Tests;

public class FoundationArityTests
{
    [Test]
    public async Task PolicyDeclarationsRespectArityBoundary()
    {
        var methods = typeof(FoundationContractTests).GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        foreach (var name in new[] { nameof(FoundationContractTests.CentralConfigurationMatchesPlan), nameof(FoundationContractTests.ProjectsRespectLockedDependencyGraph) })
        {
            var matches = methods.Where(method => method.Name == name).ToArray();
            await Assert.That(matches).HasSingleItem();
            var method = matches.Single();
            await Assert.That(method.IsPublic && !method.IsStatic && !method.IsGenericMethod).IsTrue();
            await Assert.That(method.ReturnType).IsEqualTo(typeof(Task));
            await Assert.That(method.GetCustomAttribute<AsyncStateMachineAttribute>()).IsNotNull();
            await Assert.That(method.GetParameters()).IsEmpty();
        }

        var accepted = CountProbeParameters("static void Write(int a, int b, int c)");
        var rejected = CountProbeParameters("static void Write(int a, int b, int c, int d = 0)");
        await Assert.That(accepted).IsEqualTo(3);
        await Assert.That(rejected).IsEqualTo(4);
        await Assert.That(accepted <= 3).IsTrue();
        await Assert.That(rejected <= 3).IsFalse();
    }

    private static int CountProbeParameters(string signature)
    {
        var match = Regex.Match(signature, @"\Astatic void Write\(([^()]*)\)\z");
        if (!match.Success)
        {
            throw new FormatException("Unsupported method signature.");
        }

        var parameters = match.Groups[1].Value;
        if (string.IsNullOrWhiteSpace(parameters))
        {
            return 0;
        }

        var parts = parameters.Split(',');
        if (parts.Any(part => !Regex.IsMatch(part, @"\A\s*int\s+\w+\s*(?:=\s*-?[0-9]+\s*)?\z")))
        {
            throw new FormatException("Unsupported parameter declaration.");
        }

        return parts.Length;
    }
}
