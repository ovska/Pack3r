using Pack3r.Services;

namespace Pack3r.Tests;

public sealed class CompilerShaderTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("pack3r_compilershaders_");

    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public void Should_Find_All_Compiler_Shaders_Of_The_Map()
    {
        var scripts = _root.CreateSubdirectory("scripts");

        string[] files =
        [
            "q3map2_map.shader",
            "q3map_map.shader",
            "q3map_map_decals.shader",
            "Q3MAP2_MAP_other.shader",
            "q3map2_othermap.shader",
            "q3map2_map2.shader",
            "q3map_mapx_decals.shader",
            "q3map_map_decals.txt",
            "map.shader",
            "custom_q3map_map.shader",
        ];

        foreach (var file in files)
        {
            File.WriteAllText(Path.Combine(scripts.FullName, file), "");
        }

        var found = Packager.GetCompilerShaderFiles(_root.FullName, "map").Select(f => f.Name).ToArray();

        Assert.Equal(
            ["q3map2_map.shader", "Q3MAP2_MAP_other.shader", "q3map_map.shader", "q3map_map_decals.shader"],
            found);
    }

    [Fact]
    public void Should_Return_Nothing_Without_Scripts_Directory()
    {
        Assert.Empty(Packager.GetCompilerShaderFiles(_root.FullName, "map"));
    }
}
