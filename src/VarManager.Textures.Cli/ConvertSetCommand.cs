using System.Globalization;
using VarManager.Textures.Converter;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Cli;

/// <summary>
/// vmtex convert-set (T11-13): a whole texture set in one job. Collects the images of the folders,
/// packages and files given, classes each one (name, then layout; <c>--class</c> corrects one), prints
/// the classes and the output sets, and with <c>--confirm</c> runs the convert job with its
/// <c>classes</c> parameter. The job file holds every class, so it runs the same again.
/// </summary>
public static partial class Program
{
    private static int ConvertSet(Options options)
    {
        var routeId = options.Value("--route") ?? throw new JobException("vmtex convert-set: give the route with --route (g2f, v4, g3, g8, g81 or g9).");
        if (string.Equals(routeId, "g8", StringComparison.OrdinalIgnoreCase))
        {
            Console.WriteLine("note: Genesis 8 skins use the g3 route (G3 and G8 share one UV layout).");
            routeId = "g3";
        }
        var table = RouteRegistry.TilesFor(routeId)
            ?? throw new JobException($"vmtex convert-set: unknown route {routeId}. Routes: {string.Join(", ", RouteRegistry.TileTables.Select(t => t.RouteId))}, g8.");
        var dazRoots = options.Values("--daz").Select(Path.GetFullPath).ToList();
        if (dazRoots.Count == 0)
            throw new JobException("vmtex convert-set: give the folder(s) with the DAZ files with --daz (the drop-in folder, your DAZ library).");

        IReadOnlyList<string> sources;
        try
        {
            sources = SetSources.Collect(options.Positional);
        }
        catch (FileNotFoundException e)
        {
            throw new JobException("vmtex convert-set: " + e.Message, e);
        }
        if (sources.Count == 0)
            throw new JobException("vmtex convert-set: no images found in " + string.Join(", ", options.Positional) + ".");

        // --class <file>=<class>: the user's correction, by file name, name without extension, or input.
        var corrections = new Dictionary<int, SetClass>();
        foreach (var text in options.Values("--class"))
        {
            var equals = text.LastIndexOf('=');
            if (equals <= 0)
                throw new JobException($"vmtex convert-set: --class {text}: write it as <file>=<class>, for example face_mu2.jpg=makeup:face.");
            var file = text[..equals].Trim().Trim('"');
            SetClass c;
            try
            {
                c = SetClass.Parse(text[(equals + 1)..], table);
            }
            catch (FormatException e)
            {
                throw new JobException($"vmtex convert-set: --class {text}: {e.Message}", e);
            }
            var matches = Enumerable.Range(0, sources.Count).Where(i => string.Equals(sources[i], file, StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.GetFileName(sources[i].Replace('/', '\\')), file, StringComparison.OrdinalIgnoreCase)
                || string.Equals(SetSources.NameOf(sources[i]), file, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1)
                throw new JobException(matches.Count == 0
                    ? $"vmtex convert-set: --class {text}: no image of the set is called {file}."
                    : $"vmtex convert-set: --class {text}: {matches.Count} images are called {file}; give the full path.");
            corrections[matches[0]] = c;
        }

        // Classes by name, then layout (each image read once, here; the job file then holds them all).
        var images = new List<SetImage>();
        foreach (var source in sources)
        {
            var input = JobInput.Resolve(source, Environment.CurrentDirectory, options.FullPath("--packages"));
            images.Add(new SetImage(source, input.Name, SetImageStats.Measure(input.LoadImage().Image)));
        }
        var found = SetClassifier.Classify(table, images);
        var classes = found.Select((f, i) => corrections.TryGetValue(i, out var c) ? c : f.Class).ToList();

        var name = options.Value("--name")
            ?? SetClassifier.CommonName(Enumerable.Range(0, sources.Count).Where(i => classes[i].Kind == SetKind.Diffuse).Select(i => images[i].Name))
            ?? (options.Positional.Count == 1 ? SetClassifier.FileStem(Path.GetFileNameWithoutExtension(Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Positional[0])))) : null)
            ?? "converted";
        if (name.Length == 0)
            name = "converted";

        Console.WriteLine($"Set of {sources.Count} image(s), route {table.RouteId}:");
        var width = Math.Min(48, images.Max(i => Path.GetFileName(i.Source.Replace('/', '\\')).Length));
        for (var i = 0; i < sources.Count; i++)
        {
            var how = corrections.ContainsKey(i) ? $"--class; found {found[i].Class}: {found[i].Reason}" : found[i].Reason;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  {i + 1,3}. {Path.GetFileName(sources[i].Replace('/', '\\')).PadRight(width)}  {classes[i],-16} ({how})"));
        }

