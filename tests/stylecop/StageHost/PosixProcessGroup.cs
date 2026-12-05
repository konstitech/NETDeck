using System.ComponentModel;
using System.Runtime.InteropServices;

namespace konstitech.DotNetDeck.StyleCop.StageHost;
internal static partial class PosixProcessGroup
{
    [LibraryImport("libc.so.6", EntryPoint = "setsid", SetLastError = true)]
    private static partial int LinuxSetSession();

    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "setsid", SetLastError = true)]
    private static partial int MacSetSession();

    [LibraryImport("libc.so.6", EntryPoint = "kill", SetLastError = true)]
    private static partial int LinuxKill(int processId, int signal);

    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "kill", SetLastError = true)]
    private static partial int MacKill(int processId, int signal);

    [LibraryImport("libc.so.6", EntryPoint = "getpgid", SetLastError = true)]
    private static partial int LinuxGroup(int processId);

    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "getpgid", SetLastError = true)]
    private static partial int MacGroup(int processId);

    [LibraryImport("libc.so.6", EntryPoint = "close", SetLastError = true)]
    private static partial int LinuxClose(int descriptor);

    [LibraryImport("/usr/lib/libSystem.B.dylib", EntryPoint = "close", SetLastError = true)]
    private static partial int MacClose(int descriptor);

    internal static int CreateSession()
    {
        var group = OperatingSystem.IsLinux() ? LinuxSetSession() : MacSetSession();
        return group > 0 ? group : throw new Win32Exception(Marshal.GetLastPInvokeError(), "setsid failed");
    }

    internal static void KillGroup(int groupId)
    {
        if (groupId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(groupId));
        }

        var result = OperatingSystem.IsLinux() ? LinuxKill(-groupId, 9) : MacKill(-groupId, 9);
        if (result != 0 && Marshal.GetLastPInvokeError() != 3)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "kill process group failed");
        }
    }

    internal static bool IsGroupMember(int processId, int groupId)
    {
        var actual = OperatingSystem.IsLinux() ? LinuxGroup(processId) : MacGroup(processId);
        if (actual < 0 && Marshal.GetLastPInvokeError() != 3)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "getpgid failed");
        }

        return actual == groupId;
    }

    internal static void CloseOutputDescriptors()
    {
        var root = OperatingSystem.IsLinux() ? "/proc/self/fd" : "/dev/fd";
        var stdout = new FileInfo(Path.Combine(root, "1")).LinkTarget;
        var stderr = new FileInfo(Path.Combine(root, "2")).LinkTarget;
        Console.Out.Close();
        Console.Error.Close();
        foreach (var descriptorPath in Directory.EnumerateFiles(root))
        {
            if (!int.TryParse(Path.GetFileName(descriptorPath), out var descriptor) || descriptor < 1)
            {
                continue;
            }

            var target = new FileInfo(descriptorPath).LinkTarget;
            if (target == stdout || target == stderr)
            {
                _ = OperatingSystem.IsLinux() ? LinuxClose(descriptor) : MacClose(descriptor);
            }
        }
    }
}
