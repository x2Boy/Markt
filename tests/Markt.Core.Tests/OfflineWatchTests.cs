using Markt.Core;
using Markt.Identification;
using Markt.Identification.Matching;
using Markt.PotPlayer;
using Markt.Trakt;
using Xunit;

public sealed class MemoryOfflineStore(params OfflineWatch[] initial) : IOfflineStore
{
    public List<OfflineWatch> Saved { get; private set; } = initial.ToList();
    public IReadOnlyList<OfflineWatch> Load() => Saved.ToList();
    public void Save(IReadOnlyList<OfflineWatch> items) => Saved = items.ToList();
}

public sealed class FixedTime(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

public sealed class FakeConfirm(bool answer) : IOfflineConfirm
{
    public List<(OfflineWatch Watch, MediaIdentity Identity)> Asked { get; } = new();
    public Dictionary<OfflineWatch, IPrompt> Prompts { get; } = new();
    public IPrompt? PromptFor(OfflineWatch watch) => Prompts.GetValueOrDefault(watch);
    public Task<bool> ConfirmAsync(OfflineWatch watch, MediaIdentity identity, CancellationToken ct)
    {
        Asked.Add((watch, identity));
        return Task.FromResult(answer);
    }
}

public class OfflineWatchTests
{
    private static readonly DateTimeOffset Last = new(2026, 12, 6, 22, 40, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 6, 0, 0, TimeSpan.Zero);
    private const string File1 = "Killing.Eve.S03E01.1080p.BluRay.mp4";

    private static OfflineWatch Watch(string title = File1 + " - PotPlayer", double progress = 98, double played = 2400, double duration = 2520) =>
        new(title, duration, progress, played, Last);

    // ---- what is worth keeping ----
    [Fact]
    public void A_watch_counts_like_trakts_own_rule()
    {
        Assert.True(OfflineRules.IsWorthKeeping(Watch(), 0.5));
        Assert.False(OfflineRules.IsWorthKeeping(Watch(progress: 40), 0.5));                  // not watched to the end
        Assert.False(OfflineRules.IsWorthKeeping(Watch(played: 300), 0.5));                   // jumped to the end
        Assert.True(OfflineRules.IsWorthKeeping(Watch(played: 300), 0));                      // guard switched off
        Assert.False(OfflineRules.IsWorthKeeping(Watch(duration: 0), 0.5));
        Assert.False(OfflineRules.IsWorthKeeping(Watch(title: "PotPlayer"), 0.5));
    }

    [Fact]
    public void The_file_name_is_what_potplayer_shows_without_its_own_suffix() =>
        Assert.Equal(File1, Watch().FileName);

    // ---- the notes ----
    [Fact]
    public void Notes_survive_a_restart_oldest_first_and_the_same_watch_is_only_noted_once()
    {
        var store = new MemoryOfflineStore();
        var notes = new OfflineWatches(store, new FixedTime(Now));
        notes.Add(Watch() with { EndedAt = Last.AddHours(1) });
        notes.Add(Watch("Other.2020.mkv - PotPlayer"));
        notes.Add(Watch("Other.2020.mkv - PotPlayer") with { EndedAt = Last.AddSeconds(20) });     // same file, same moment

        var again = new OfflineWatches(store, new FixedTime(Now));
        Assert.Equal(2, again.Count);
        Assert.Equal("Other.2020.mkv", again.Items[0].FileName);
    }

    [Fact]
    public void Old_notes_are_dropped()
    {
        var old = Watch() with { EndedAt = Now.AddDays(-61) };
        var notes = new OfflineWatches(new MemoryOfflineStore(old, Watch("New.2020.mkv - PotPlayer")), new FixedTime(Now));
        Assert.Equal("New.2020.mkv", Assert.Single(notes.Items).FileName);
    }

    [Fact]
    public void The_json_store_round_trips_and_a_damaged_file_means_nothing_noted()
    {
        var path = Path.Combine(Path.GetTempPath(), "markt-offline-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new JsonOfflineStore(path);
            Assert.Empty(store.Load());
            store.Save(new[] { Watch() });
            Assert.Equal(Watch(), Assert.Single(store.Load()));
            File.WriteAllText(path, "{ not json");
            Assert.Empty(store.Load());
        }
        finally { File.Delete(path); }
    }

    // ---- recording them ----
    private sealed class Rig
    {
        public Harness H { get; } = new();
        public OfflineWatches Notes { get; }
        public FakeHistory History { get; } = new();
        public MemoryPendingStore PendingStore { get; } = new();
        public PendingManager Pending { get; }
        public FakeConfirm Confirm { get; }
        public OfflineReconciler Reconciler { get; }
        public List<OfflineRecorded> Recorded { get; } = new();

        public Rig(bool confirms = true, params OfflineWatch[] notes)
        {
            H.SeedKillingEve();
            H.Locator.Paths = new List<string> { @"D:\TV\Killing Eve\Season 03\" + File1 };
            Notes = new OfflineWatches(new MemoryOfflineStore(notes), new FixedTime(Now));
            Pending = new PendingManager(PendingStore, History);
            Confirm = new FakeConfirm(confirms);
            Reconciler = new OfflineReconciler(Notes, H.Service, Confirm, Pending);
            Reconciler.Recorded += Recorded.Add;
        }
    }

    [Fact]
    public async Task A_confirmed_watch_is_recorded_with_the_time_it_was_watched_not_now()
    {
        var rig = new Rig(true, Watch());

        Assert.True(await rig.Reconciler.RunOnceAsync(CancellationToken.None));

        var asked = Assert.Single(rig.Confirm.Asked);
        Assert.Equal(new EpisodeTarget(777), asked.Identity.Target);
        Assert.Equal((new EpisodeTarget(777), Last), Assert.Single(rig.History.Added));
        Assert.Equal(RecoveryOutcome.Delivered, Assert.Single(rig.Recorded).Outcome);
        Assert.Equal(0, rig.Notes.Count);
        Assert.Empty(rig.PendingStore.Saved);
        Assert.NotNull(rig.H.Memory.Get(@"D:\TV\Killing Eve\Season 03\" + File1)?.Identity);    // remembered only after the person agreed
    }

    [Fact]
    public async Task A_declined_watch_is_dropped_and_nothing_is_sent_or_remembered()
    {
        var rig = new Rig(false, Watch());

        Assert.True(await rig.Reconciler.RunOnceAsync(CancellationToken.None));

        Assert.Single(rig.Confirm.Asked);
        Assert.Empty(rig.History.Added);
        Assert.Empty(rig.Recorded);
        Assert.Equal(0, rig.Notes.Count);
        Assert.Null(rig.H.Memory.Get(@"D:\TV\Killing Eve\Season 03\" + File1));
    }

    [Fact]
    public async Task Without_a_connection_the_note_stays_for_the_next_try()
    {
        var rig = new Rig(true, Watch());
        var failing = new OfflineReconciler(rig.Notes,
            new IdentificationService(new ThrowingLookup(), rig.H.Locator, rig.H.Memory, rig.H.Prompt, rig.H.Sequences, () => new TrackingSettings()),
            rig.Confirm, rig.Pending);

        Assert.False(await failing.RunOnceAsync(CancellationToken.None));

        Assert.Equal(1, rig.Notes.Count);
        Assert.Empty(rig.Confirm.Asked);
    }

    private sealed class ThrowingLookup : ITraktLookup
    {
        public Task<IReadOnlyList<Candidate>> SearchAsync(string query, SearchKinds kinds, CancellationToken ct) => throw new HttpRequestException("offline");
        public Task<EpisodeInfo?> GetEpisodeAsync(int showTraktId, int season, int number, CancellationToken ct) => throw new HttpRequestException("offline");
    }

    [Fact]
    public async Task What_the_person_picked_in_the_search_popup_needs_no_second_question()
    {
        var rig = new Rig(false, Watch("1803668.mp4 - PotPlayer"));          // a name with no usable title: the person is asked to search
        rig.H.Prompt.Answer(new ChoseCandidate(Harness.KillingEve, 3, 1));

        await rig.Reconciler.RunOnceAsync(CancellationToken.None);

        Assert.Single(rig.H.Prompt.Requests);
        Assert.Empty(rig.Confirm.Asked);
        Assert.Equal((new EpisodeTarget(777), Last), Assert.Single(rig.History.Added));
    }

    private sealed class AnswerPrompt(PromptResult result) : IPrompt
    {
        public int Asked { get; private set; }
        public Task<PromptResult> AskAsync(ConfirmationRequest request, CancellationToken ct) { Asked++; return Task.FromResult(result); }
    }

    [Fact]
    public async Task The_question_for_an_offline_watch_goes_to_its_own_card_not_to_the_live_popup()
    {
        var note = Watch("1803668.mp4 - PotPlayer");
        var rig = new Rig(false, note);
        var card = new AnswerPrompt(new ChoseCandidate(Harness.KillingEve, 3, 1));
        rig.Confirm.Prompts[note] = card;

        await rig.Reconciler.RunOnceAsync(CancellationToken.None);

        Assert.Equal(1, card.Asked);
        Assert.Empty(rig.H.Prompt.Requests);                                           // the live popup never opened
        Assert.Equal((new EpisodeTarget(777), Last), Assert.Single(rig.History.Added));
    }

    [Fact]
    public async Task Declining_in_the_search_card_drops_the_note_and_does_not_ignore_the_file_for_the_future()
    {
        var note = Watch("1803668.mp4 - PotPlayer");
        var rig = new Rig(false, note);
        rig.Confirm.Prompts[note] = new AnswerPrompt(new Declined());

        await rig.Reconciler.RunOnceAsync(CancellationToken.None);

        Assert.Equal(0, rig.Notes.Count);
        Assert.Empty(rig.History.Added);
        Assert.DoesNotContain(rig.H.Memory.All(), kv => kv.Value.Ignored);
    }

    [Fact]
    public async Task Several_offline_watches_are_all_asked_about_in_one_pass()
    {
        var a = Watch();
        var b = Watch("1803668.mp4 - PotPlayer");
        var rig = new Rig(true, a, b);
        rig.Confirm.Prompts[b] = new AnswerPrompt(new ChoseCandidate(Harness.KillingEve, 3, 1));

        Assert.True(await rig.Reconciler.RunOnceAsync(CancellationToken.None));

        Assert.Equal(2, rig.History.Added.Count);                                      // both were looked up and recorded in the same pass
        Assert.Equal(0, rig.Notes.Count);
    }

    [Fact]
    public void The_log_says_why_a_watch_was_not_noted()
    {
        var jumped = OfflineRules.WhyNotKept(Watch(played: 30), 0.05);
        Assert.Contains("really played", jumped);
        Assert.Contains("not noted", OfflineRules.WhyNotKept(Watch(progress: 40), 0.5));
    }

    [Fact]
    public async Task A_note_nobody_could_identify_is_asked_about_a_few_times_then_dropped()
    {
        var rig = new Rig(true, Watch("1803668.mp4 - PotPlayer"));            // the question is closed every time (nothing answers it)
        for (var i = 1; i < OfflineReconciler.MaxAsks; i++)
        {
            await rig.Reconciler.RunOnceAsync(CancellationToken.None);
            Assert.Equal(1, rig.Notes.Count);
        }
        await rig.Reconciler.RunOnceAsync(CancellationToken.None);
        Assert.Equal(0, rig.Notes.Count);
        Assert.Empty(rig.History.Added);
    }

    [Fact]
    public async Task The_loop_waits_while_a_video_is_being_identified_and_while_the_option_is_off()
    {
        var rig = new Rig(true, Watch());
        using var cts = new CancellationTokenSource();
        var busy = true;
        var loop = rig.Reconciler.RunLoopAsync(() => true, () => busy, cts.Token, TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(5));

        await Task.Delay(80);
        Assert.Equal(1, rig.Notes.Count);                    // nothing happened yet
        busy = false;
        for (var i = 0; i < 100 && rig.Notes.Count > 0; i++) await Task.Delay(10);
        cts.Cancel();
        await loop;

        Assert.Equal(0, rig.Notes.Count);
        Assert.Single(rig.History.Added);
    }
}
