using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;

namespace LiberCode.Core.Preview;

public enum LocalWebPreviewStatus
{
    Ready, Unverified, Disconnected, RedirectBlocked, HttpFailure, UnsupportedMedia, TooLarge, InvalidContent, Timeout
}

public sealed record LocalWebPreviewResult(LocalWebPreviewStatus Status, string? Text = null, byte[]? Raster = null);

/// <summary>
/// Renders a bounded, inert response from a pinned local terminal port. No DNS, proxy,
/// cookies, credential forwarding, redirect following, scripts or secondary resource requests.
/// </summary>
public static class LocalWebPreview
{
    public const int MaximumTextBytes = 256 * 1024;
    public const int MaximumRasterBytes = 5 * 1024 * 1024;

    public static async Task<LocalWebPreviewResult> ReadAsync(string address, LocalPreviewPort proof,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (PreviewAddressPolicy.Normalize(address) is not { IsAccepted: true, Address: { } normalized } ||
            !Uri.TryCreate(normalized, UriKind.Absolute, out var target) || !proof.Matches(target))
            return new(LocalWebPreviewStatus.Unverified);
        if (!LocalPreviewPorts.IsCurrent(proof, token)) return new(LocalWebPreviewStatus.Disconnected);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        var ct = deadline.Token;
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            AutomaticDecompression = DecompressionMethods.None,
            PooledConnectionLifetime = TimeSpan.Zero, MaxResponseHeadersLength = 16,
            ConnectCallback = async (context, cancellation) =>
            {
                if (context.DnsEndPoint.Port != proof.Port || !LocalPreviewPorts.IsCurrent(proof, cancellation))
                    throw new IOException("Local preview owner unavailable.");
                var socket = new Socket(proof.Address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(proof.Address, proof.Port), cancellation).ConfigureAwait(false);
                    if (!LocalPreviewPorts.IsCurrent(proof, cancellation))
                        throw new IOException("Local preview owner changed.");
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch { socket.Dispose(); throw; }
            }
        };
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Headers.ConnectionClose = true;
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/html"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/plain"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/*"));
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!LocalPreviewPorts.IsCurrent(proof, ct)) return new(LocalWebPreviewStatus.Disconnected);
            if ((int)response.StatusCode is >= 300 and < 400) return new(LocalWebPreviewStatus.RedirectBlocked);
            if (!response.IsSuccessStatusCode) return new(LocalWebPreviewStatus.HttpFailure);
            var media = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant();
            var raster = media is "image/png" or "image/jpeg" or "image/gif" or "image/webp";
            if (media is not ("text/html" or "text/plain") && !raster ||
                response.Content.Headers.ContentEncoding.Any(value => !value.Equals("identity", StringComparison.OrdinalIgnoreCase)))
                return new(LocalWebPreviewStatus.UnsupportedMedia);
            var maximum = raster ? MaximumRasterBytes : MaximumTextBytes;
            if (response.Content.Headers.ContentLength > maximum) return new(LocalWebPreviewStatus.TooLarge);

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var data = new MemoryStream();
            var buffer = new byte[16 * 1024];
            while (await stream.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false) is > 0 and var count)
            {
                if (data.Length + count > maximum) return new(LocalWebPreviewStatus.TooLarge);
                data.Write(buffer, 0, count);
            }
            if (!LocalPreviewPorts.IsCurrent(proof, ct)) return new(LocalWebPreviewStatus.Disconnected);
            var bytes = data.ToArray();
            if (raster)
                return LocalMediaPreviewPolicy.Inspect(bytes, media).Error == LocalMediaPreviewError.None
                    ? new(LocalWebPreviewStatus.Ready, Raster: bytes)
                    : new(LocalWebPreviewStatus.InvalidContent);
            var charset = response.Content.Headers.ContentType?.CharSet?.Trim('"');
            if (charset is not null && !charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase) &&
                !charset.Equals("us-ascii", StringComparison.OrdinalIgnoreCase))
                return new(LocalWebPreviewStatus.UnsupportedMedia);
            var text = new UTF8Encoding(false, true).GetString(bytes);
            return new(LocalWebPreviewStatus.Ready, InertPreviewText.Extract(text, html: media == "text/html"));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return new(LocalWebPreviewStatus.Timeout); }
        catch (DecoderFallbackException) { return new(LocalWebPreviewStatus.InvalidContent); }
        catch (Exception error) when (error is HttpRequestException or IOException or SocketException)
        {
            return new(LocalPreviewPorts.IsCurrent(proof, token) ? LocalWebPreviewStatus.HttpFailure : LocalWebPreviewStatus.Disconnected);
        }
    }

}
