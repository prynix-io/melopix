using System.Runtime.InteropServices;

namespace MeloPix.Services;

/// <summary>Stops the PC from going to sleep. Both calls have to come from the same thread.</summary>
internal static class KeepAwake
{
    private const uint Continuous = 0x80000000, SystemRequired = 1;

    public static void On() => SetThreadExecutionState(Continuous | SystemRequired);
    public static void Off() => SetThreadExecutionState(Continuous);

    [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint state);
}
