using ModVault.Core;
using Xunit;

namespace ModVault.Tests;

public sealed class DependencyResolverTests
{
    private static ModEntry MakeMod(
        string id,
        string name,
        string version = "1.0.0",
        int loadOrder = 1,
        string requiresMod = "",
        string conflictsWith = "",
        string loadAfter = "",
        bool enabled = true) =>
        new(id, "g1", name, version, "General", enabled, loadOrder, requiresMod, conflictsWith, loadAfter, "", "sha", 1, "2026-01-01T00:00:00Z");

    [Theory]
    [InlineData("1.2.3", 1, 2, 3)]
    [InlineData("v2.5", 2, 5, 0)]
    [InlineData("3.0.1-beta.1", 3, 0, 1)]
    [InlineData("4", 4, 0, 0)]
    public void SemVer_ParsesValidVersions(string raw, int maj, int min, int pat)
    {
        Assert.True(SemVer.TryParse(raw, out var v));
        Assert.Equal(maj, v.Major);
        Assert.Equal(min, v.Minor);
        Assert.Equal(pat, v.Patch);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc.def")]
    public void SemVer_RejectsInvalidVersions(string raw)
    {
        Assert.False(SemVer.TryParse(raw, out _));
    }

    [Theory]
    [InlineData("1.5.0", ">=1.2.0", true)]
    [InlineData("1.1.9", ">=1.2.0", false)]
    [InlineData("1.9.9", "^1.2.0", true)]
    [InlineData("2.0.0", "^1.2.0", false)]
    [InlineData("1.2.8", "~1.2.3", true)]
    [InlineData("1.3.0", "~1.2.3", false)]
    [InlineData("1.5.0", ">=1.0.0 <2.0.0", true)]
    [InlineData("2.1.0", ">=1.0.0 <2.0.0", false)]
    [InlineData("1.0.0", "<=1.0.0", true)]
    [InlineData("1.0.1", "<=1.0.0", false)]
    public void SemVerRange_EvaluatesOperatorsAccurately(string actual, string range, bool expected)
    {
        Assert.Equal(expected, DependencyResolver.SatisfiesRange(actual, range));
    }

    [Fact]
    public void Resolve_DetectsMissingDependency()
    {
        var mods = new[] { MakeMod("m1", "DarkUI", "1.0.0", 1, requiresMod: "CoreLib >=1.0.0") };
        var res = DependencyResolver.Resolve(mods);
        Assert.True(res.Succeeded);
        Assert.Single(res.Warnings);
        Assert.Equal("MissingDependency", res.Warnings[0].Code);
        Assert.Equal("Error", res.Warnings[0].Severity);
    }

    [Fact]
    public void Resolve_DetectsVersionRangeMismatch()
    {
        var mods = new[]
        {
            MakeMod("m1", "CoreLib", "1.1.0", 1),
            MakeMod("m2", "DarkUI", "2.0.0", 2, requiresMod: "CoreLib >=1.5.0")
        };
        var res = DependencyResolver.Resolve(mods);
        Assert.Single(res.Warnings);
        Assert.Equal("VersionMismatch", res.Warnings[0].Code);
        Assert.Contains("1.1.0", res.Warnings[0].Message);
    }

    [Fact]
    public void Resolve_DetectsIncompatibleMods()
    {
        var mods = new[]
        {
            MakeMod("m1", "LightingA", "1.0.0", 1, conflictsWith: "LightingB"),
            MakeMod("m2", "LightingB", "1.0.0", 2)
        };
        var res = DependencyResolver.Resolve(mods);
        Assert.Single(res.Warnings);
        Assert.Equal("IncompatibleMod", res.Warnings[0].Code);
    }

    [Fact]
    public void Resolve_DetectsTwoNodeDependencyCycle()
    {
        var mods = new[]
        {
            MakeMod("m1", "Alpha", "1.0.0", 1, requiresMod: "Beta"),
            MakeMod("m2", "Beta", "1.0.0", 2, requiresMod: "Alpha")
        };
        var res = DependencyResolver.Resolve(mods);
        Assert.False(res.Succeeded);
        Assert.True(res.HasCycle);
        Assert.True(res.CyclePath.Count >= 3);
        Assert.Contains(res.Warnings, w => w.Code == "DependencyCycle");
    }

    [Fact]
    public void Resolve_DetectsThreeNodeCycleIncludingLoadAfter()
    {
        var mods = new[]
        {
            MakeMod("m1", "ModA", "1.0.0", 1, requiresMod: "ModB"),
            MakeMod("m2", "ModB", "1.0.0", 2, loadAfter: "ModC"),
            MakeMod("m3", "ModC", "1.0.0", 3, requiresMod: "ModA")
        };
        var res = DependencyResolver.Resolve(mods);
        Assert.False(res.Succeeded);
        Assert.True(res.HasCycle);
        Assert.Contains(res.Warnings, w => w.Code == "DependencyCycle");
    }

    [Fact]
    public void Resolve_SortsDiamondDagTopologically()
    {
        // Desired order: Base -> (Tex, Sound) -> Overhaul
        // Input in reverse load order to prove topological sort fixes it.
        var mods = new[]
        {
            MakeMod("m4", "Overhaul", "1.0.0", 1, requiresMod: "Tex >=1.0.0, Sound >=1.0.0"),
            MakeMod("m2", "Tex", "1.2.0", 2, requiresMod: "Base ^1.0.0"),
            MakeMod("m3", "Sound", "1.0.0", 3, requiresMod: "Base >=1.0.0"),
            MakeMod("m1", "Base", "1.4.0", 4)
        };
        var res = DependencyResolver.Resolve(mods);
        Assert.True(res.Succeeded);
        Assert.False(res.HasCycle);
        Assert.Empty(res.Warnings);
        Assert.Equal("m1", res.OrderedModIds[0]);
        Assert.Equal("m4", res.OrderedModIds[3]);
    }

    [Fact]
    public void Resolve_RespectsLoadAfterSoftRule()
    {
        var mods = new[]
        {
            MakeMod("m2", "PatchMod", "1.0.0", 1, loadAfter: "BasePack"),
            MakeMod("m1", "BasePack", "1.0.0", 2)
        };
        var res = DependencyResolver.Resolve(mods);
        Assert.True(res.Succeeded);
        Assert.Equal(new[] { "m1", "m2" }, res.OrderedModIds);
    }

    [Fact]
    public void Resolve_IgnoresDisabledModsInGraphAndWarnings()
    {
        var mods = new[]
        {
            MakeMod("m1", "DisabledBroken", "1.0.0", 1, requiresMod: "DoesNotExist", enabled: false),
            MakeMod("m2", "HealthyMod", "1.0.0", 2, enabled: true)
        };
        var res = DependencyResolver.Resolve(mods);
        Assert.True(res.Succeeded);
        Assert.Empty(res.Warnings);
        Assert.Single(res.OrderedModIds);
        Assert.Equal("m2", res.OrderedModIds[0]);
    }

    [Fact]
    public void ParseSpecs_HandlesMultipleCommaAndSemicolonSeparatedSpecs()
    {
        var specs = DependencyResolver.ParseSpecs("Core Framework >=1.2.0, UILib ^2.0.0; AudioBase");
        Assert.Equal(3, specs.Count);
        Assert.Equal("Core Framework", specs[0].TargetName);
        Assert.Equal(">=1.2.0", specs[0].VersionRange);
        Assert.Equal("UILib", specs[1].TargetName);
        Assert.Equal("^2.0.0", specs[1].VersionRange);
        Assert.Equal("AudioBase", specs[2].TargetName);
        Assert.True(string.IsNullOrEmpty(specs[2].VersionRange));
    }
}
