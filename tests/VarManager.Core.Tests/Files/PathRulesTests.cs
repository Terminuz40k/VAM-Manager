using VarManager.Core.Files;

namespace VarManager.Core.Tests.Files;

public class PathRulesTests
{
    [Theory]
    [InlineData(@"C:\Archive\Kestrel\a.var", @"D:\Archive\Kestrel\a.var", false)]
    [InlineData(@"C:\Archive\misc\a.var", @"C:\Archive\Kestrel\a.var", true)]
    [InlineData(@"c:\Archive\a.var", @"C:\Other\a.var", true)]
    [InlineData(@"\\server\share\a.var", @"\\server\share\b\a.var", true)]
    [InlineData(@"\\server\share\a.var", @"\\server\other\a.var", false)]
    [InlineData(@"\\server\share\a.var", @"C:\share\a.var", false)]
    public void SameVolume_compares_the_path_roots_ignoring_case(string a, string b, bool expected) =>
        Assert.Equal(expected, PathRules.SameVolume(a, b));

    [Theory]
    [InlineData(@"E:\Kestrel\a.var", @"E:\", true)]
    [InlineData(@"E:\a.var", @"E:\", true)]
    [InlineData(@"E:\", @"E:\", true)]
    [InlineData(@"D:\Kestrel\a.var", @"E:\", false)]
    [InlineData(@"E:\Archive\Kestrel\a.var", @"E:\Archive", true)]
    [InlineData(@"E:\Archive\Kestrel\a.var", @"e:\archive\", true)]
    [InlineData(@"E:\Archive", @"E:\Archive\", true)]
    [InlineData(@"E:\ArchiveOld\a.var", @"E:\Archive", false)]
    [InlineData(@"\\server\share\a.var", @"\\server\share", true)]
    [InlineData(@"\\server\share\a.var", @"\\server\share\", true)]
    [InlineData(@"\\server\other\a.var", @"\\server\share\", false)]
    public void IsSameOrInside_handles_drive_roots_trailing_separators_and_case(string path, string folder, bool expected) =>
        Assert.Equal(expected, PathRules.IsSameOrInside(path, folder));
}
