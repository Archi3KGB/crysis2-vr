internal static unsafe partial class Program
{
    private const int RetrySingleMenu = 73, StopRenderer = 74;
    private static int endFailureCode;
    private enum SessionDecision { Reconnect, SingleMenu, Stop }

    private static int ClassifyEndFailure(int result, bool pimax, bool menu, bool single)
    {
        if (result == -2 && pimax && menu && !single) return RetrySingleMenu;
        // Runtime failure, layer invalid, layer limit exceeded. Session/instance
        // loss still follows the normal headset reconnect path.
        return result is -2 or -23 or -24 ? StopRenderer : 0;
    }

    private static SessionDecision NextSession(int code, bool fallback, int failures)
    {
        if (code == RetrySingleMenu && !fallback) return SessionDecision.SingleMenu;
        if (code is RetrySingleMenu or StopRenderer || failures >= 3 || (fallback && code != 0))
            return SessionDecision.Stop;
        return SessionDecision.Reconnect;
    }

    private static int CheckPimax()
    {
        if (!Environment.Is64BitProcess || sizeof(Quad) != 112 || sizeof(ProjectionView) != 96 ||
            sizeof(XrSystemProperties) != 304 || sizeof(RuntimeProperties) != 152 ||
            !IsPimax("Pimax OpenXR") || IsPimax("SteamVR/OpenXR") || IsPimax("VirtualDesktopXR") ||
            IsPimax("VDXR") || ImageUsage != 0x10)
            throw new InvalidOperationException("x64 layout or runtime isolation failed.");
        UpgradesOverlay.CheckRaster132();
        nativePimax = true;
        if (ImageUsage != 0x11 ||
            NextSession(ClassifyEndFailure(-2, true, true, false), false, 1) != SessionDecision.SingleMenu ||
            NextSession(ClassifyEndFailure(-2, true, true, true), true, 2) != SessionDecision.Stop ||
            NextSession(ClassifyEndFailure(-2, true, false, false), false, 1) != SessionDecision.Stop ||
            NextSession(ClassifyEndFailure(-2, false, true, false), false, 1) != SessionDecision.Stop ||
            NextSession(RetrySingleMenu, true, 2) != SessionDecision.Stop ||
            NextSession(1, false, 3) != SessionDecision.Stop ||
            NextSession(0, false, 0) != SessionDecision.Reconnect)
            throw new InvalidOperationException("Pimax recovery policy failed.");
        Console.WriteLine("PASS x64 OpenXR layouts, Pimax isolation, image usage, one fallback session, bounded failures.");
        return 0;
    }
}
