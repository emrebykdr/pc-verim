using System.Collections.Concurrent;
using System.IO.Enumeration;

namespace PcVerim.Services;

public sealed class DirNode(string name, string path, DirNode? parent)
{
    public string Name { get; } = name;
    public string Path { get; } = path;
    public DirNode? Parent { get; } = parent;
    public long Size { get; set; }
    public long FilesSize { get; set; }
    public int FileCount { get; set; }
    public List<DirNode> Children { get; } = new();
}

public sealed record BigFile(string Path, long Size, DateTime Modified)
{
    public string Name => System.IO.Path.GetFileName(Path);
    public string Folder => System.IO.Path.GetDirectoryName(Path) ?? "";
}

/// <summary>Bir klasörün tamamını bir kez tarar; klasör ağacını ve büyük dosyaları bellekte tutar.</summary>
public sealed class DiskScanner
{
    public const long BigFileThreshold = 50L * 1024 * 1024;

    private readonly ConcurrentBag<BigFile> _bigFiles = new();
    private int _dirs;

    public int DirsScanned => Volatile.Read(ref _dirs);
    public IReadOnlyCollection<BigFile> BigFiles => _bigFiles;

    private readonly record struct Entry(bool IsDir, long Length, string? FullPath, DateTime Modified);

    public DirNode Scan(string root, CancellationToken ct)
    {
        var name = System.IO.Path.GetFileName(root.TrimEnd('\\'));
        var node = new DirNode(string.IsNullOrEmpty(name) ? root : name, root, null);
        ScanInto(node, ct, parallelDepth: 2);
        return node;
    }

    private void ScanInto(DirNode node, CancellationToken ct, int parallelDepth)
    {
        ct.ThrowIfCancellationRequested();
        Interlocked.Increment(ref _dirs);

        var subdirs = new List<string>();
        try
        {
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                ReturnSpecialDirectories = false
            };
            var entries = new FileSystemEnumerable<Entry>(node.Path, (ref FileSystemEntry e) =>
                new Entry(e.IsDirectory,
                    e.IsDirectory ? 0 : e.Length,
                    e.IsDirectory || e.Length >= BigFileThreshold ? e.ToFullPath() : null,
                    e.IsDirectory ? default : e.LastWriteTimeUtc.LocalDateTime), options);

            foreach (var en in entries)
            {
                if (en.IsDir)
                {
                    subdirs.Add(en.FullPath!);
                }
                else
                {
                    node.FilesSize += en.Length;
                    node.FileCount++;
                    if (en.FullPath != null) _bigFiles.Add(new BigFile(en.FullPath, en.Length, en.Modified));
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // erişilemeyen klasör, boş say
        }

        var children = subdirs.Select(p => new DirNode(System.IO.Path.GetFileName(p), p, node)).ToList();
        if (parallelDepth > 0 && children.Count > 1)
        {
            Parallel.ForEach(children,
                new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Environment.ProcessorCount },
                c => ScanInto(c, ct, parallelDepth - 1));
        }
        else
        {
            foreach (var c in children) ScanInto(c, ct, 0);
        }

        children.Sort((a, b) => b.Size.CompareTo(a.Size));
        node.Children.AddRange(children);
        node.Size = node.FilesSize + children.Sum(c => c.Size);
    }

    /// <summary>Silinen dosyanın boyutunu ağaçtan düşer.</summary>
    public static void Subtract(DirNode root, BigFile file)
    {
        var node = Find(root, file.Folder);
        if (node == null) return;
        node.FilesSize -= file.Size;
        node.FileCount--;
        for (var n = node; n != null; n = n.Parent) n.Size -= file.Size;
    }

    private static DirNode? Find(DirNode root, string folder)
    {
        var target = folder.TrimEnd('\\');
        var node = root;
        while (node != null)
        {
            if (string.Equals(node.Path.TrimEnd('\\'), target, StringComparison.OrdinalIgnoreCase)) return node;
            node = node.Children.FirstOrDefault(c =>
                target.StartsWith(c.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(c.Path.TrimEnd('\\'), target, StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }
}

public static class FolderHints
{
    private static readonly Dictionary<string, string> Hints = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AppData"] = "Programların ayarları ve önbellekleri",
        ["Downloads"] = "İndirilenler",
        ["Desktop"] = "Masaüstü",
        ["node_modules"] = "Node.js paketleri; npm install ile geri gelir",
        ["npm-cache"] = "npm önbelleği; Hızlı temizlikte var",
        [".nuget"] = "NuGet paket deposu",
        ["NuGet"] = "NuGet önbelleği",
        [".gradle"] = "Gradle önbelleği",
        [".android"] = "Android emülatörleri (AVD)",
        ["avd"] = "Android emülatör görüntüleri; Android Studio'dan yönet",
        ["Docker"] = "Docker imajları ve konteynerleri",
        ["Temp"] = "Geçici dosyalar",
        ["Arduino15"] = "Arduino kart paketleri ve araçları",
        ["uv"] = "uv önbelleği ve Python sürümleri",
        ["pip"] = "pip önbelleği",
        ["Ollama"] = "Ollama modelleri",
        [".ollama"] = "Ollama modelleri",
        ["wsl"] = "WSL dağıtımlarının sanal diskleri",
        ["Packages"] = "Microsoft Store uygulama verileri",
        ["CrashDumps"] = "Çökme dökümleri",
        ["WinSxS"] = "Windows bileşen deposu; elle silme",
        ["Installer"] = "Windows Installer önbelleği; elle silme",
        ["SoftwareDistribution"] = "Windows Update dosyaları",
        ["$Recycle.Bin"] = "Geri Dönüşüm Kutusu",
        ["System Volume Information"] = "Sistem geri yükleme noktaları",
        ["Program Files"] = "64 bit programlar",
        ["Program Files (x86)"] = "32 bit programlar",
        ["ProgramData"] = "Programların ortak verileri",
        ["Windows"] = "İşletim sistemi",
        ["Users"] = "Kullanıcı klasörleri",
        ["Sdk"] = "Android SDK",
        ["system-images"] = "Android emülatör sistem görüntüleri",
        [".vscode"] = "VS Code eklentileri",
        ["ms-playwright"] = "Playwright test tarayıcıları",
        ["go-build"] = "Go derleme önbelleği",
        ["Steam"] = "Steam ve oyunları",
        ["steamapps"] = "Steam oyunları",
        ["Epic Games"] = "Epic oyunları",
        ["Riot Games"] = "Riot oyunları",
    };

    public static string For(string name) => Hints.TryGetValue(name, out var h) ? h : "";
}
