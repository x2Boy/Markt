using Markt.Core;
using Xunit;

public class LauncherRegistrationTests
{
    private const string Launcher = @"C:\Apps\Markt\MarktLauncher.exe";
    private static string? NoIcon(string ext) => null;
    private static string? PurpleOrBlue(string ext) => ext == ".mp4" ? "\"C:\\PotPlayer\\PotPlayerMini64.exe\",-110" : "\"C:\\PotPlayer\\PotPlayerMini64.exe\",-120";

    [Fact]
    public void Extensions_are_cleaned_and_listed_once()
    {
        var clean = LauncherRegistration.NormalizeExtensions(new[] { ".MKV", "mkv", " .mp4 ", "", ".", "a b", "waytoolongextension", "m4v" });
        Assert.Equal(new[] { ".mkv", ".mp4", ".m4v" }, clean);
    }

    [Fact]
    public void The_plan_opens_files_through_the_launcher_with_the_file_as_its_argument()
    {
        var plan = LauncherRegistration.Plan(Launcher, new[] { ".mkv" }, NoIcon);

        Assert.All(plan.Where(w => w.Key.EndsWith(@"\shell\open\command")), w =>
        {
            Assert.Null(w.Name);                                                          // the key's default value
            Assert.Equal("\"C:\\Apps\\Markt\\MarktLauncher.exe\" \"%1\"", w.Value);       // quoted, so spaces in paths are fine
        });
        Assert.Contains(plan, w => w.Name == "FriendlyAppName" && w.Value == "PotPlayer (with Markt)");
    }

    [Fact]
    public void Every_type_gets_its_own_program_id_with_potplayers_icon_for_that_type()
    {
        var plan = LauncherRegistration.Plan(Launcher, new[] { ".mkv", ".mp4" }, PurpleOrBlue);

        Assert.Contains(plan, w => w.Key == @"Software\Classes\Markt.PotPlayer.mp4\DefaultIcon" && w.Value!.EndsWith(",-110"));
        Assert.Contains(plan, w => w.Key == @"Software\Classes\Markt.PotPlayer.mkv\DefaultIcon" && w.Value!.EndsWith(",-120"));
        Assert.Contains(plan, w => w.Key.EndsWith(@"\SupportedTypes") && w.Name == ".mkv");
    }

    [Fact]
    public void Each_type_is_listed_under_open_with_as_an_empty_value_which_is_how_windows_wants_it()
    {
        var plan = LauncherRegistration.Plan(Launcher, new[] { ".mkv" }, NoIcon);

        var listed = Assert.Single(plan, w => w.Key == @"Software\Classes\.mkv\OpenWithProgids");
        Assert.Equal("Markt.PotPlayer.mkv", listed.Name);
        Assert.Null(listed.Value);                                                        // REG_NONE
    }

    [Fact]
    public void A_type_without_a_known_potplayer_icon_gets_the_launchers_own_icon_not_nothing()
    {
        var plan = LauncherRegistration.Plan(Launcher, new[] { ".mkv" }, NoIcon);
        var icon = Assert.Single(plan, w => w.Key == @"Software\Classes\Markt.PotPlayer.mkv\DefaultIcon");
        Assert.Equal("\"C:\\Apps\\Markt\\MarktLauncher.exe\",0", icon.Value);
    }

    [Fact]
    public void Everything_is_written_under_the_current_user_only()
    {
        var plan = LauncherRegistration.Plan(Launcher, new[] { ".mkv" }, PurpleOrBlue);
        Assert.All(plan, w => Assert.StartsWith(@"Software\Classes\", w.Key));          // HKCU\Software\Classes: no administrator rights
    }

    [Fact]
    public void Removing_undoes_exactly_what_was_added_including_the_entry_older_versions_wrote()
    {
        var removal = LauncherRegistration.Removal(new[] { ".mkv", ".mp4" });

        Assert.Contains(@"Software\Classes\Applications\MarktLauncher.exe", removal.Keys);
        Assert.Contains(@"Software\Classes\Markt.PotPlayer.mkv", removal.Keys);
        Assert.Contains(@"Software\Classes\Markt.PotPlayer.mp4", removal.Keys);
        Assert.Contains(@"Software\Classes\.mkv\OpenWithList\MarktLauncher.exe", removal.Keys);        // v0.12 / v0.13
        Assert.Contains(new RegistryValueRemoval(@"Software\Classes\.mp4\OpenWithProgids", "Markt.PotPlayer.mp4"), removal.Values);
    }

    [Fact]
    public void Cleaning_up_unwanted_types_keeps_the_wanted_ones_and_the_application_entry()
    {
        var removal = LauncherRegistration.RemovalOfUnwanted(new[] { ".mkv", ".mp4" });

        Assert.DoesNotContain(@"Software\Classes\Markt.PotPlayer.mkv", removal.Keys);
        Assert.DoesNotContain(@"Software\Classes\Applications\MarktLauncher.exe", removal.Keys);
        Assert.Contains(@"Software\Classes\Markt.PotPlayer.avi", removal.Keys);                       // a known type that is no longer wanted
        Assert.DoesNotContain(removal.Values, v => v.Name == "Markt.PotPlayer.mp4");
    }

    [Fact]
    public void A_new_settings_object_leaves_the_potplayer_path_empty_meaning_automatic()
    {
        var settings = new MarktSettings();
        Assert.Equal("", settings.PotPlayerPath);
        Assert.False(settings.StartModeChosen);                                           // so the recommendation is shown once
    }
}
