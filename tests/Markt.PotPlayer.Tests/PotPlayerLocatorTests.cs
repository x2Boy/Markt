using Markt.PotPlayer;
using Xunit;

public class PotPlayerLocatorTests
{
    private sealed class FakeProbe : IPotPlayerProbe
    {
        public HashSet<string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? Running { get; set; }
        public Dictionary<string, string> Registry { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Folders { get; } = new() { @"C:\Program Files", @"C:\Program Files (x86)" };

        public bool FileExists(string path) => Files.Contains(path);
        public string? RunningProcessPath() => Running;
        public string? RegistryString(string hive, string subKey, string? valueName) =>
            Registry.TryGetValue(hive + "|" + subKey, out var v) ? v : null;
        public IReadOnlyList<string> ProgramFolders() => Folders;
    }

    private const string Standard = @"C:\Program Files\DAUM\PotPlayer\PotPlayerMini64.exe";

    [Fact]
    public void The_path_the_person_chose_wins_when_it_exists()
    {
        var p = new FakeProbe { Running = @"D:\Run\PotPlayerMini64.exe" };
        p.Files.UnionWith(new[] { @"E:\Mine\PotPlayerMini64.exe", @"D:\Run\PotPlayerMini64.exe", Standard });
        Assert.Equal(@"E:\Mine\PotPlayerMini64.exe", PotPlayerLocator.Find(@"E:\Mine\PotPlayerMini64.exe", p));
    }

    [Fact]
    public void A_chosen_path_that_no_longer_exists_is_skipped_not_trusted()
    {
        var p = new FakeProbe { Running = @"D:\Run\PotPlayerMini64.exe" };
        p.Files.Add(@"D:\Run\PotPlayerMini64.exe");
        Assert.Equal(@"D:\Run\PotPlayerMini64.exe", PotPlayerLocator.Find(@"E:\Gone\PotPlayerMini64.exe", p));
    }

    [Fact]
    public void A_running_potplayer_is_found_before_the_registry_and_the_usual_folders()
    {
        var p = new FakeProbe { Running = @"D:\Run\PotPlayerMini64.exe" };
        p.Registry[@"HKCU|Software\Microsoft\Windows\CurrentVersion\App Paths\PotPlayerMini64.exe"] = @"F:\Reg\PotPlayerMini64.exe";
        p.Files.UnionWith(new[] { @"D:\Run\PotPlayerMini64.exe", @"F:\Reg\PotPlayerMini64.exe", Standard });
        Assert.Equal(@"D:\Run\PotPlayerMini64.exe", PotPlayerLocator.Find(null, p));
    }

    [Fact]
    public void The_registry_entry_is_used_and_its_quotes_are_removed()
    {
        var p = new FakeProbe();
        p.Registry[@"HKLM|Software\Microsoft\Windows\CurrentVersion\App Paths\PotPlayerMini64.exe"] = "\"F:\\Reg\\PotPlayerMini64.exe\"";
        p.Files.Add(@"F:\Reg\PotPlayerMini64.exe");
        Assert.Equal(@"F:\Reg\PotPlayerMini64.exe", PotPlayerLocator.Find("", p));
    }

    [Theory]
    [InlineData(@"C:\Program Files\DAUM\PotPlayer\PotPlayerMini64.exe")]
    [InlineData(@"C:\Program Files\PotPlayer64\PotPlayerMini64.exe")]
    [InlineData(@"C:\Program Files (x86)\DAUM\PotPlayer\PotPlayerMini.exe")]
    [InlineData(@"C:\Program Files\PotPlayer\PotPlayerMini64.exe")]
    public void The_usual_install_folders_are_checked(string installed)
    {
        var p = new FakeProbe();
        p.Files.Add(installed);
        Assert.Equal(installed, PotPlayerLocator.Find(null, p));
    }

    [Fact]
    public void Nothing_found_gives_null()
    {
        Assert.Null(PotPlayerLocator.Find(null, new FakeProbe()));
    }

    [Fact]
    public void The_64_bit_program_is_preferred_over_the_32_bit_one_in_the_same_folder()
    {
        var p = new FakeProbe();
        p.Files.UnionWith(new[] { @"C:\Program Files\DAUM\PotPlayer\PotPlayerMini.exe", Standard });
        Assert.Equal(Standard, PotPlayerLocator.Find(null, p));
    }

    [Fact]
    public void Candidates_have_no_repeats_even_when_the_same_place_is_found_twice()
    {
        var p = new FakeProbe { Running = Standard.ToLowerInvariant() };
        var all = PotPlayerLocator.Candidates(Standard, p).ToList();
        Assert.Equal(all.Count, all.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }
}
