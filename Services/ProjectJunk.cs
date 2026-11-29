using PcVerim.Helpers;

namespace PcVerim.Services;

public sealed class JunkItem : ObservableObject
{
    public required string Path { get; init; }
    public required string Project { get; init; }
    public required string Kind { get; init; }
    public DateTime LastActivity { get; init; }

    public long Size { get; set; }
    public string SizeText => Fmt.Size(Size);
    public string AgeText => Fmt.Ago(LastActivity);
    public string FolderName => System.IO.Path.GetFileName(Path);

    private bool _checked;
    public bool IsChecked { get => _checked; set => Set(ref _checked, value); }
}

/// <summary>Projelerin içindeki, yeniden üretilebilen klasörleri bulur (node_modules, bin/obj, .venv...).</summary>
public static class ProjectJunk
{
    public static List<JunkItem> Find(string root, CancellationToken ct)
    {
        var found = new List<JunkItem>();
        Walk(root, root, found, ct, 0);
        Parallel.ForEach(found, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Environment.ProcessorCount },
            j => j.Size = FileOps.DirSize(j.Path, null, ct));
        return found.Where(j => j.Size >= 1024 * 1024).OrderByDescending(j => j.Size).ToList();
    }

    private static void Walk(string dir, string root, List<JunkItem> found, CancellationToken ct, int depth)
    {
        if (depth > 12) return;
        ct.ThrowIfCancellationRequested();

        string[] subdirs, files;
        try
        {
            subdirs = Directory.GetDirectories(dir);
            files = Directory.GetFiles(dir);
        }
        catch
        {
            return;
        }

        var names = new HashSet<string>(files.Select(f => System.IO.Path.GetFileName(f)), StringComparer.OrdinalIgnoreCase);
        bool dotnet = files.Any(f => f.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ||
                                     f.EndsWith(".fsproj", StringComparison.OrdinalIgnoreCase) ||
                                     f.EndsWith(".vbproj", StringComparison.OrdinalIgnoreCase));
        bool gradle = names.Contains("build.gradle") || names.Contains("build.gradle.kts") ||
                      names.Contains("settings.gradle") || names.Contains("settings.gradle.kts");
        bool flutter = names.Contains("pubspec.yaml");
        bool rustOrMaven = names.Contains("Cargo.toml") || names.Contains("pom.xml");

        DateTime activity = DateTime.MinValue;
        foreach (var f in files)
        {
            try { var t = File.GetLastWriteTime(f); if (t > activity) activity = t; } catch { }
        }
        if (activity == DateTime.MinValue)
        {
            try { activity = Directory.GetLastWriteTime(dir); } catch { }
        }

        foreach (var sub in subdirs)
        {
            FileAttributes attr;
            try { attr = File.GetAttributes(sub); } catch { continue; }
            if ((attr & FileAttributes.ReparsePoint) != 0) continue;

            var name = System.IO.Path.GetFileName(sub);
            string? kind = name.ToLowerInvariant() switch
            {
                "node_modules" => "Node.js paketleri",
                ".next" => "Next.js derleme çıktısı",
                ".nuxt" => "Nuxt derleme çıktısı",
                ".svelte-kit" => "SvelteKit derleme çıktısı",
                ".turbo" => "Turbo önbelleği",
                ".parcel-cache" => "Parcel önbelleği",
                ".angular" => "Angular önbelleği",
                "__pycache__" => "Python önbelleği",
                ".pytest_cache" or ".mypy_cache" or ".ruff_cache" => "Python araç önbelleği",
                ".venv" or "venv" or "env" when File.Exists(System.IO.Path.Combine(sub, "pyvenv.cfg")) => "Python sanal ortamı",
                "bin" or "obj" when dotnet => ".NET derleme çıktısı",
                ".vs" => "Visual Studio önbelleği",
                "build" when gradle || flutter => gradle ? "Gradle derleme çıktısı" : "Flutter derleme çıktısı",
                ".gradle" when gradle => "Gradle proje önbelleği",
                ".dart_tool" => "Dart araç önbelleği",
                "target" when rustOrMaven => "Rust/Maven derleme çıktısı",
                _ => null
            };

            if (kind != null)
            {
                var project = System.IO.Path.GetRelativePath(root, dir);
                found.Add(new JunkItem
                {
                    Path = sub,
                    Project = project == "." ? System.IO.Path.GetFileName(root.TrimEnd('\\')) : project,
                    Kind = kind,
                    LastActivity = activity
                });
                continue;
            }
            if (name.Equals(".git", StringComparison.OrdinalIgnoreCase)) continue;
            Walk(sub, root, found, ct, depth + 1);
        }
    }

    public static string DefaultRoot()
    {
        var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var baseDir in new[] { desktop, home, docs })
            foreach (var name in new[] { "Projeler", "Projects", "Proje", "projects", "dev", "code", "source\\repos" })
            {
                var p = System.IO.Path.Combine(baseDir, name);
                if (Directory.Exists(p)) return p;
            }
        return desktop;
    }
}
