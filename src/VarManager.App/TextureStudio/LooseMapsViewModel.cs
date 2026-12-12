using System.Collections.Concurrent;
using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.Packages;
using VarManager.Core.TextureSets;

namespace VarManager.App.TextureStudio;

/// <summary>
/// Loose map files (T9-6): for the look or the body set, any map slot (face, torso, limbs, genitals ×
/// diffuse, specular, gloss, normal) can be set to an image file picked anywhere on disk, and a whole
/// set can be picked as a folder, its maps assigned by the usual file name rules
/// (<see cref="TextureFileNames"/>). The picked files replace the picker's maps for those slots in every
/// tab's job, which records their full paths. Loose files are only read, never moved or changed
/// (texture rule 1). Choosing another set in the picker drops them: they belonged to the previous one.
/// </summary>
public sealed class LooseMapsViewModel : ObservableObject
{
    /// <summary>The map types a slot can be set for: the ones the studio's jobs read.</summary>
    public static readonly IReadOnlyList<string> SlotMaps = [TextureSlots.Diffuse, TextureSlots.Specular, TextureSlots.Gloss, TextureSlots.Normal];

    /// <summary>
    /// What WPF's built-in codecs read, which is what the jobs read images with (T0-1: no image package).
    /// TGA isn't among them: Windows has no TGA decoder, so a TGA has to be saved as PNG first.
    /// </summary>
    public static readonly IReadOnlyList<string> ReadableExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff"];

    /// <summary>The open-file dialog's filter.</summary>
    public const string FileFilter = "Images (PNG, JPG, BMP, TIFF; TGA can't be read)|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff|All files|*.*";

    private readonly Dictionary<(string Zone, string Map), string> _files = [];
    private readonly ConcurrentDictionary<string, (int Width, int Height)> _sizes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<string, string?, string?>? _pickFile;
    private readonly Func<string?, string?>? _pickFolder;
    private readonly Action _changed;
    private readonly StudioWork _work;
    private TextureSetEntry? _picked;
    private string? _lastKey;
    private int _choice;
    private string? _folder;
    private string? _notice;

    /// <param name="role">"look" or "body set", for titles and problem lines.</param>
    /// <param name="pickFile">Opens a file dialog (title, current file) and returns the file, or null; null in tests.</param>
    /// <param name="pickFolder">Opens a folder dialog and returns the folder, or null; null in tests.</param>
    /// <param name="changed">Runs after the loose files change (the studio rebuilds the tab on screen).</param>
    internal LooseMapsViewModel(string role, Func<string, string?, string?>? pickFile, Func<string?, string?>? pickFolder, StudioWork work, Action changed)
    {
        Role = role;
        _pickFile = pickFile;
        _pickFolder = pickFolder;
        _work = work;
        _changed = changed;
        Rows = TextureSlots.Zones.Select(z => new LooseZoneRow(z, SlotMaps.Select(m => new LooseSlotViewModel(this, z, m)).ToList())).ToList();
        PickFolderCommand = new RelayCommand(() => _ = PickFolderAsync(), () => _pickFolder is not null);
        ClearCommand = new RelayCommand(ClearAll, () => HasLoose);
    }

    /// <summary>"look" or "body set".</summary>
    public string Role { get; }

    /// <summary>"Look maps" or "Body set maps".</summary>
    public string Title => char.ToUpperInvariant(Role[0]) + Role[1..] + " maps";

    /// <summary>One row per zone, face first; each has a slot per map type.</summary>
    public IReadOnlyList<LooseZoneRow> Rows { get; }

    private IReadOnlyList<string>? _shownZones;

    /// <summary>
    /// The zones the tab on screen reads (T9-7: Brows reads the face only), or null for all. Only the card's
    /// rows change; loose files in the other zones are kept for the other tabs.
    /// </summary>
    public IReadOnlyList<string>? ShownZones
    {
        get => _shownZones;
        set
        {
            if (SetProperty(ref _shownZones, value))
                OnPropertyChanged(nameof(ShownRows));
        }
    }

