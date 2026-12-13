using System.Runtime.InteropServices;
using System.Security.Principal;

namespace PitStop.Core.Native;

/// <summary>Was PitStop itself opened with "Run as administrator"? Then whatever it starts would get those rights too.</summary>
public static unsafe class Elevation
{
    const int TokenElevationType = 18, NoSplit = 1;

    [DllImport("advapi32.dll", SetLastError = true)]
    static extern bool GetTokenInformation(SafeHandle token, int infoClass, int* info, int length, out int needed);

    public static bool StartedAsAdmin => Decide(Environment.IsPrivilegedProcess, Kind());

    /// <summary>
    /// With Windows' admin prompts switched off (or on the built-in Administrator account) every program has admin rights and
    /// "open it normally" changes nothing, so that doesn't count. An unknown answer (0) does.
    /// </summary>
    internal static bool Decide(bool hasAdminRights, int kind) => hasAdminRights && kind != NoSplit;

    /// <summary>1 = this account has only one set of rights, 2 = the admin half, 3 = the normal half, 0 = Windows didn't say.</summary>
    internal static int Kind()
    {
        try
        {
            using var me = WindowsIdentity.GetCurrent();
            int kind = 0;
            return GetTokenInformation(me.AccessToken, TokenElevationType, &kind, sizeof(int), out _) ? kind : 0;
        }
        catch { return 0; }
    }
}
