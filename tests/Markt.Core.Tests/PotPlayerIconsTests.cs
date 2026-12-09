using Markt.Core;
using Xunit;

public class PotPlayerIconsTests
{
    private sealed class FakeRegistry : IFileTypeRegistry
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> UserChoice { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string[]> OpenWith { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string? DefaultValue(string subKey) => Values.TryGetValue(subKey, out var v) ? v : null;
        public string? UserChoiceProgId(string extension) => UserChoice.TryGetValue(extension, out var v) ? v : null;
        public IReadOnlyList<string> OpenWithProgIds(string extension) => OpenWith.TryGetValue(extension, out var v) ? v : Array.Empty<string>();
    }

    private const string Exe = @"C:\Program Files\DAUM\PotPlayer\PotPlayerMini64.exe";
    private static readonly string Icon = $"\"{Exe}\",-110";

    [Fact]
    public void The_icon_of_the_program_id_windows_opens_the_type_with_is_used_when_it_is_potplayers()
    {
        var r = new FakeRegistry();
        r.UserChoice[".mp4"] = "PotPlayerMini64.mp4";
        r.Values[@"PotPlayerMini64.mp4\DefaultIcon"] = Icon;

        Assert.Equal(Icon, PotPlayerIcons.Find(".mp4", Exe, r));
    }

    [Fact]
    public void Another_programs_icon_is_never_used()
    {
        var r = new FakeRegistry();
        r.UserChoice[".mp4"] = "VLC.mp4";
        r.Values[@"VLC.mp4\DefaultIcon"] = @"C:\VLC\vlc.exe,0";
        r.Values[@"PotPlayerMini64.mp4\DefaultIcon"] = Icon;                    // found through the usual naming instead

        Assert.Equal(Icon, PotPlayerIcons.Find(".mp4", Exe, r));
    }

    [Fact]
    public void Our_own_program_ids_are_skipped_so_a_changed_potplayer_icon_is_picked_up_later()
    {
        var r = new FakeRegistry();
        r.UserChoice[".mkv"] = "Markt.PotPlayer.mkv";                           // the person chose us as the default
        r.Values[@"Markt.PotPlayer.mkv\DefaultIcon"] = "\"OLD\",-1";           // our copy from before PotPlayer was updated
        r.OpenWith[".mkv"] = new[] { "PotPlayerMini64.mkv" };
        r.Values[@"PotPlayerMini64.mkv\DefaultIcon"] = $"\"{Exe}\",-205";       // PotPlayer's current icon

        Assert.Equal($"\"{Exe}\",-205", PotPlayerIcons.Find("mkv", Exe, r));
    }

    [Fact]
    public void Open_with_lists_and_the_class_default_are_searched_too()
    {
        var r = new FakeRegistry();
        r.Values[".avi"] = "AviFile";                                           // the class default (not PotPlayer's)
        r.Values[@"AviFile\DefaultIcon"] = @"C:\Windows\wmp.dll,0";
        r.OpenWith[".avi"] = new[] { "SomethingElse", "PotPlayer.CustomAvi" };
        r.Values[@"PotPlayer.CustomAvi\DefaultIcon"] = $"\"{Exe}\",-300";

        Assert.Equal($"\"{Exe}\",-300", PotPlayerIcons.Find(".avi", Exe, r));
    }

    [Fact]
    public void The_applications_entry_is_the_next_best_thing()
    {
        var r = new FakeRegistry();
        r.Values[@"Applications\PotPlayerMini64.exe\DefaultIcon"] = $"\"{Exe}\",0";
        Assert.Equal($"\"{Exe}\",0", PotPlayerIcons.Find(".mov", null, r));
    }

    [Fact]
    public void With_nothing_registered_it_falls_back_to_potplayers_program_icon_or_to_nothing()
    {
        var r = new FakeRegistry();
        Assert.Equal($"\"{Exe}\",0", PotPlayerIcons.Find(".mov", Exe, r));
        Assert.Null(PotPlayerIcons.Find(".mov", null, r));
    }
}
