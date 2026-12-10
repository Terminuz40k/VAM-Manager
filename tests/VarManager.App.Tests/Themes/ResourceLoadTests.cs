using System.Collections;
using System.Text.RegularExpressions;
using System.Windows;

namespace VarManager.App.Tests.Themes;

/// <summary>
/// U2-2: every standalone resource dictionary in the app (Themes/Theme.xaml, Themes/Shell.xaml,
/// Shell/HeaderActions.xaml and any added later) loads from the compiled BAML the way the app loads it,
/// and every value in it, including resources nested in styles and templates' owners, can be built.
/// A XAML error in one of them would otherwise crash the app at startup without failing any test.
/// Runs on an STA thread; nothing is shown.
/// </summary>
public class ResourceLoadTests
{
    private static string AppFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Path.Combine(dir.FullName, "src", "VarManager.App");
        }
        throw new InvalidOperationException("repo root not found");
    }

    /// <summary>App-relative paths of every .xaml file whose root element is a ResourceDictionary.</summary>
    private static List<string> DictionaryFiles()
    {
        var root = AppFolder();
        var rootIsDictionary = new Regex(@"^\s*(?:<\?xml[^>]*>\s*)?(?:<!--.*?-->\s*)*<ResourceDictionary\b", RegexOptions.Singleline);
        return Directory.EnumerateFiles(root, "*.xaml", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(rel => !rel.StartsWith("bin/", StringComparison.Ordinal) && !rel.StartsWith("obj/", StringComparison.Ordinal))
            .Where(rel => rootIsDictionary.IsMatch(File.ReadAllText(Path.Combine(root, rel))))
            .OrderBy(rel => rel, StringComparer.Ordinal)
            .ToList();
    }

    private static void OnSta(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                test();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)));
        if (failure is not null)
            throw new Xunit.Sdk.XunitException(failure.ToString());
    }

    /// <summary>Builds every value in the dictionary, its merged dictionaries and the resources of its styles.</summary>
    private static int Touch(ResourceDictionary dictionary, string where)
    {
        var count = 0;
        foreach (var merged in dictionary.MergedDictionaries)
            count += Touch(merged, where + " > " + merged.Source);
        foreach (var key in dictionary.Keys.Cast<object>().ToList())
        {
            object? value;
            try
            {
                value = dictionary[key];
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"{where}: resource '{key}' failed to load", ex);
            }
            count++;
            if (value is Style style)
            {
                count += Touch(style.Resources, $"{where} > style '{key}'");
                style.Seal();
            }
            else if (value is FrameworkTemplate template)
            {
                count += Touch(template.Resources, $"{where} > template '{key}'");
            }
        }
        return count;
    }

    [Fact]
    public void The_app_has_the_expected_dictionaries()
    {
        var files = DictionaryFiles();
        Assert.Contains("Themes/Theme.xaml", files);
        Assert.Contains("Themes/Shell.xaml", files);
        Assert.Contains("Shell/HeaderActions.xaml", files);
    }

    [Fact]
    public void Every_dictionary_the_app_or_a_window_merges_is_a_dictionary_file()
    {
        var root = AppFolder();
        var files = DictionaryFiles();
        var source = new Regex(@"<ResourceDictionary\s+Source=""([^""]+)""");
        foreach (var rel in new[] { "App.xaml", "MainWindow.xaml" }.Concat(files))
        {
            var folder = Path.GetDirectoryName(rel)!.Replace('\\', '/');
            foreach (Match m in source.Matches(File.ReadAllText(Path.Combine(root, rel))))
            {
                var target = m.Groups[1].Value;
                var resolved = target.StartsWith('/') ? target.TrimStart('/') : (folder.Length == 0 ? target : folder + "/" + target);
                Assert.True(files.Contains(resolved), $"{rel} merges {target}, which is not a dictionary file");
            }
        }
    }

    [Fact]
    public void Every_dictionary_loads_and_every_resource_builds() => OnSta(() =>
    {
        var assembly = typeof(App).Assembly.GetName().Name;
        foreach (var rel in DictionaryFiles())
        {
            ResourceDictionary dictionary;
            try
            {
                dictionary = (ResourceDictionary)Application.LoadComponent(new Uri($"/{assembly};component/{rel}", UriKind.Relative));
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"{rel} failed to load", ex);
            }
            Assert.True(Touch(dictionary, rel) > 0, $"{rel} has no resources");
        }
    });
}
