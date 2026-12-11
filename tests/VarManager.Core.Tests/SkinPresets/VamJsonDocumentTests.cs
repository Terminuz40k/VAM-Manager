using System.Text;
using System.Text.Json;
using VarManager.Core.Data;
using VarManager.Core.SkinPresets;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.SkinPresets;

/// <summary>T13-1 review: edge cases of the lenient, text-preserving JSON document.</summary>
public sealed class VamJsonDocumentTests
{
    private static VamJsonObject Obj(VamJsonDocument doc) => (VamJsonObject)doc.Root;

    [Fact]
    public void Deep_nesting_is_a_format_error_not_a_stack_overflow()
    {
        var text = new string('[', 200_000) + new string(']', 200_000);
        Assert.Throws<FormatException>(() => VamJsonDocument.Parse(text));
        var objects = string.Concat(Enumerable.Repeat("{\"a\":", 200_000)) + "1" + new string('}', 200_000);
        Assert.Throws<FormatException>(() => SkinPreset.Parse(objects));
    }

    [Fact]
    public void Ordinary_nesting_still_parses()
    {
        var text = new string('[', 100) + new string(']', 100);
        Assert.Equal(text, VamJsonDocument.Parse(text).ToJson());
    }

    [Fact]
    public void Every_truncation_of_a_preset_is_a_format_error_or_parses()
    {
        var text = "﻿" + SkinPresetTests.Synthetic().Replace("\n", "\r\n") + " // end\n/* c */";
        for (var length = 0; length <= text.Length; length++)
        {
            var part = text[..length];
            try
            {
                VamJsonDocument.Parse(part);
            }
            catch (FormatException)
            {
            }
        }
    }

    [Fact]
    public void Duplicate_keys_read_and_edit_the_last_and_remove_takes_all()
    {
        var doc = VamJsonDocument.Parse("{ \"a\" : \"1\", \"a\" : \"2\" }");
        Assert.Equal("2", Obj(doc).Text("a"));
        var edited = doc.Set(Obj(doc), "a", "3");
        Assert.Equal("{ \"a\" : \"1\", \"a\" : \"3\" }", edited.Text);
        var removed = doc.Remove(Obj(doc), "a");
        Assert.Equal("{ }", removed.Text);
        Assert.Empty(Obj(removed).Members);
    }

    [Fact]
    public void Adding_to_an_empty_object_and_array_gives_valid_json()
    {
        var doc = VamJsonDocument.Parse("{ \"o\" : { }, \"l\" : [] }");
        var o = (VamJsonObject)Obj(doc).Find("o")!.Value;
        doc = doc.Set(o, "k", "v");
        var l = (VamJsonArray)Obj(doc).Find("l")!.Value;
        doc = doc.Append(l, "x");
        using var json = JsonDocument.Parse(doc.Text);
        Assert.Equal("v", json.RootElement.GetProperty("o").GetProperty("k").GetString());
        Assert.Equal("x", json.RootElement.GetProperty("l")[0].GetString());
    }

    [Fact]
    public void Unicode_escapes_and_surrogate_pairs_round_trip()
    {
        const string text = "{ \"a\" : \"\\u00e9 \\ud83d\\ude00 \\/ x\", \"b\" : \"é😀\" }";
        var doc = VamJsonDocument.Parse(text);
        Assert.Equal(text, doc.Text);
        Assert.Equal("é 😀 / x", Obj(doc).Text("a"));
        Assert.Equal("é😀", Obj(doc).Text("b"));
        Assert.Equal(Encoding.UTF8.GetBytes(text), VamJsonDocument.Parse(Encoding.UTF8.GetBytes(text)).ToBytes());
    }

    [Fact]
    public void A_value_with_quotes_and_braces_is_replaced_alone()
    {
        const string text = "{ \"a\" : \"x \\\"}{ ,\\\" y\", \"b\" : \"2\" }";
        var doc = VamJsonDocument.Parse(text);
        var edited = doc.Set(Obj(doc), "a", "q\"r");
        Assert.Equal("{ \"a\" : \"q\\\"r\", \"b\" : \"2\" }", edited.Text);
        Assert.Equal("q\"r", Obj(edited).Text("a"));
    }

    [Fact]
    public void Comments_with_json_like_text_are_kept_and_ignored()
    {
        const string text = "{ // \"a\" : \"9\",\n \"a\" : /* \"x\" } */ \"1\", }";
        var doc = VamJsonDocument.Parse(text);
        Assert.Single(Obj(doc).Members);
        Assert.Equal("1", Obj(doc).Text("a"));
        Assert.Equal("{ // \"a\" : \"9\",\n \"a\" : /* \"x\" } */ \"2\", }", doc.Set(Obj(doc), "a", "2").Text);
    }

    [Fact]
    public void A_field_added_to_a_crlf_file_uses_crlf()
    {
        var text = SkinPresetTests.Synthetic().Replace("\n", "\r\n");
        var preset = SkinPreset.Parse(text);
        preset.Nails = "Red";
        var json = preset.ToJson();
        Assert.DoesNotContain(json.Replace("\r\n", ""), c => c == '\n' || c == '\r');
        Assert.Equal("Red", SkinPreset.Parse(json).Nails);
        using var parsed = JsonDocument.Parse(json);
    }

    [Fact]
    public void A_corrupt_ranges_file_falls_back_to_the_backup()
    {
        using var temp = new TempDirectory();
        var store = new SkinSliderRangeStore(temp.Path);
        store.Save(new SkinSliderRangeFile { Ranges = [new SkinSliderRange { Storable = "skin", Field = "Gloss", Min = 1, Max = 2 }] });
        store.Save(new SkinSliderRangeFile { Ranges = [new SkinSliderRange { Storable = "skin", Field = "Gloss", Min = 3, Max = 4 }] });
        File.WriteAllText(store.FilePath, "{ not json");

        var loaded = store.Load();

        Assert.Equal(DataFileLoadStatus.LoadedFromBackup, loaded.Status);
        Assert.Equal(1f, Assert.Single(loaded.Value.Ranges).Min);
    }

    [Fact]
    public void A_corrupt_ranges_file_without_backup_loads_empty()
    {
        using var temp = new TempDirectory();
        var store = new SkinSliderRangeStore(temp.Path);
        File.WriteAllText(store.FilePath, "{ \"schemaVersion\" : 1, \"ranges\" : [ null, { \"field\" : \"\" } ] }");
        Assert.Empty(store.Load().Value.Ranges);
        File.WriteAllText(store.FilePath, "garbage");
        Assert.Empty(store.Load().Value.Ranges);
    }

    [Fact]
    public void An_oversized_loose_preset_is_refused()
    {
        using var temp = new TempDirectory();
        var file = temp.Combine("big.vap");
        using (var stream = File.Create(file))
            stream.SetLength(SkinPreset.MaxPresetBytes + 1);
        Assert.Throws<InvalidDataException>(() => SkinPreset.Load(file));
    }
}
