using System.Text.Json;
using Markt.Core;
using Markt.Identification;
using Markt.PotPlayer;
using Markt.Trakt;

// Markt, console edition: watches PotPlayer, identifies what you play, scrobbles to Trakt, exits when PotPlayer closes.
//   dotnet run --project tools\Markt.Run -- [--streams] [--min-minutes 15] [--min-played 0.5] [--folder D:\Movies]... [--wait-seconds 120]
Console.OutputEncoding = System.Text.Encoding.UTF8;   // the check marks in the notification previews

// Your saved choices (%LOCALAPPDATA%\Markt\app-settings.json) are the defaults; flags override them for this run. Add --save to keep them.
var settingsStore = new JsonSettingsStore();
var appSettings = settingsStore.Load();
var streams = args.Contains("--streams") || appSettings.TrackStreams;
var minMinutes = ArgValue("--min-minutes") is { } mm && double.TryParse(mm, System.Globalization.CultureInfo.InvariantCulture, out var m) ? m : appSettings.MinimumMinutes;
var wait = ArgValue("--wait-seconds") is { } ws && int.TryParse(ws, out var w) ? w : 120;
var minPlayed = ArgValue("--min-played") is { } mp && double.TryParse(mp, System.Globalization.CultureInfo.InvariantCulture, out var mpv) ? mpv : appSettings.MinPlayedFraction;
var folders = new List<string>(appSettings.WatchedFolders);
for (var i = 0; i < args.Length - 1; i++) if (args[i] == "--folder") folders.Add(args[i + 1]);
if (args.Contains("--save"))
{
    appSettings = appSettings with { TrackStreams = streams, MinimumMinutes = minMinutes, MinPlayedFraction = minPlayed, WatchedFolders = folders.Distinct().ToList() };
    settingsStore.Save(appSettings);
    Console.WriteLine("Saved these choices as your defaults.");
}

var saved = TraktSettings.Load();
if (saved is null) { Console.WriteLine("Run the Trakt tool's 'setup' and 'login' first (see docs\\TRAKT-SETUP.md)."); return 1; }

var options = saved.ToOptions();
var http = TraktHttp.CreateClient(options);
var store = new DpapiTokenStore();
var tokens = new TraktTokenManager(store, new TraktAuthClient(http, options));
var api = new TraktApiClient(http, tokens);

try { await tokens.GetAccessTokenAsync(); }
catch (NotSignedInException) { Console.WriteLine("Not signed in to Trakt. Run the Trakt tool's 'login' first."); return 1; }
catch (ReauthenticationRequiredException) { Console.WriteLine("Your Trakt sign-in expired. Run the Trakt tool's 'login' again."); return 1; }
catch (HttpRequestException) { Console.WriteLine("Could not reach Trakt right now; continuing (will retry when needed)."); }

var tracking = appSettings.ToTracking() with
{
    TrackStreams = streams,
    MinimumDuration = TimeSpan.FromMinutes(minMinutes),
    WatchedFolders = folders,
};
var presenter = new StatusPresenter();

var coordinator = new ScrobbleCoordinator(new TraktScrobbleSender(api), new ScrobbleSettings { MinPlayedFraction = minPlayed });
var pending = new PendingManager(new JsonPendingStore(), new TraktHistory(api));
coordinator.PendingChanged += () => { foreach (var p in coordinator.TakePending()) pending.Add(p); };
var identifier = new IdentificationService(new TraktLookup(api), new RegistryFileLocator(), new JsonIdentityMemory(),
    new ConsolePrompt(presenter.SetConfirmationPending), new SequenceMemory(), () => tracking);
var engine = new MarktEngine(new PotPlayerClient(), coordinator, identifier);

engine.Log += msg => Console.WriteLine($"[{DateTime.Now:T}] {msg}");
engine.Identification += rep => Console.WriteLine($"[{DateTime.Now:T}] {DescribeOutcome(rep.Outcome)}");
coordinator.Notice += n => Console.WriteLine($"[{DateTime.Now:T}] {DescribeNotice(n)}");

