using System.Net;
using System.Net.Sockets;
using System.Text;
using LiberCode.Core.Preview;
using Xunit;

namespace LiberCode.Core.Tests;

public sealed class LocalWebPreviewTests
{
    [Fact]
    public async Task ExactLoopbackProofLoadsInertHtmlAndRejectsReplacementListener()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        // This fixture deliberately rebinds the same port with a different socket
        // inode. The completed HTTP connection may still be in TIME_WAIT on Linux.
        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var root = Assert.IsType<PreviewTerminalOwner>(LocalPreviewPorts.Pin(Environment.ProcessId));
        var checkout = Environment.CurrentDirectory;
        var proof = Assert.Single(LocalPreviewPorts.Discover(root, checkout), row => row.Port == port);
        Assert.Empty(LocalPreviewPorts.Discover(root with { StartTicks = root.StartTicks + 1 }, checkout));
        Assert.True(LocalPreviewPorts.IsCurrent(proof));
        Assert.Equal(LocalWebPreviewStatus.Unverified, (await LocalWebPreview.ReadAsync($"http://192.0.2.1:{port}", proof, deadline.Token)).Status);
        Assert.Equal(LocalWebPreviewStatus.Unverified, (await LocalWebPreview.ReadAsync($"http://localhost:{port}/", DifferentPort(proof), deadline.Token)).Status);
        Assert.False(listener.Pending());

        var body = "<h1>Owned &amp; verified</h1><script>secret()</script><p>Preview</p><iframe src=\"/second\">untrusted frame</iframe>";
        var response = RespondAsync(listener, "200 OK", "text/html; charset=utf-8", body, deadline.Token);
        var page = await LocalWebPreview.ReadAsync($"http://localhost:{port}/fixture?q=1#ignore", proof, deadline.Token);
        var observed = await response;
        Assert.Equal(LocalWebPreviewStatus.Ready, page.Status);
        Assert.Equal("Owned & verified\n\nPreview", page.Text);
        Assert.StartsWith("GET /fixture?q=1 HTTP/1.1", observed);
        Assert.DoesNotContain("Authorization", observed, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Cookie", observed, StringComparison.OrdinalIgnoreCase);
        Assert.False(listener.Pending());

        listener.Stop();
        using var replacement = new TcpListener(IPAddress.Loopback, port);
        replacement.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        replacement.Start();
        Assert.False(LocalPreviewPorts.IsCurrent(proof));
        Assert.Equal(LocalWebPreviewStatus.Disconnected, (await LocalWebPreview.ReadAsync(proof.Url, proof, deadline.Token)).Status);
        Assert.False(replacement.Pending());

        static LocalPreviewPort DifferentPort(LocalPreviewPort value) =>
            new(value.Root, value.Process, value.Checkout, value.Address, value.Port == 65535 ? 65534 : value.Port + 1, value.Inode);
    }

