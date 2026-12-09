using Markt.Core;
using Xunit;

public class StartModesTests
{
    [Theory]
    [InlineData("launcher", "launcher")]
    [InlineData("watch", "watch")]
    [InlineData("always", "always")]
    [InlineData(null, "watch")]
    [InlineData("", "watch")]
    [InlineData("startup", "watch")]          // an unknown or edited value falls back to the default (the helper)
    public void Unknown_values_mean_the_default(string? stored, string expected) =>
        Assert.Equal(expected, StartModes.Normalize(stored));

    [Fact]
    public void The_helper_is_the_default_because_the_other_modes_need_set_up()
    {
        Assert.Equal(StartModes.Watch, new MarktSettings().StartMode);
        Assert.False(new MarktSettings().StartModeChosen);       // so Markt may switch it on silently, once
    }

    [Fact]
    public void The_launcher_mode_registers_nothing_so_choosing_it_removes_the_entry()
    {
        Assert.Null(StartupEntry.CommandFor(StartModes.Launcher, @"C:\L\MarktLauncher.exe", @"C:\A\Markt.App.exe"));
    }

    [Fact]
    public void The_helper_mode_registers_the_launcher_in_watch_mode()
    {
        Assert.Equal("\"C:\\Program Files\\Markt\\MarktLauncher.exe\" --watch",
            StartupEntry.CommandFor(StartModes.Watch, @"C:\Program Files\Markt\MarktLauncher.exe", @"C:\A\Markt.App.exe"));
    }

    [Fact]
    public void The_always_on_mode_registers_markt_itself_hidden_in_the_tray()
    {
        Assert.Equal("\"C:\\Program Files\\Markt\\Markt.App.exe\" --tray",
            StartupEntry.CommandFor(StartModes.Always, @"C:\L\MarktLauncher.exe", @"C:\Program Files\Markt\Markt.App.exe"));
    }

    [Theory]
    [InlineData(StartModes.Watch, null, @"C:\A\Markt.App.exe")]
    [InlineData(StartModes.Watch, "  ", @"C:\A\Markt.App.exe")]
    [InlineData(StartModes.Always, @"C:\L\MarktLauncher.exe", null)]
    [InlineData(StartModes.Always, @"C:\L\MarktLauncher.exe", "")]
    public void A_program_file_that_is_not_known_registers_nothing(string mode, string? launcher, string? app)
    {
        Assert.Null(StartupEntry.CommandFor(mode, launcher, app));
    }
}
