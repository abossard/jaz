using System.Net;

namespace Jaz;

internal enum FoundryEndpointRoute
{
    Project,
    OpenAiV1,
    Models,
    AzureOpenAiDeployment
}

internal sealed record FoundryEndpoint(
    FoundryEndpointRoute Route,
    Uri CompletionUri,
    string TokenScope)
{
    internal const string FoundryTokenScope = "https://ai.azure.com/.default";
    internal const string AzureOpenAiTokenScope = "https://cognitiveservices.azure.com/.default";
    internal const string ModelsApiVersion = "2024-05-01-preview";

    internal bool IncludesModel => Route is not FoundryEndpointRoute.AzureOpenAiDeployment;

    public override string ToString() => "<FoundryEndpoint: redacted>";

    internal static FoundryEndpoint Normalize(
        Uri endpoint,
        string? deployment,
        string apiVersion)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri)
        {
            throw new ArgumentException("The Foundry endpoint must be an absolute URI.", nameof(endpoint));
        }

        ValidateEndpoint(endpoint);
        string path = endpoint.AbsolutePath.TrimEnd('/');
        string[] segments = GetSegments(path);

        if (IsProjectCompletionBase(segments))
        {
            EnsureNoDeploymentOverride(deployment);
            return new FoundryEndpoint(
                FoundryEndpointRoute.Project,
                BuildUri(endpoint, path + "/openai/v1/chat/completions"),
                FoundryTokenScope);
        }

        if (IsProjectCompletionFull(segments))
        {
            EnsureNoDeploymentOverride(deployment);
            return new FoundryEndpoint(
                FoundryEndpointRoute.Project,
                BuildUri(endpoint, path),
                FoundryTokenScope);
        }

        if (IsOpenAiV1Base(segments))
        {
            EnsureNoDeploymentOverride(deployment);
            return new FoundryEndpoint(
                FoundryEndpointRoute.OpenAiV1,
                BuildUri(endpoint, path + "/chat/completions"),
                FoundryTokenScope);
        }

        if (IsOpenAiV1Full(segments))
        {
            EnsureNoDeploymentOverride(deployment);
            return new FoundryEndpoint(
                FoundryEndpointRoute.OpenAiV1,
                BuildUri(endpoint, path),
                FoundryTokenScope);
        }

        if (IsModelsBase(segments))
        {
            EnsureNoDeploymentOverride(deployment);
            return new FoundryEndpoint(
                FoundryEndpointRoute.Models,
                BuildUriWithApiVersionWhenAbsent(endpoint, path + "/chat/completions", ModelsApiVersion),
                FoundryTokenScope);
        }

        if (IsModelsFull(segments))
        {
            EnsureNoDeploymentOverride(deployment);
            return new FoundryEndpoint(
                FoundryEndpointRoute.Models,
                BuildUriWithApiVersionWhenAbsent(endpoint, path, ModelsApiVersion),
                FoundryTokenScope);
        }

        if (IsDeploymentFull(segments))
        {
            string pathDeployment = Uri.UnescapeDataString(segments[2]);
            if (deployment is not null &&
                !string.Equals(pathDeployment, deployment, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    "The endpoint deployment conflicts with the configured deployment.",
                    nameof(deployment));
            }

            return new FoundryEndpoint(
                FoundryEndpointRoute.AzureOpenAiDeployment,
                BuildUriWithApiVersionWhenAbsent(endpoint, path, apiVersion),
                AzureOpenAiTokenScope);
        }

        if (segments.Length == 0 && deployment is not null)
        {
            string normalizedPath = "/openai/deployments/" +
                Uri.EscapeDataString(deployment) +
                "/chat/completions";
            return new FoundryEndpoint(
                FoundryEndpointRoute.AzureOpenAiDeployment,
                BuildUriWithApiVersionWhenAbsent(endpoint, normalizedPath, apiVersion),
                AzureOpenAiTokenScope);
        }

        if (segments.Length == 0)
        {
            throw new ArgumentException(
                "A deployment is required for an Azure OpenAI resource endpoint.",
                nameof(deployment));
        }

        throw new ArgumentException(
            "The Foundry endpoint does not match a supported route or contains a mixed route shape.",
            nameof(endpoint));
    }

    private static void ValidateEndpoint(Uri endpoint)
    {
        if (!string.IsNullOrEmpty(endpoint.Fragment))
        {
            throw new ArgumentException("The Foundry endpoint cannot contain a fragment.", nameof(endpoint));
        }

        if (!string.IsNullOrEmpty(endpoint.UserInfo))
        {
            throw new ArgumentException("The Foundry endpoint cannot contain user information.", nameof(endpoint));
        }

        if (endpoint.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (endpoint.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            IsLoopback(endpoint))
        {
            return;
        }

        throw new ArgumentException(
            "The Foundry endpoint must use HTTPS unless the host is loopback.",
            nameof(endpoint));
    }

    private static bool IsLoopback(Uri endpoint)
    {
        if (endpoint.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string host = endpoint.Host.Trim('[', ']');
        return IPAddress.TryParse(host, out IPAddress? address) &&
            (address.Equals(IPAddress.Loopback) || address.Equals(IPAddress.IPv6Loopback));
    }

    private static string[] GetSegments(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return [];
        }

        string[] segments = path.TrimStart('/').Split('/');
        if (segments.Any(string.IsNullOrEmpty))
        {
            throw new ArgumentException(
                "The Foundry endpoint cannot contain an empty path segment.",
                nameof(path));
        }

        return segments;
    }

    private static bool IsProjectCompletionBase(string[] segments) =>
        segments.Length == 3 &&
        SegmentEquals(segments, 0, "api") &&
        SegmentEquals(segments, 1, "projects");

    private static bool IsProjectCompletionFull(string[] segments) =>
        segments.Length == 7 &&
        SegmentEquals(segments, 0, "api") &&
        SegmentEquals(segments, 1, "projects") &&
        SegmentEquals(segments, 3, "openai") &&
        SegmentEquals(segments, 4, "v1") &&
        SegmentEquals(segments, 5, "chat") &&
        SegmentEquals(segments, 6, "completions");

    private static bool IsOpenAiV1Base(string[] segments) =>
        segments.Length == 2 &&
        SegmentEquals(segments, 0, "openai") &&
        SegmentEquals(segments, 1, "v1");

    private static bool IsOpenAiV1Full(string[] segments) =>
        segments.Length == 4 &&
        SegmentEquals(segments, 0, "openai") &&
        SegmentEquals(segments, 1, "v1") &&
        SegmentEquals(segments, 2, "chat") &&
        SegmentEquals(segments, 3, "completions");

    private static bool IsModelsBase(string[] segments) =>
        segments.Length == 1 && SegmentEquals(segments, 0, "models");

    private static bool IsModelsFull(string[] segments) =>
        segments.Length == 3 &&
        SegmentEquals(segments, 0, "models") &&
        SegmentEquals(segments, 1, "chat") &&
        SegmentEquals(segments, 2, "completions");

    private static bool IsDeploymentFull(string[] segments) =>
        segments.Length == 5 &&
        SegmentEquals(segments, 0, "openai") &&
        SegmentEquals(segments, 1, "deployments") &&
        SegmentEquals(segments, 3, "chat") &&
        SegmentEquals(segments, 4, "completions");

    private static bool SegmentEquals(string[] segments, int index, string expected) =>
        segments[index].Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static void EnsureNoDeploymentOverride(string? deployment)
    {
        if (deployment is not null)
        {
            throw new ArgumentException(
                "The configured deployment conflicts with the endpoint route.",
                nameof(deployment));
        }
    }

    private static Uri BuildUri(Uri endpoint, string path)
    {
        UriBuilder builder = new(endpoint)
        {
            Path = path,
            Query = endpoint.Query.TrimStart('?'),
            Fragment = string.Empty
        };
        return builder.Uri;
    }

    private static Uri BuildUriWithApiVersionWhenAbsent(
        Uri endpoint,
        string path,
        string apiVersion)
    {
        string query = endpoint.Query.TrimStart('?');
        if (!HasQueryKey(query, "api-version"))
        {
            string parameter = "api-version=" + Uri.EscapeDataString(apiVersion);
            query = string.IsNullOrEmpty(query)
                ? parameter
                : query + "&" + parameter;
        }

        UriBuilder builder = new(endpoint)
        {
            Path = path,
            Query = query,
            Fragment = string.Empty
        };
        return builder.Uri;
    }

    private static bool HasQueryKey(string query, string key)
    {
        if (query.Length == 0)
        {
            return false;
        }

        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int separator = pair.IndexOf('=');
            string encodedName = separator >= 0 ? pair[..separator] : pair;
            string name = Uri.UnescapeDataString(encodedName.Replace("+", " ", StringComparison.Ordinal));
            if (name.Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
