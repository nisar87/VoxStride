using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using VoxStride.Core.Files;

namespace VoxStride.Windows;

/// <summary>Known folders via SHGetKnownFolderPath (handles OneDrive/redirected Desktop and Documents).</summary>
public sealed class WindowsKnownFolders : IKnownFolders
{
    private static readonly Guid Desktop = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
    private static readonly Guid Documents = new("FDD39AD0-238F-46AF-ADB4-6C85480369C7");
    private static readonly Guid Downloads = new("374DE290-123F-4565-9164-39C4925E467B");
    private static readonly Guid Pictures = new("33E28130-4E1E-4676-835A-98395C3BC3BB");
    private static readonly Guid Music = new("4BD8D571-6D19-48D3-BE97-422220080E43");
    private static readonly Guid Videos = new("18989B1D-99B5-455B-841C-AB7C74E4DDFC");

    public string? Resolve(KnownFolder folder) => folder switch
    {
        KnownFolder.Desktop => Get(Desktop),
        KnownFolder.Documents => Get(Documents),
        KnownFolder.Downloads => Get(Downloads),
        KnownFolder.Pictures => Get(Pictures),
        KnownFolder.Music => Get(Music),
        KnownFolder.Videos => Get(Videos),
        KnownFolder.Temp => Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\'),
        _ => null,
    };

    private static string? Get(Guid id)
    {
        var hr = Native.SHGetKnownFolderPath(id, 0, 0, out var p);
        try { return hr == 0 ? Marshal.PtrToStringUni(p) : null; }
        finally { if (p != 0) Native.CoTaskMemFree(p); }
    }
}

/// <summary>API keys in Windows Credential Manager (per-user, DPAPI-protected by Windows). Never logged.</summary>
public sealed class CredentialSecretStore(string prefix = "VoxStride/")
{
    public void Save(string name, string secret)
    {
        var target = prefix + name;
        var blob = Encoding.Unicode.GetBytes(secret);
        var targetPtr = Marshal.StringToCoTaskMemUni(target);
        var userPtr = Marshal.StringToCoTaskMemUni(Environment.UserName);
        var blobPtr = Marshal.AllocCoTaskMem(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, blobPtr, blob.Length);
            var cred = new Native.CREDENTIAL
            {
                Type = Native.CRED_TYPE_GENERIC, TargetName = targetPtr, CredentialBlobSize = (uint)blob.Length,
                CredentialBlob = blobPtr, Persist = Native.CRED_PERSIST_LOCAL_MACHINE, UserName = userPtr,
            };
            if (!Native.CredWrite(ref cred, 0)) throw new InvalidOperationException("Could not save the key to Windows Credential Manager (error " + Marshal.GetLastWin32Error() + ").");
        }
        finally
        {
            Array.Clear(blob);
            for (var i = 0; i < blob.Length; i++) Marshal.WriteByte(blobPtr, i, 0);
            Marshal.FreeCoTaskMem(blobPtr); Marshal.FreeCoTaskMem(targetPtr); Marshal.FreeCoTaskMem(userPtr);
        }
    }

    public string? Load(string name)
    {
        if (!Native.CredRead(prefix + name, Native.CRED_TYPE_GENERIC, 0, out var p)) return null;
        try
        {
            var cred = Marshal.PtrToStructure<Native.CREDENTIAL>(p);
            if (cred.CredentialBlobSize == 0) return null;
            var bytes = new byte[cred.CredentialBlobSize];
            Marshal.Copy(cred.CredentialBlob, bytes, 0, bytes.Length);
            var s = Encoding.Unicode.GetString(bytes);
            Array.Clear(bytes);
            return s;
        }
        finally { Native.CredFree(p); }
    }

    public bool Delete(string name) => Native.CredDelete(prefix + name, Native.CRED_TYPE_GENERIC, 0);
}

/// <summary>
/// Removes files permanently or via the Recycle Bin (SHFileOperation with FOF_ALLOWUNDO), without UI in the normal case.
/// Recycling must never turn into a silent permanent delete (review U6-3): Windows deletes permanently when an item is
/// bigger than the drive's Recycle Bin, when the drive has no Recycle Bin (removable, network) or when the user turned
/// the bin off. Those items are refused before anything happens (<see cref="RecycleRefusedException"/>), and
/// FOF_WANTNUKEWARNING stays set as a backstop, so if Windows still decides to delete permanently it asks the user
/// instead of doing it silently. Used by files_recycle, cleanup_apply_temp (recycle mode) and pc_cleanup_apply.
/// </summary>
public sealed class WindowsFileRemover : IFileRemover
{
    private readonly VoxStride.Windows.ReadOnlyRegistry _registry = new();