        IReadOnlyList<Uv.VamTile> tiles;
        try
        {
            tiles = options.Value("--tiles") is { } tileText
                ? tileText.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(t => Uv.VamTileTable.Default[t]).ToList()
                : ConversionOptions.FigureTiles;
        }
        catch (KeyNotFoundException e)
        {
            throw new JobException("vmtex convert-set: --tiles: " + e.Message, e);
        }
        SetPlan plan;
        try
        {
            plan = SetPlan.Build(table, classes, images.Select(i => i.Name).ToList(), tiles, name,
                options.Value("--names") == ConvertJob.NamesSet ? null : SourceFileNames.Of(sources), images.Select(i => i.Stats).ToList());
        }
        catch (ArgumentException e)
        {
            throw new JobException($"vmtex convert-set: {e.Message} Use --class <file>=makeup:<map>.", e);
        }
        if (plan.Characters.Count > 0)
            Console.WriteLine($"{plan.Characters.Count} characters, each with its own plain head and the maps they share: "
                + string.Join(", ", plan.Characters.Select(c => $"{c.Label} ({images[c.Head].Name})")));
        if (plan.CharactersNote is { } charactersNote)
            Console.WriteLine(charactersNote);
        Console.WriteLine("Output sets:");
        foreach (var part in plan.Parts)
            Console.WriteLine($"  {part.Name}: tiles {string.Join(", ", part.Tiles.Select(t => t.Name))}"
                + (part.Variant is { } v ? $" ({SetClass.Name(classes[v].Kind)} {images[v].Name}, diffuse only{(part.HeadNote is { } note ? "; " + note : "")})" : " (the base set)"));
        foreach (var eye in plan.Eyes)
            Console.WriteLine($"  {eye.Name}: the eye map {images[eye.Input].Name}, into VaM's eye layout"
                + (eye.SkinInputs.Count > 0 ? $" (the eye socket reads {string.Join(", ", eye.SkinInputs.Select(x => images[x.Input].Name))}{(eye.HeadNote is { } note ? "; " + note : "")})" : ""));
        for (var i = 0; i < sources.Count; i++)
        {
            if (plan.Skipped[i] is { } why)
                Console.WriteLine($"  left out: {images[i].Name}: {(classes[i].Kind == SetKind.Skip && !corrections.ContainsKey(i) ? found[i].Reason : why)}");
        }
        if (plan.Count == 0)
            throw new JobException("vmtex convert-set: nothing in the set converts (no plain map, make-up face, lip map or eye map). Correct the classes with --class <file>=<class>.");

        if (!options.Has("--confirm") && !options.Has("--save"))
        {
            Console.WriteLine("Check the classes above (correct one with --class <file>=<class>), then run again with --out <folder> --confirm to convert.");
            return 0;
        }

        var job = BuildJob(ConvertJob.TypeName, sources, options);
        job.Parameters["route"] = table.RouteId;
        job.Parameters["classes"] = string.Join(",", classes.Select(c => c.ToString()));
        job.Parameters["name"] = name;
        job.Parameters["daz"] = string.Join(";", dazRoots);
        if (options.Value("--bump-strength") is { } bump)
            job.Parameters["bumpStrength"] = ParamValue(bump);
        if (options.Value("--normal-convention") is { } convention)
            job.Parameters["normalConvention"] = convention;
        if ((options.Value("--resolution") ?? options.Value("--res")) is { } res)
            job.Parameters["resolution"] = ParamValue(res);
        if (options.FullPath("--cache") is { } cache)
            job.Parameters["cache"] = cache;
        if (options.Value("--uvset") is { } uvSet)
            job.Parameters["uvSet"] = uvSet.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase) ? Path.GetFullPath(uvSet) : uvSet;
        if (options.Value("--tiles") is { } tilesParam)
            job.Parameters["tiles"] = tilesParam;
        if (options.Has("--16"))
            job.Parameters["bitDepth"] = 16;
        if (options.Has("--no-pad"))
            job.Parameters["padSource"] = false;
        if (options.Has("--no-nail-fix"))
            job.Parameters["nailFix"] = false;
        if (options.Value("--nail-smoothing") is { } smoothing)
            job.Parameters["nailSmoothing"] = ParamValue(smoothing);
        OutputParameters(job, options);
        EyeParameters(job, options, sources);
        // T11-14: the make-up faces' detail maps.
        if (options.Has("--no-makeup-detail"))
            job.Parameters["makeupDetail"] = false;
        if (options.Value("--makeup-threshold") is { } makeupThreshold)
            job.Parameters["makeupThreshold"] = ParamValue(makeupThreshold);
        if (options.Value("--makeup-close") is { } makeupClose)
            job.Parameters["makeupClose"] = ParamValue(makeupClose);
        if (options.Value("--makeup-feather") is { } makeupFeather)
            job.Parameters["makeupFeather"] = ParamValue(makeupFeather);
        // T11-15: the lip maps' detail maps.
        if (options.Has("--no-lip-detail"))
            job.Parameters["lipDetail"] = false;
        if (options.Value("--lip-alpha") is { } lipAlpha)
            job.Parameters["lipAlpha"] = lipAlpha;
        if (options.Value("--lip-dilate") is { } lipDilate)
            job.Parameters["lipDilate"] = ParamValue(lipDilate);
        if (options.Value("--lip-feather") is { } lipFeather)
            job.Parameters["lipFeather"] = ParamValue(lipFeather);
        if (options.Value("--lip-slot") is { } lipSlot)
            job.Parameters["lipSlot"] = lipSlot;

        if (options.Value("--save") is { } save)
        {
            if (File.Exists(save))
                throw new JobRefusedException($"\"{save}\" exists; won't overwrite a job file.");
            job.Save(save);
            Console.WriteLine($"wrote {save}");
        }
        if (!options.Has("--confirm"))
        {
            Console.WriteLine("Check the classes above, then run again with --confirm to convert (or vmtex run the saved job).");
            return 0;
        }

        var result = JobRunner.Run(job, Environment.CurrentDirectory);
        Report(result);
        var setReport = result.Files.FirstOrDefault(f => Path.GetFileName(f.Path).StartsWith(name + "_set_", StringComparison.OrdinalIgnoreCase)
            && f.Path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
        if (setReport is not null)
            Console.Write(File.ReadAllText(setReport.Path));
        var flagged = result.Files.Where(f => f.Path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) && f != setReport)
            .Any(f => ReportFlagged(File.ReadAllText(f.Path)));
        if (flagged)
            return Fail("vmtex convert-set: converted, but a set's coverage is FLAGGED (see its report); check its review sheet.", ExitFlagged);
        return 0;
    }
}
