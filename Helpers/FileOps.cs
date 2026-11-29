using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace PcVerim.Helpers;

public static class FileOps
{
    // Bağlantı (junction/symlink) klasörlerine girmiyoruz; hem çift sayımı hem de yanlışlıkla hedefi silmeyi önler.
    private static EnumerationOptions Recursive => new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        ReturnSpecialDirectories = false
    };

    public static long DirSize(string path, DateTime? cutoffUtc = null, CancellationToken ct = default)
    {
        if (!Directory.Exists(path)) return 0;
        long total = 0;
        try
        {
            var files = new FileSystemEnumerable<(long Len, DateTime Time)>(path,
                (ref FileSystemEntry e) => (e.Length, e.LastWriteTimeUtc.UtcDateTime), Recursive)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory
            };
            foreach (var (len, time) in files)
            {
                ct.ThrowIfCancellationRequested();
                if (cutoffUtc is { } cut && time > cut) continue;
                total += len;
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return total;
    }

    /// <summary>Klasörün içini boşaltır, klasörün kendisini bırakır. Kilitli dosyaları atlar.</summary>
    public static long DeleteContents(string path, DateTime? cutoffUtc = null)
    {
        if (!Directory.Exists(path)) return 0;
        List<(string File, long Len, DateTime Time)> files;
        try
        {
            files = new FileSystemEnumerable<(string, long, DateTime)>(path,
                (ref FileSystemEntry e) => (e.ToFullPath(), e.Length, e.LastWriteTimeUtc.UtcDateTime), Recursive)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory
            }.ToList();
        }
        catch
        {
            return 0;
        }

        long freed = 0;
        foreach (var (file, len, time) in files)
        {
            if (cutoffUtc is { } cut && time > cut) continue;
            try
            {
                var attr = File.GetAttributes(file);
                if ((attr & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, attr & ~FileAttributes.ReadOnly);
                File.Delete(file);
                freed += len;
            }
            catch
            {
                // kullanımda olan dosya, geç
            }
        }
        RemoveEmptyDirs(path);
        return freed;
    }

    /// <summary>Klasörü tamamen ve kalıcı olarak siler.</summary>
    public static long DeleteDirectory(string path)
    {
        long freed = DeleteContents(path);
        try { Directory.Delete(path, true); } catch { }
        return freed;
    }

    private static void RemoveEmptyDirs(string root)
    {
        List<string> dirs;
        try
        {
            dirs = new FileSystemEnumerable<string>(root, (ref FileSystemEntry e) => e.ToFullPath(), Recursive)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) => e.IsDirectory
            }.ToList();
        }
        catch
        {
            return;
        }
        foreach (var d in dirs.OrderByDescending(d => d.Length))
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d);
            }
            catch { }
        }
    }

    public static bool SendToRecycleBin(IEnumerable<string> paths)
    {
        var list = paths.ToList();
        if (list.Count == 0) return true;
        var op = new Native.SHFILEOPSTRUCT
        {
            wFunc = Native.FO_DELETE,
            pFrom = string.Join('\0', list) + '\0',
            // Çöpe sığmayan dosya varsa Windows kalıcı silmeden önce sorar.
            fFlags = (ushort)(Native.FOF_ALLOWUNDO | Native.FOF_NOCONFIRMATION | Native.FOF_SILENT | Native.FOF_WANTNUKEWARNING)
        };
        int result = Native.SHFileOperation(ref op);
        return result == 0 && !op.fAnyOperationsAborted;
    }

    public static long RecycleBinSize()
    {
        var info = new Native.SHQUERYRBINFO { cbSize = Marshal.SizeOf<Native.SHQUERYRBINFO>() };
        return Native.SHQueryRecycleBin(null, ref info) == 0 ? info.i64Size : 0;
    }

    public static void EmptyRecycleBin()
    {
        const uint noConfirm = 0x1, noProgress = 0x2, noSound = 0x4;
        Native.SHEmptyRecycleBin(IntPtr.Zero, null, noConfirm | noProgress | noSound);
    }

    private static readonly Dictionary<Guid, string?> KnownFolders = new();

    public static string? KnownFolder(Guid id)
    {
        lock (KnownFolders)
        {
            if (KnownFolders.TryGetValue(id, out var cached)) return cached;
            string? path = null;
            const uint dontVerify = 0x4000;
            if (Native.SHGetKnownFolderPath(id, dontVerify, IntPtr.Zero, out var ptr) == 0)
            {
                path = Marshal.PtrToStringUni(ptr);
                Marshal.FreeCoTaskMem(ptr);
            }
            KnownFolders[id] = path;
            return path;
        }
    }
}
