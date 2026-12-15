using System.IO.Compression;
using System.Net.Http.Headers;

namespace RHI.Platform.Linux.Network;

/// <summary>
/// #324 (upstream 2.9.6.3 "GitHub's answers now come compressed"): requests to https://api.github.com ask for gzip or Brotli
/// and the answer is unpacked here, before the GitHub API cache reads it. Only the API is asked for compression: release
/// files and other downloads are never touched, so their bytes (and SHA-256 checks) stay exactly as published.
/// </summary>
public sealed class GitHubApiCompressionHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var api = IsGitHubApi(request.RequestUri);
        if (api && request.Headers.AcceptEncoding.Count == 0)
        {
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
            request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("br"));
        }
        var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!api || response.Content is not { } content || content.Headers.ContentEncoding.Count != 1) return response;
        var encoding = content.Headers.ContentEncoding.First().Trim().ToLowerInvariant();
        if (encoding is not ("gzip" or "br" or "deflate")) return response;

        var packed = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        Stream unpacked = encoding switch
        {
            "gzip" => new GZipStream(packed, CompressionMode.Decompress),
            "br" => new BrotliStream(packed, CompressionMode.Decompress),
            _ => new ZLibStream(packed, CompressionMode.Decompress)
        };
        var replacement = new StreamContent(unpacked);
        foreach (var header in content.Headers)
        {
            if (header.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase)
                || header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) continue;
            replacement.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }
        response.Content = replacement; // the unpacking stream owns (and disposes) the network stream
        return response;
    }

    internal static bool IsGitHubApi(Uri? uri)
        => uri is { Scheme: "https" } && uri.Host.Equals("api.github.com", StringComparison.OrdinalIgnoreCase);
}
