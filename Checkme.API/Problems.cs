using Microsoft.AspNetCore.Http.HttpResults;

namespace Checkme.API;

/// <summary>Problem documents shared by the endpoints.</summary>
internal static class Problems
{
    /// <summary>A <c>400</c> whose <c>errors</c> map names <paramref name="field"/>.</summary>
    public static ValidationProblem Invalid(string field, params string[] errors) =>
        TypedResults.ValidationProblem(
            new Dictionary<string, string[]> { [field] = errors },
            title: "The request is malformed.");
}
