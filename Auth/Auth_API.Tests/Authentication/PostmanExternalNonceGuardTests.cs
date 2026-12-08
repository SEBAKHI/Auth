using System.Text.Json;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// S10 T-8: the shipped Postman collection obtains its sign-in nonce from the server,
/// as the apps do. Before, External Login read a variable nothing set, so a tester got
/// ExternalAuth.NonceRequired with no request in the collection that could fix it.
/// </summary>
/// <remarks>
/// Deliberate break, verified red: the External Nonce request's test script removed.
/// </remarks>
public class PostmanExternalNonceGuardTests
{
    [Fact]
    public void PostmanCollection_ExternalLogin_UsesServerNonce()
    {
        using var collection = JsonDocument.Parse(File.ReadAllText(CollectionPath()));
        var items = Flatten(collection.RootElement).ToList();
        items.Should().NotBeEmpty("the walk must have found the collection's requests");

        var names = items.Select(item => item.GetProperty("name").GetString()).ToList();
        var nonceIndex = names.IndexOf("External Nonce");
        var exchangeIndex = names.IndexOf("Exchange Google Code");
        var loginIndex = names.IndexOf("External Login (Google)");
        nonceIndex.Should().BeGreaterThanOrEqualTo(0, "the collection must have a request that fetches the nonce");
        exchangeIndex.Should().BeGreaterThan(nonceIndex, "the nonce comes before Google mints the token");
        loginIndex.Should().BeGreaterThan(exchangeIndex);

        var nonceRequest = items[nonceIndex];
        var request = nonceRequest.GetProperty("request");
        request.GetProperty("method").GetString().Should().Be("POST");
        request.GetProperty("url").GetProperty("raw").GetString()
            .Should().Be("{{baseUrl}}/api/v1/auth/external-nonce");
        var script = string.Join('\n', nonceRequest.GetProperty("event").EnumerateArray()
            .Where(e => e.GetProperty("listen").GetString() == "test")
            .SelectMany(e => e.GetProperty("script").GetProperty("exec").EnumerateArray())
            .Select(line => line.GetString()));
        script.Should().Contain("pm.collectionVariables.set('externalNonce', pm.response.json().nonce",
            "the test script is what hands the server's nonce to the later requests");

        items[loginIndex].GetProperty("request").GetProperty("body").GetProperty("raw").GetString()
            .Should().Contain("\"nonce\": \"{{externalNonce}}\"");
    }

    /// <summary>Every request of the collection, folders walked depth first, in file order.</summary>
    private static IEnumerable<JsonElement> Flatten(JsonElement node)
    {
        if (!node.TryGetProperty("item", out var children))
        {
            yield break;
        }

        foreach (var child in children.EnumerateArray())
        {
            if (child.TryGetProperty("request", out _))
            {
                yield return child;
            }

            foreach (var nested in Flatten(child))
            {
                yield return nested;
            }
        }
    }

    private static string CollectionPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Auth.sln")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName ?? throw new InvalidOperationException("Auth.sln not found above the test output directory."),
            "Auth_API", "Postman", "AuthSystem.postman_collection.json");
    }
}
