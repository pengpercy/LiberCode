using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace LiberCode.Core.Updates;

/// <summary>An advisory cache receipt, never proof of a successful install or authorization to restart.</summary>
public static class InstallAttemptNotice
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private const int MaximumMarkerSize = 128;
    internal const string ReceiptSuffix = ".install-attempt";

    public static TimeSpan? Remaining(string verifiedPackage, string? digest, DateTimeOffset now)
    {
        if (!Path.IsPathFullyQualified(verifiedPackage) || !UpdateService.TryReadSha256(digest, out var expected) ||
            !HasPackageFile(verifiedPackage))
            return null;
        try
        {
            var marker = new FileInfo(Marker(verifiedPackage));
            if (!marker.Exists || marker.LinkTarget is not null || marker.Length is <= 0 or > MaximumMarkerSize)
                return null;
            using var stream = marker.OpenRead();
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, MaximumMarkerSize);
            Span<char> record = stackalloc char[MaximumMarkerSize + 1];
            int count = reader.ReadBlock(record);
            if (count is <= 0 or > MaximumMarkerSize) return null;
            var newline = record[..count].IndexOf('\n');
            if (newline is < 1 or > 20 ||
                !long.TryParse(record[..newline], NumberStyles.None, CultureInfo.InvariantCulture, out long unix) ||
                unix < 0 || unix > DateTimeOffset.MaxValue.ToUnixTimeSeconds() ||
                record[count - 1] != '\n' ||
                count != newline + 66 ||
                !UpdateService.TryReadSha256("sha256:" + record.Slice(newline + 1, 64).ToString(), out var observed) ||
                !CryptographicOperations.FixedTimeEquals(expected, observed)) return null;

            var elapsed = now - DateTimeOffset.FromUnixTimeSeconds(unix);
            return elapsed >= TimeSpan.Zero && elapsed < Lifetime ? Lifetime - elapsed : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void Remember(string verifiedPackage, string? digest, DateTimeOffset now)
    {
        if (!Path.IsPathFullyQualified(verifiedPackage) || !UpdateService.TryReadSha256(digest, out var bytes) ||
            !HasPackageFile(verifiedPackage)) return;
        var marker = Marker(verifiedPackage);
        var temporary = marker + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var contents = FormattableString.Invariant($"{now.ToUnixTimeSeconds()}\n{Convert.ToHexString(bytes)}\n");
                file.Write(Encoding.ASCII.GetBytes(contents));
            }
            File.Move(temporary, marker, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool HasPackageFile(string package)
    {
        try
        {
            // A receipt is only an advisory hint for an existing package.
            // Verification and permission to install stay with the caller.
            return (File.GetAttributes(package) &
                (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device)) == 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private static string Marker(string package) => package + ReceiptSuffix;
}