    /// <summary>The rows the card shows: <see cref="Rows"/> in <see cref="ShownZones"/>.</summary>
    public IReadOnlyList<LooseZoneRow> ShownRows => _shownZones is null ? Rows : Rows.Where(r => _shownZones.Contains(r.Zone)).ToList();

    public IReadOnlyList<string> MapTitles { get; } = SlotMaps.Select(m => char.ToUpperInvariant(m[0]) + m[1..]).ToList();

    public ICommand PickFolderCommand { get; }

    public ICommand ClearCommand { get; }

    /// <summary>The folder picked as a whole loose set, or null.</summary>
    public string? Folder
    {
        get => _folder;
        private set
        {
            if (SetProperty(ref _folder, value))
                OnPropertyChanged(nameof(HasFolder));
        }
    }

    public bool HasFolder => _folder is not null;

    /// <summary>True when any slot is a loose file.</summary>
    public bool HasLoose => _files.Count > 0;

    /// <summary>A line after Pick folder (what was assigned, what was skipped), or null.</summary>
    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
                OnPropertyChanged(nameof(HasNotice));
        }
    }

    public bool HasNotice => _notice is not null;

    /// <summary>The slots set to loose files now: zone, map and full path.</summary>
    public IReadOnlyList<(string Zone, string Map, string Path)> Files =>
        _files.OrderBy(f => TextureSlots.Order(f.Key.Zone, f.Key.Map)).Select(f => (f.Key.Zone, f.Key.Map, f.Value)).ToList();

    /// <summary>The loose file for a slot, or null.</summary>
    public string? FileFor(string zone, string map) => _files.GetValueOrDefault((zone, map));

    /// <summary>
    /// The set the tabs work on: the picker's set with the loose files in their slots; or, with nothing
    /// picked, a set of only the loose files (keyed by their folder, so its history is the folder's).
    /// Null when there is neither. Reads nothing from the disk: sizes come from the last check
    /// (<see cref="Check"/>).
    /// </summary>
    public TextureSetEntry? Apply(TextureSetEntry? picked)
    {
        if (_files.Count == 0)
            return picked;
        var loose = _files.Select(f => LooseMap(f.Key.Zone, f.Key.Map, f.Value)).ToList();
        if (picked is not null)
        {
            var kept = picked.Maps.Where(m => !_files.ContainsKey((m.Zone, m.Map)));
            return picked with { Maps = kept.Concat(loose).OrderBy(m => TextureSlots.Order(m.Zone, m.Map)).ToList() };
        }
        var folder = _folder ?? Path.GetDirectoryName(_files.OrderBy(f => TextureSlots.Order(f.Key.Zone, f.Key.Map)).First().Value) ?? "";
        var name = Path.GetFileName(folder.TrimEnd('\\', '/'));
        return new TextureSetEntry
        {
            Key = "loose:" + Path.GetFullPath(folder).TrimEnd('\\', '/'),
            Kind = TextureSetKind.Folder,
            Label = (name.Length > 0 ? name : folder) + " (loose files)",
            Source = folder,
            Maps = loose.OrderBy(m => TextureSlots.Order(m.Zone, m.Map)).ToList(),
        };
    }

    private TextureSetMap LooseMap(string zone, string map, string path)
    {
        var size = _sizes.TryGetValue(path, out var s) ? s : ((int, int)?)null;
        return new TextureSetMap(zone, map, path, path, null, null, size?.Item1, size?.Item2) { IsLoose = true };
    }

    /// <summary>Sets a slot to a file (full path). The picker's set stays; only that slot changes.</summary>
    public void SetFile(string zone, string map, string path)
    {
        _files[(zone, map)] = Path.GetFullPath(path);
        _choice++;
        Notice = null;
        OnFilesChanged();
    }

    /// <summary>Puts a slot back to the picker's map (or empty).</summary>
    public void ClearFile(string zone, string map)
    {
        if (_files.Remove((zone, map)))
        {
            if (_files.Count == 0)
                Folder = null;
            OnFilesChanged();
        }
    }

    /// <summary>Drops every loose file.</summary>
    public void ClearAll()
    {
        if (_files.Count == 0 && _folder is null)
            return;
        _files.Clear();
        Folder = null;
        Notice = null;
        OnFilesChanged();
    }

    /// <summary>Picks a file for a slot with the file dialog.</summary>
    internal void Pick(string zone, string map)
    {
        if (_pickFile is null)
            return;
        var current = FileFor(zone, map) ?? (_folder is null ? null : Path.Combine(_folder, "x"));
        var file = _pickFile($"Pick the {Role}'s {zone} {map} map", current);
        if (file is not null)
            SetFile(zone, map, file);
    }

    /// <summary>
    /// The picker's set changed. Choosing another set than the last one drops the loose files: they were
    /// for the previous one; so does choosing any set after a folder. A selection that only blinks (the
    /// list being rebuilt or filtered) keeps them.
    /// </summary>
    internal void OnPickerChanged(TextureSetEntry? picked)
    {
        _picked = picked;
        if (picked is not null)
        {
            if (!string.Equals(_lastKey, picked.Key, StringComparison.OrdinalIgnoreCase))
                _choice++;
            var other = _lastKey is null ? _folder is not null : !string.Equals(_lastKey, picked.Key, StringComparison.OrdinalIgnoreCase);
            _lastKey = picked.Key;
            if (other && _files.Count > 0)
            {
                _files.Clear();
                Folder = null;
                Notice = null;
                OnPropertyChanged(nameof(HasLoose));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
        UpdateSlots();
    }

    /// <summary>Picks a folder with the folder dialog and uses it as the whole set (<see cref="UseFolderAsync"/>).</summary>
    private async Task PickFolderAsync()
    {
        var folder = _pickFolder?.Invoke(_folder);
        if (folder is not null)
            await UseFolderAsync(folder);
    }

    /// <summary>Raised before a folder replaces the set, so the studio can clear the picker's choice.</summary>
    internal event EventHandler? FolderChosen;

    /// <summary>
    /// Uses a folder as the whole loose set: its images (not its subfolders) are assigned to slots by
    /// the usual file name rules ("TorsoD.png", "face_normal.jpg"); each slot can then be changed by
    /// hand. Replaces every loose file and the picker's choice. Reads the folder off the UI thread.
    /// </summary>
    public async Task UseFolderAsync(string folder)
    {
        var full = Path.GetFullPath(folder);
        var choice = _choice;
        var scan = await _work.Run(() => ScanFolder(full));
        if (scan.Error is not null)
        {
            Notice = scan.Error;
            return;
        }
        if (choice != _choice)
        {
            // A set was picked (or a file set by hand) while the folder was read: the newer choice wins.
            Notice = $"{full} wasn't used: another choice was made while it was being read.";
            return;
        }
        if (scan.Maps.Count == 0)
        {
            // Nothing to use: the look on screen stays as it is.
            if (scan.Note is not null)
            {
                Notice = $"{scan.Note} Nothing changed.";
                return;
            }
            var none = $"No skin maps found by name in {full}, so nothing changed. Pick the files one by one with … next to each slot.";
            Notice = scan.Tga.Count > 0 ? none + $" Skipped {string.Join(", ", scan.Tga)}: TGA files can't be read (Windows has no TGA decoder); save them as PNG." : none;
            return;
        }
        FolderChosen?.Invoke(this, EventArgs.Empty);
        _lastKey = null;
        _files.Clear();
        foreach (var (zone, map, path) in scan.Maps)
            _files[(zone, map)] = path;
        Folder = _files.Count > 0 ? full : null;
        var lines = new List<string>();
        if (scan.Note is not null)
            lines.Add(scan.Note);
        lines.Add($"{scan.Maps.Count} map{(scan.Maps.Count == 1 ? "" : "s")} assigned by {(scan.Converted ? "what Convert wrote them as" : "file name")} from {full}. Change any slot with … next to it.");
        if (scan.Tga.Count > 0)
            lines.Add($"Skipped {string.Join(", ", scan.Tga)}: TGA files can't be read (Windows has no TGA decoder); save them as PNG.");
        Notice = string.Join(" ", lines);
        OnFilesChanged();
    }

    private sealed record FolderScan(IReadOnlyList<(string Zone, string Map, string Path)> Maps, IReadOnlyList<string> Tga, string? Error, bool Converted = false, string? Note = null);

    private static FolderScan ScanFolder(string folder)
    {
        try
        {
            var files = Directory.EnumerateFiles(folder).ToList();
            // A folder Convert wrote: its record says which file is which map (T11-10), as the names only say the
            // source file. The first skin that is all there; its names aren't guessed at.
            foreach (var (_, record) in ConvertRecord.ReadAll(files))
            {
                foreach (var (set, label) in record.SkinSets.Zip(record.SkinLabels()))
                {
                    var written = set.Maps.Where(m => TextureSlots.Zones.Contains(m.Tile) && SlotMaps.Contains(m.Map)).DistinctBy(m => (m.Tile, m.Map))
                        .Select(m => (m.Tile, m.Map, Path: Path.Combine(folder, m.File))).ToList();
                    if (written.Count > 0 && written.All(m => File.Exists(m.Path)))
                    {
                        return new FolderScan(written, [], null, Converted: true,
                            Note: record.SeveralSkins() is { } several ? $"This folder holds {several}. {label}'s maps are used; change the face with … next to Face." : null);
                    }
                }
            }
            var readable = files.Where(f => ReadableExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
            var maps = TextureSetCatalog.FolderMaps(readable.Select(f => (f, (int?)null, (int?)null)), minMaps: 1)
                .Where(m => SlotMaps.Contains(m.Map))
                .Select(m => (m.Zone, m.Map, m.Path))
                .ToList();
            var tga = files.Where(f => string.Equals(Path.GetExtension(f), ".tga", StringComparison.OrdinalIgnoreCase)
                    && TextureFileNames.TryClassify(Path.GetFileName(f), out _, out _, out _))
                .Select(Path.GetFileName).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToList();
            return new FolderScan(maps, tga, null, Note: ConvertRecord.HasUnreadable(files) ? ConvertRecord.UnreadableText : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new FolderScan([], [], $"The folder {folder} can't be read: {e.Message}");
        }
    }

    /// <summary>
    /// Off the UI thread: checks each loose file before a job is built from it. A file that is gone,
    /// isn't an image the reader takes, or whose header can't be read gives a problem line (and no job);
    /// a size read from the header is kept for <see cref="Apply"/>. <paramref name="files"/> carries the
    /// size each file had when the job's plan was taken (<see cref="SizeFor"/>); the result says whether
    /// any file's size now differs from that, so the tab is built again with it. Comparing with what the
    /// plan used, not only with the cache, means a refresh that started before an earlier check stored a
    /// size is built again too.
    /// </summary>
    internal (Dictionary<string, string> Problems, bool SizesChanged) Check(IEnumerable<(string Path, (int Width, int Height)? Used)> files)
    {
        var problems = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var changed = false;
        foreach (var (path, used) in files.DistinctBy(f => f.Path, StringComparer.OrdinalIgnoreCase))
        {
            var problem = CheckFile(path, out var size);
            if (problem is not null)
            {
                problems[path] = problem;
                continue;
            }
            if (size is { } s)
            {
                _sizes[path] = s;
                if (used != s)
                    changed = true;
            }
        }
        return (problems, changed);
    }

    /// <summary>The size of a loose file as the sets on screen have it now (from the last check), or null.</summary>
    internal (int Width, int Height)? SizeFor(string path) => _sizes.TryGetValue(path, out var s) ? s : null;

    /// <summary>Why a loose file can't be used, or null; its size when the header says.</summary>
    internal static string? CheckFile(string path, out (int Width, int Height)? size)
    {
        size = null;
        var extension = Path.GetExtension(path);
        if (string.Equals(extension, ".tga", StringComparison.OrdinalIgnoreCase))
            return "TGA files can't be read (Windows has no TGA decoder); save it as PNG";
        if (!ReadableExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            return "isn't an image the studio reads (PNG, JPG, BMP or TIFF)";
        try
        {
            if (!File.Exists(path))
                return "is missing: it was moved, renamed or deleted";
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (ImageHeader.TryRead(stream, out var w, out var h, path))
            {
                size = (w, h);
                return null;
            }
            // TIFF keeps its size where the header reader doesn't look; the job reads it.
            return extension.StartsWith(".tif", StringComparison.OrdinalIgnoreCase) ? null : "can't be read as an image (the file is damaged or isn't what its name says)";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return $"can't be read: {e.Message}";
        }
    }

    private void OnFilesChanged()
    {
        OnPropertyChanged(nameof(HasLoose));
        UpdateSlots();
        RelayCommand.RaiseCanExecuteChanged();
        _changed();
    }

    private void UpdateSlots()
    {
        var shown = Apply(_picked);
        foreach (var row in Rows)
        {
            foreach (var slot in row.Slots)
                slot.Update(shown?.Maps.FirstOrDefault(m => m.Zone == slot.Zone && m.Map == slot.Map && (m.IsLoose || m.Input is not null)));
        }
    }
}

/// <summary>One zone's slots in the loose maps card: "Face" and its diffuse, specular, gloss and normal.</summary>
public sealed record LooseZoneRow(string Zone, IReadOnlyList<LooseSlotViewModel> Slots)
{
    public string Title => char.ToUpperInvariant(Zone[0]) + Zone[1..];
}

/// <summary>One map slot (T9-6): the file in it now (from the set or loose), with "…" to pick a file and × to undo.</summary>
public sealed class LooseSlotViewModel : ObservableObject
{
    private readonly LooseMapsViewModel _owner;
    private string _text = "—";
    private string? _path;
    private bool _isLoose;

    internal LooseSlotViewModel(LooseMapsViewModel owner, string zone, string map)
    {
        _owner = owner;
        Zone = zone;
        Map = map;
        PickCommand = new RelayCommand(() => owner.Pick(zone, map));
        ClearCommand = new RelayCommand(() => owner.ClearFile(zone, map));
    }

    public string Zone { get; }

    public string Map { get; }

    /// <summary>The map in plain words ("Colour", "Shine"), for the Map files section.</summary>
    public string MapLabel => VarManager.App.TextureStudio.Layout.StudioNames.Map(Map);

    /// <summary>"Pick the face diffuse map", for screen readers.</summary>
    public string Name => $"{_owner.Role} {Zone} {Map}";

    /// <summary>The file name, or a dash when the slot is empty.</summary>
    public string Text
    {
        get => _text;
        private set => SetProperty(ref _text, value);
    }

    /// <summary>The full path or package entry (tooltip); null when empty.</summary>
    public string? Path
    {
        get => _path;
        private set => SetProperty(ref _path, value);
    }

    /// <summary>True when the slot is a loose file picked by hand.</summary>
    public bool IsLoose
    {
        get => _isLoose;
        private set => SetProperty(ref _isLoose, value);
    }

    public ICommand PickCommand { get; }

    public ICommand ClearCommand { get; }

    internal void Update(TextureSetMap? map)
    {
        Text = map is null ? "—" : StudioSourceRow.FileName(map.Path);
        Path = map is null ? null : map.IsLoose ? $"Loose file: {map.Input}" : map.Input ?? map.Path;
        IsLoose = map?.IsLoose == true;
    }
}
