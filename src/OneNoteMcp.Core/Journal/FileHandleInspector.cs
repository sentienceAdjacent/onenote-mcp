using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace OneNoteMcp.Core.Journal;

/// <summary>
/// What <see cref="AttachmentCopies"/> asks of an open file handle (backlog 40 review): the checks run on the handle the
/// bytes are copied from, so a path swapped between the check and the open can't pass. A seam: tests replace it.
/// </summary>
internal interface IFileHandleInspector
{
    /// <summary>The handle's file as the file system names it, after every link and junction, as a plain path (no <c>\\?\</c>); null when unknown.</summary>
    string? FinalPath(SafeFileHandle handle);

    /// <summary>True when the handle's file is itself a reparse point (a link or junction), or when that can't be told.</summary>
    bool IsReparsePoint(SafeFileHandle handle);

    /// <summary>The number of hard links to the handle's file; null when unknown.</summary>
    uint? LinkCount(SafeFileHandle handle);

    /// <summary><see cref="FinalPath"/> of the folder <paramref name="folder"/>, opened for its attributes only; null when it can't be opened.</summary>
    string? FolderFinalPath(string folder);
}

/// <summary>The real file system's answers, from <c>kernel32</c>.</summary>
[SupportedOSPlatform("windows")]
internal sealed class FileHandleInspector : IFileHandleInspector
{
    public static FileHandleInspector Instance { get; } = new();

    public string? FinalPath(SafeFileHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        var buffer = new char[1024];
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var length = NativeMethods.GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
            if (length == 0)
            {
                return null;
            }

            if (length < buffer.Length)
            {
                return Plain(new string(buffer, 0, (int)length));
            }

            buffer = new char[length + 1];
        }

        return null;
    }

    public bool IsReparsePoint(SafeFileHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        return !NativeMethods.GetFileInformationByHandleEx(handle, NativeMethods.FileAttributeTagInfo, out var info, (uint)Marshal.SizeOf<NativeMethods.FileAttributeTagInformation>())
            || (info.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0;
    }

    public uint? LinkCount(SafeFileHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);
        return NativeMethods.GetFileInformationByHandle(handle, out var info) ? info.NumberOfLinks : null;
    }

    public string? FolderFinalPath(string folder)
    {
        if (string.IsNullOrEmpty(folder))
        {
            return null;
        }

        using var handle = NativeMethods.CreateFileW(
            folder,
            NativeMethods.FileReadAttributes,
            (uint)(FileShare.ReadWrite | FileShare.Delete),
            IntPtr.Zero,
            NativeMethods.OpenExisting,
            NativeMethods.FileFlagBackupSemantics,
            IntPtr.Zero);
        return handle.IsInvalid ? null : FinalPath(handle);
    }

    /// <summary><c>\\?\C:\x</c> as <c>C:\x</c>, and <c>\\?\UNC\server\share</c> as <c>\\server\share</c>.</summary>
    internal static string Plain(string path) =>
        path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase) ? @"\\" + path[8..]
        : path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..]
        : path;

    private static class NativeMethods
    {
        internal const int FileAttributeTagInfo = 9;
        internal const uint FileReadAttributes = 0x80;
        internal const uint OpenExisting = 3;
        internal const uint FileFlagBackupSemantics = 0x02000000;

        [StructLayout(LayoutKind.Sequential)]
        internal struct FileAttributeTagInformation
        {
            public uint FileAttributes;
            public uint ReparseTag;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct ByHandleFileInformation
        {
            public uint FileAttributes;
            public uint CreationTimeLow;
            public uint CreationTimeHigh;
            public uint LastAccessTimeLow;
            public uint LastAccessTimeHigh;
            public uint LastWriteTimeLow;
            public uint LastWriteTimeHigh;
            public uint VolumeSerialNumber;
            public uint FileSizeHigh;
            public uint FileSizeLow;
            public uint NumberOfLinks;
            public uint FileIndexHigh;
            public uint FileIndexLow;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint length, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out FileAttributeTagInformation info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation info);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetDiskFreeSpaceExW(string directory, out ulong freeToCaller, out ulong total, out ulong totalFree);
    }

    /// <summary>The free bytes available to this user on the volume holding <paramref name="folder"/> (a UNC path too); null when unknown.</summary>
    public static long? FreeBytes(string folder)
    {
        if (string.IsNullOrEmpty(folder))
        {
            return null;
        }

        var path = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        return NativeMethods.GetDiskFreeSpaceExW(path, out var free, out _, out _) ? (long)Math.Min(free, long.MaxValue) : null;
    }
}