    public bool SupportsRecycle => true;

    public bool CanRecycle(string path, long length, out string reason)
    {
        reason = "";
        string? root;
        try { root = Path.GetPathRoot(Path.GetFullPath(path)); } catch (Exception) { root = null; }
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) { reason = "it is on a network location without a Recycle Bin"; return false; }
        DriveInfo drive;
        try { drive = new DriveInfo(root); if (!drive.IsReady) { reason = "its drive isn't ready"; return false; } }
        catch (Exception) { reason = "its drive couldn't be read"; return false; }
        if (drive.DriveType != DriveType.Fixed) { reason = "its drive has no Recycle Bin"; return false; }
        var (nuke, capacity) = BinSettings(root, drive.TotalSize);
        if (nuke) { reason = "the Recycle Bin is turned off for that drive"; return false; }
        if (length > capacity) { reason = "it is bigger than the Recycle Bin on that drive"; return false; }
        return true;
    }

    /// <summary>Per-volume Recycle Bin settings (HKCU ...\BitBucket\Volume\{guid}: NukeOnDelete, MaxCapacity in MB).
    /// Unknown capacity is taken as 5 % of the drive, below Windows' default, so the estimate errs on refusing.</summary>
    private (bool Nuke, long CapacityBytes) BinSettings(string root, long driveBytes)
    {
        var fallback = driveBytes / 20;
        var sb = new StringBuilder(64);
        if (!WindowsPathNative.GetVolumeNameForVolumeMountPoint(root.EndsWith('\\') ? root : root + "\\", sb, sb.Capacity)) return (false, fallback);
        var vol = sb.ToString();
        var open = vol.IndexOf('{'); var close = vol.IndexOf('}');
        if (open < 0 || close < open) return (false, fallback);
        var v = _registry.Values(Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryView.Default, ReadOnlyRegistry.BitBucketKey + @"\Volume\" + vol[open..(close + 1)]);
        var nuke = v.TryGetValue("NukeOnDelete", out var n) && n is int ni && ni != 0;
        var cap = v.TryGetValue("MaxCapacity", out var c) && c is int mb && mb > 0 ? mb * 1024L * 1024L : fallback;
        return (nuke, cap);
    }

    public void Remove(string path, bool recycle)
    {
        if (!recycle) { File.Delete(path); return; }
        var length = File.Exists(path) ? new FileInfo(path).Length : DirectorySize(path);
        if (!CanRecycle(path, length, out var why)) throw new RecycleRefusedException($"Left in place: {why}, so it would be deleted permanently.");
        var op = new Native.SHFILEOPSTRUCT
        {
            wFunc = Native.FO_DELETE,
            pFrom = path + "\0\0",
            fFlags = (ushort)(Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMATION | Native.FOF_SILENT | Native.FOF_NOERRORUI | Native.FOF_WANTNUKEWARNING),
        };
        var rc = Native.SHFileOperation(ref op);
        if (rc != 0 || op.fAnyOperationsAborted) throw new IOException($"Recycle Bin operation failed (0x{rc:X}).");
    }

    /// <summary>Bounded size of a folder tree (links not followed); past the cap the nuke-warning backstop applies.</summary>
    private static long DirectorySize(string path)
    {
        long total = 0; var n = 0;
        try
        {
            foreach (var f in new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                total += f.Length;
                if (++n > 50_000) break;
            }
        }
        catch (Exception) { }
        return total;
    }
}

internal static class WindowsPathNative
{
    [DllImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetVolumeNameForVolumeMountPoint(string mountPoint, StringBuilder volumeName, int length);

    [DllImport("kernel32.dll", EntryPoint = "GetLongPathNameW", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int GetLongPathName(string shortPath, StringBuilder longPath, int length);

    [DllImport("msi.dll", EntryPoint = "MsiGetProductInfoW", CharSet = CharSet.Unicode)]
    public static extern uint MsiGetProductInfo(string product, string property, StringBuilder? value, ref int length);
}
