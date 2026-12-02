using HostSwitch.Core;
using static HostSwitch.Core.Tests.H;

namespace HostSwitch.Core.Tests;

public class JsonTests
{
    [Fact]
    public void Export_then_import_round_trips_and_keeps_Korean_readable()
    {
        var json = HostSwitchJson.Serialize([E("10.150.108.31", "ms.intobe.kr", group: "11층 meristem")]);
        Assert.Contains("11층 meristem", json);
        var back = Assert.Single(HostSwitchJson.Parse(json, "x"));
        Assert.Equal(("10.150.108.31", "11층 meristem"), (back.Ip, back.Group));
    }

    [Fact]
    public void The_sample_file_in_the_repo_imports_as_three_entries_of_one_group()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "samples", "sample-11f-meristem.json");
        var entries = HostSwitchJson.Parse(File.ReadAllText(path), "견본");
        Assert.Equal(3, entries.Count);
        Assert.All(entries, e => Assert.Equal(("10.150.108.31", "11층 meristem"), (e.Ip, e.Group)));
        Assert.Equal(["ms.intobe.kr", "ms-api.intobe.kr", "ms-mockup.intobe.kr"], entries.Select(e => e.Names.Single()));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"entries\": []}")]
    [InlineData("{\"kind\": \"hostswitch\", \"format\": 99, \"entries\": []}")]
    [InlineData("{\"kind\": \"hostswitch\", \"format\": 1, \"entries\": [{\"ip\": \"1.2.3\", \"names\": [\"a.kr\"]}]}")]
    public void A_wrong_file_is_refused_with_a_message(string json)
    {
        var ex = Assert.Throws<HostSwitchException>(() => HostSwitchJson.Parse(json, "파일"));
        Assert.StartsWith("파일:", ex.UserMessage);
    }

    [Fact]
    public void Merge_skips_entries_already_in_the_list_and_sets_enabled_as_asked()
    {
        var current = new List<HostEntry> { E("1.1.1.1", "a.kr", on: true, group: "g") };
        var (merged, added, skipped) = HostSwitchJson.Merge(current, [E("1.1.1.1", "a.kr", group: "g"), E("2.2.2.2", "b.kr", on: true)], enable: false);
        Assert.Equal((2, 1, 1), (merged.Count, added, skipped));
        Assert.False(merged[1].Enabled);
        Assert.True(merged[0].Enabled);
        Assert.NotEqual(merged[0].Id, merged[1].Id);
    }
}
