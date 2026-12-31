namespace Imara.Copies;

/// <summary>Which project each file of a repository belongs to: the nearest folder above it with a project file for its language.
/// Code in two projects cannot simply call each other, even when one repository holds both.</summary>
internal sealed class Projects(IEnumerable<string> files)
{
    private readonly HashSet<(string Kind, string Folder)> _folders = [.. files.Select(f => (Kind: KindOfProjectFile(f), Folder: FolderOf(f))).Where(p => p.Kind is not null).Select(p => (p.Kind!, p.Folder))];

    public string? Of(string file)
    {
        var kind = Path.GetExtension(file).ToLowerInvariant() switch { ".cs" => "C#", ".py" => "Python", _ => "JavaScript" };
        for (var folder = FolderOf(file); ; folder = FolderOf(folder))
        {
            if (_folders.Contains((kind, folder)))
            {
                return folder;
            }

            if (folder.Length == 0)
            {
                return null;
            }
        }
    }

    private static string? KindOfProjectFile(string path) => path[(path.LastIndexOf('/') + 1)..].ToLowerInvariant() switch
    {
        "package.json" => "JavaScript",
        "pyproject.toml" or "setup.py" => "Python",
        var name when name.EndsWith(".csproj", StringComparison.Ordinal) => "C#",
        _ => null,
    };

    private static string FolderOf(string path) => path[..Math.Max(0, path.LastIndexOf('/'))];
}
