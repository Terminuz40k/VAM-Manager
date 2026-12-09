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
}
