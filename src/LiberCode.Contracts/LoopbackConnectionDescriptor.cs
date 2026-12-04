using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;

namespace LiberCode.Contracts;

/// <summary>
/// Validated address and port for the loopback-only default. This descriptor
/// does not listen, connect, resolve hostnames or grant authentication.
/// </summary>
public sealed class LoopbackConnectionDescriptor
{
    public string Host { get; }
    public int Port { get; }

    /// <summary>Fixed numeric address; localhost never needs DNS resolution.</summary>
    public string AddressLiteral { get; }

    /// <summary>Canonical numeric address and port, with brackets for IPv6.</summary>
    public string Authority => (AddressLiteral == "::1" ? "[::1]:" : "127.0.0.1:") +
        Port.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Writes the optional description as canonical compact UTF-8 JSON.
    /// This is metadata only, with no endpoint discovery or authentication state.
    /// </summary>
    public static byte[] SerializeUtf8(LoopbackConnectionDescriptor? descriptor)
    {
        if (descriptor is null) return "null"u8.ToArray();

        var buffer = new ArrayBufferWriter<byte>(64);
        using var writer = new Utf8JsonWriter(buffer);
        writer.WriteStartObject();
        writer.WriteString("host", descriptor.Host);
        writer.WriteNumber("port", descriptor.Port);
        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    private LoopbackConnectionDescriptor(string host, string addressLiteral, int port)
    {
        Host = host;
        AddressLiteral = addressLiteral;
        Port = port;
    }

    /// <summary>
    /// Only the explicit fixed literals and ASCII localhost are accepted.
    /// Hosts must not contain a scheme, port, scope, path, or surrounding whitespace.
    /// </summary>
    public static bool TryCreate(string? host, int port, [NotNullWhen(true)] out LoopbackConnectionDescriptor? descriptor)
    {
        descriptor = null;
        if (port is < 1 or > 65_535) return false;

        if (host == "127.0.0.1") descriptor = new("127.0.0.1", "127.0.0.1", port);
        else if (host is "::1" or "[::1]") descriptor = new("::1", "::1", port);
        else if (host is { Length: 9 } && host.All(char.IsAscii) &&
            host.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            descriptor = new("localhost", "127.0.0.1", port);

        return descriptor is not null;
    }
}