// What the real window will show: the same texts, printed here so they can be checked before any UI exists.
engine.Identification += rep => presenter.OnIdentification(rep, DateTimeOffset.UtcNow);
coordinator.Notice += n => presenter.OnNotice(n, DateTimeOffset.UtcNow);
engine.Polled += poll => presenter.OnPoll(poll, coordinator.State, DateTimeOffset.UtcNow);
presenter.NotificationRaised += n => Console.WriteLine(
    $"[{DateTime.Now:T}] [NOTIFICATION, {n.DisplaySeconds}s]{Environment.NewLine}    " + n.ToPlainText().Replace(Environment.NewLine, Environment.NewLine + "    "));
presenter.TrayChanged += t => Console.WriteLine($"[{DateTime.Now:T}] [TRAY ICON] {t}");

Console.WriteLine($"Markt is running. Tracking: videos >= {minMinutes:0.#} min, streams {(streams ? "ON" : "off")}, " +
                  $"{(folders.Count == 0 ? "all folders" : string.Join(", ", folders))}; counts as watched only if >= {minPlayed:P0} was actually played. " +
                  "Waiting for PotPlayer (Ctrl+C to quit).");

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

// Anything that could not be delivered earlier (offline, crash, restart): check Trakt and deliver, without blocking startup.
var startupRecovery = pending.Items.Count > 0 ? Task.Run(() => RecoverAndReportAsync(CancellationToken.None)) : Task.CompletedTask;

try { await engine.RunAsync(TimeSpan.FromSeconds(wait), cts.Token); }
catch (OperationCanceledException) { }

await startupRecovery;
foreach (var p in coordinator.TakePending()) pending.Add(p);
if (pending.Items.Count > 0)
{
    Console.WriteLine($"{pending.Items.Count} finished item(s) still need to reach Trakt; trying once more...");
    using var last = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    await RecoverAndReportAsync(last.Token);
    if (pending.Items.Count > 0)
        Console.WriteLine($"{pending.Items.Count} item(s) saved; Markt will deliver them the next time it runs.");
}
Console.WriteLine("PotPlayer closed. Markt exits.");
return 0;

async Task RecoverAndReportAsync(CancellationToken ct)
{
    var report = await pending.RecoverAsync(ct);
    foreach (var item in report.Items)
        Console.WriteLine($"[{DateTime.Now:T}] " + item.Outcome switch
        {
            RecoveryOutcome.AlreadyOnTrakt => $"Already on Trakt, no duplicate added: {Label(item.Item.Identity)}",
            RecoveryOutcome.Delivered => $"Delivered to Trakt with its original watch time: {Label(item.Item.Identity)}",
            RecoveryOutcome.Dropped => $"Trakt would not accept it, so it was dropped: {Label(item.Item.Identity)}",
            _ => $"Still waiting for Trakt: {Label(item.Item.Identity)}",
        });
}

string? ArgValue(string name)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

static string Label(MediaIdentity i) => i.Season is { } s && i.Episode is { } e
    ? $"{i.Title} S{s:00}E{e:00}{(i.EpisodeTitle is { Length: > 0 } t ? " - " + t : "")}"
    : $"{i.Title}{(i.Year is { } y ? $" ({y})" : "")}";

static string DescribeOutcome(IdentificationOutcome o) => o switch
{
    Identified { Source: "memory" } d => $"Identified (remembered): {Label(d.Identity)}",
    Identified d => $"Identified: {Label(d.Identity)}{(d.Confidence is { } c ? $" ({c:0}% match)" : "")} [{d.Source}]",
    Skipped s => $"Ignored this video ({s.Reason}). Nothing was sent.",
    Unidentified u => $"Not identified ({u.Reason}) Nothing was sent to your Trakt history.",
    _ => o.ToString() ?? "",
};

static string DescribeNotice(CoordinatorNotice n) => n.Kind switch
{
    NoticeKind.SyncActive => $"Trakt synchronization active: {(n.Identity is { } i ? Label(i) : "")}",
    NoticeKind.WatchedRecorded => $"Marked as watched on Trakt: {(n.Identity is { } i ? Label(i) : "")}",
    NoticeKind.NotMarkedWatched => n.Detail ?? "Not marked as watched.",
    NoticeKind.SyncUnavailable => "Trakt connection unavailable (identification is unaffected).",
    NoticeKind.SignInRequired => "Trakt sign-in required: run the Trakt tool's 'login'.",
    NoticeKind.ItemRejected => n.Detail ?? "Trakt did not accept this item.",
    NoticeKind.LiveUpdateRejected => n.Detail ?? "Trakt did not accept a live update.",
    _ => n.Kind.ToString(),
};
