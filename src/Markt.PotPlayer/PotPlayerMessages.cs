namespace Markt.PotPlayer;

/// <summary>
/// PotPlayer's private WM_USER (0x0400) query protocol. NOT officially documented by Kakao/Daum;
/// values come from PotPlayer's own header snippet circulated in the AHK community and match
/// ld3l/PotPlayerControl and HijasT/potrakt (20482/20484/20486 decimal).
/// Phase 1 acceptance test: verify each against the installed PotPlayer build.
/// </summary>
internal static class PotPlayerMessages
{
    public const uint WM_USER = 0x0400;
    public const nint GetTotalTime = 0x5002;    // ms
    public const nint GetCurrentTime = 0x5004;  // ms
    public const nint GetPlayStatus = 0x5006;   // -1 stopped, 1 paused, 2 running

    public static readonly string[] WindowClasses = { "PotPlayer64", "PotPlayer" };
}