    [Theory]
    [InlineData("302 Found", "text/html", "redirect", LocalWebPreviewStatus.RedirectBlocked)]
    [InlineData("200 OK", "application/pdf", "%PDF-1.7", LocalWebPreviewStatus.UnsupportedMedia)]
    [InlineData("200 OK", "image/png", "not really a png", LocalWebPreviewStatus.InvalidContent)]
    [InlineData("200 OK", "text/plain", "oversized", LocalWebPreviewStatus.TooLarge)]
    public async Task RejectsRedirectsPdfDamagedAndOversizedContentWithoutASecondRequest(string status, string media,
        string body, LocalWebPreviewStatus expected)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var owner = Assert.IsType<PreviewTerminalOwner>(LocalPreviewPorts.Pin(Environment.ProcessId));
        var proof = Assert.Single(LocalPreviewPorts.Discover(owner, Environment.CurrentDirectory), row => row.Port == port);
        var response = RespondAsync(listener, status, media, body, deadline.Token,
            expected == LocalWebPreviewStatus.TooLarge ? LocalWebPreview.MaximumTextBytes + 1 : null);
        Assert.Equal(expected, (await LocalWebPreview.ReadAsync(proof.Url, proof, deadline.Token)).Status);
        Assert.StartsWith("GET /", await response);
        Assert.False(listener.Pending());
    }

    [Theory]
    [InlineData("""<meta charset="utf-8"><meta data-if="a<b>c" name="viewport"><p>hi</p>""", "hi")]
    [InlineData("""<!doctype html><html><head><style>:root{--background:red}</style></head><body><p>x</p></body></html>""", "x")]
    [InlineData("""<template><template>nested</template>hidden sibling</template><p>survives</p>""", "survives")]
    [InlineData("""<svg><svg><title>hidden-title</title></svg><title>hidden sibling</title></svg><p>survives</p>""", "survives")]
    [InlineData("""<style>PRIVATE_TEXT </style-marker> still-hidden </style><p>visible</p>""", "visible")]
    [InlineData("""<div data-note="x > marker">2 &lt; 3 and 4 < 5</div>""", "2 < 3 and 4 < 5")]
    [InlineData("""<p>Before</p><template>never displayed""", "Before")]
    [InlineData("""<p>Plain text: &lt;a href="/secondary"&gt;example&lt;/a&gt;</p>""", """Plain text: <a href="/secondary">example</a>""")]
    public async Task PassiveSnapshotKeepsOnlyUsefulTextAndNeverRequestsEmbeddedResources(string body, string expected)
    {
        if (!OperatingSystem.IsLinux()) return;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var owner = Assert.IsType<PreviewTerminalOwner>(LocalPreviewPorts.Pin(Environment.ProcessId));
        var proof = Assert.Single(LocalPreviewPorts.Discover(owner, Environment.CurrentDirectory), row => row.Port == port);
        var response = RespondAsync(listener, "200 OK", "text/html; charset=utf-8", body, deadline.Token);
        var result = await LocalWebPreview.ReadAsync(proof.Url, proof, deadline.Token);
        Assert.Equal(LocalWebPreviewStatus.Ready, result.Status);
        Assert.Equal(expected, result.Text);
        Assert.Null(result.Raster);
        Assert.StartsWith("GET /", await response);
        Assert.False(listener.Pending());
    }

    [Fact]
    public void APreviewBoundaryNeverSplitsASupplementaryUnicodeCharacter()
    {
        var prefix = new string('a', 16 * 1024 - 1);
        Assert.Equal(prefix + "…", InertPreviewText.Extract(prefix + "😀", html: false));
        Assert.Equal(prefix + "…", InertPreviewText.Extract("<p>" + prefix + "b😀</p>", html: true));
        Assert.Equal(prefix[..^1] + "…", InertPreviewText.Extract(prefix[..^1] + "😀z", html: false));
        Assert.Equal(prefix + "b", InertPreviewText.Extract(prefix + "b\r\n", html: false));
        Assert.Equal("Visible😀", InertPreviewText.Extract("Visible&#x1F600;", html: true));
        Assert.Equal("Visible", InertPreviewText.Extract("Visi\u202Eble", html: false));
    }

    [Fact]
    public void WildcardOrNonLoopbackNeverQualifies()
    {
        var v4 = BitConverter.IsLittleEndian ? "0100007F:115C" : "7F000001:115C";
        var v6 = BitConverter.IsLittleEndian ? "00000000000000000000000001000000:115C" : "00000000000000000000000000000001:115C";
        Assert.True(LocalPreviewPorts.TryParseLocalListener(v4, out var ipv4));
        Assert.Equal(new(IPAddress.Loopback, 4444), ipv4);
        Assert.True(LocalPreviewPorts.TryParseLocalListener(v6, out var ipv6));
        Assert.Equal(new(IPAddress.IPv6Loopback, 4444), ipv6);
        Assert.False(LocalPreviewPorts.TryParseLocalListener("00000000:115C", out _));
        Assert.False(LocalPreviewPorts.TryParseLocalListener("00000000000000000000000000000000:115C", out _));
        Assert.False(LocalPreviewPorts.TryParseLocalListener("AA00A8C0:115C", out _));
    }

    private static async Task<string> RespondAsync(TcpListener listener, string status, string media, string body,
        CancellationToken token, int? declaredLength = null)
    {
        using var connection = await listener.AcceptTcpClientAsync(token);
        await using var stream = connection.GetStream();
        using var reader = new StreamReader(stream, leaveOpen: true);
        var headers = new StringBuilder();
        while (await reader.ReadLineAsync(token) is { Length: > 0 } line) headers.AppendLine(line);
        var bytes = Encoding.UTF8.GetBytes(body);
        var redirect = status.StartsWith("302", StringComparison.Ordinal) ? "Location: /never-request\r\n" : "";
        var wire = $"HTTP/1.1 {status}\r\nContent-Type: {media}\r\nContent-Length: {declaredLength ?? bytes.Length}\r\nConnection: close\r\n{redirect}\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(wire), token);
        if (declaredLength is null) await stream.WriteAsync(bytes, token);
        return headers.ToString();
    }
}
