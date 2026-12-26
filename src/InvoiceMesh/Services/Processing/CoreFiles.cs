using System.Runtime.InteropServices;

namespace InvoiceMesh.Services.Processing;

/// <summary>
/// A program that ends hard leaves an image of its memory on the disk where the system is set up that way: a hundred megabytes with the text of the invoice in it, for every file that ends the
/// reader. Nobody looks at them here, so there are none: the limit holds for this process and for every one it starts.
/// </summary>
public static class CoreFiles
{
    private const int CoreSize = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct Limit
    {
        public nuint Current;
        public nuint Highest;
    }

    [DllImport("libc", EntryPoint = "setrlimit")]
    private static extern int SetLimit(int resource, in Limit limit);

    public static void Prevent()
    {
        if (OperatingSystem.IsLinux())
        {
            _ = SetLimit(CoreSize, new Limit());
        }
    }
}
