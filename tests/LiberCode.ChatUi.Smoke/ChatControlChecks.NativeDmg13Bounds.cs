namespace LiberCode.ChatUi.Smoke;

internal static partial class ChatControlChecks
{
    internal static void NativeDmg13Bounds()
    {
        var bytes = System.Convert.FromBase64String(FrozenNativeDiskImage13Base64);
        NativeDmgOuterBounds13(bytes);
        NativeDiskImageUdif13Bounds(bytes);
        NativeDmgHfsBounds13(bytes);
        System.Console.WriteLine("Native DMG 13 bounded direct guards accepted: exact frozen input only, all public outer, decoder and nested catalog boundaries passed without mounting, extracting, or following links.");
    }
}
