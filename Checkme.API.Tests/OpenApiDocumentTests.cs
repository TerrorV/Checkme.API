using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Checkme.API.Tests;

/// <summary>
/// The published contract (CM-016): <c>docs/openapi-v2.json</c> is the document the API generates at
/// <c>/openapi/v2.json</c>. When this test fails after an intended API change, regenerate the file with
/// <c>CHECKME_UPDATE_OPENAPI=1 dotnet test --filter OpenApiDocumentTests</c>, review the diff, and commit it
/// with the change (and the matching edit of docs/api-v2.md).
/// </summary>
public sealed class OpenApiDocumentTests(CheckmeApiFactory factory) : IClassFixture<CheckmeApiFactory>
{
    private const string UpdateVariable = "CHECKME_UPDATE_OPENAPI";

    [Fact]
    public async Task Generated_document_matches_committed_docs_openapi_v2_json()
    {
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/openapi/v2.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var generated = Normalize(await response.Content.ReadAsStringAsync());

        var path = Path.Combine(RepositoryRoot(), "docs", "openapi-v2.json");
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            await File.WriteAllTextAsync(path, generated);
        }

        Assert.True(File.Exists(path), $"{path} is missing. Generate it with {UpdateVariable}=1 dotnet test --filter OpenApiDocumentTests.");
        var committed = Normalize(await File.ReadAllTextAsync(path));
        Assert.True(
            committed == generated,
            $"docs/openapi-v2.json differs from the document the API generates. If the API change is intended, run "
            + $"{UpdateVariable}=1 dotnet test --filter OpenApiDocumentTests and commit the file with docs/api-v2.md.\n"
            + FirstDifference(committed, generated));
    }

    [Fact]
    public async Task Document_has_no_host_specific_servers_entry()
    {
        using var client = factory.CreateClient();
        var document = JsonNode.Parse(await client.GetStringAsync("/openapi/v2.json"))!;

        Assert.Null(document["servers"]);
    }

    /// <summary>Indented, LF line endings, trailing newline: the committed file is byte-for-byte this.</summary>
    private static string Normalize(string json) =>
        JsonNode.Parse(json)!.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }).ReplaceLineEndings("\n") + "\n";

    private static string FirstDifference(string committed, string generated)
    {
        var a = committed.Split('\n');
        var b = generated.Split('\n');
        for (var i = 0; i < Math.Max(a.Length, b.Length); i++)
        {
            var left = i < a.Length ? a[i] : "<end of file>";
            var right = i < b.Length ? b[i] : "<end of file>";
            if (left != right)
            {
                return $"First difference at line {i + 1}:\n  committed: {left}\n  generated: {right}";
            }
        }

        return string.Empty;
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Checkme.API.sln")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException($"Checkme.API.sln not found above {AppContext.BaseDirectory}.");
    }
}
