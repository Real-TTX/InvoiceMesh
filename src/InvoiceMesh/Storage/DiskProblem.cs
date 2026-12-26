namespace InvoiceMesh.Storage;

/// <summary>Why a disk does not take a file, from the number the operating system gives: its text is English and names paths.</summary>
public static class DiskProblem
{
    private static int Code(IOException ex) => ex.HResult & 0xFFFF;

    /// <summary>No room left, or none for this user (ENOSPC, EDQUOT; on Windows ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL).</summary>
    public static bool IsFull(IOException ex) => OperatingSystem.IsWindows() ? Code(ex) is 112 or 39 : Code(ex) is 28 or 122;

    /// <summary>The disk can only be read (EROFS; on Windows ERROR_WRITE_PROTECT).</summary>
    public static bool IsReadOnly(IOException ex) => Code(ex) == (OperatingSystem.IsWindows() ? 19 : 30);
}
