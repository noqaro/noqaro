using System.Globalization;
using Microsoft.Extensions.Logging.Abstractions;
using Noqaro.Extensibility;
using Noqaro.Workbench.Notifications;
using Xunit;

namespace Noqaro.Tests;

public sealed class NotificationLifecycleTests
{
    [Fact]
    public void Post_Static_AppearsInTimelineAndFloating_AndAutoCollapsesToDrawerOnly()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero));
        using var svc = new NotificationService(NullLogger<NotificationService>.Instance, clock);

        var id = svc.Post("Saved", "Document saved.", NotificationSeverity.Success);

        var s1 = svc.Current;
        Assert.Single(s1.Timeline, r => r.Id == id);
        Assert.Single(s1.Floating, r => r.Id == id);
        Assert.Equal(NotificationIndicatorKind.Normal, s1.Indicator);

        // Advance past 6s auto-collapse for Info/Success
        clock.Advance(TimeSpan.FromSeconds(7));

        var s2 = svc.Current;
        Assert.Empty(s2.Floating);
        Assert.Single(s2.Timeline, r => r.Id == id);
        Assert.Equal(NotificationIndicatorKind.Normal, s2.Indicator);
    }

    [Fact]
    public void Post_Transient_DropsFromEverywhereOnAutoCollapse_AndDropsSilentlyWhenDrawerOpen()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero));
        using var svc = new NotificationService(NullLogger<NotificationService>.Instance, clock);

        svc.Post("Copied", new NotificationOptions { Display = NotificationDisplay.Transient });
        Assert.Single(svc.Current.Floating);
        Assert.Empty(svc.Current.Timeline);

        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Empty(svc.Current.Floating);
        Assert.False(svc.Current.HasDrawerItems);

        svc.SetDrawerOpen(true);
        svc.Post("Ignored", new NotificationOptions { Display = NotificationDisplay.Transient });
        Assert.Empty(svc.Current.Floating);
        Assert.False(svc.Current.HasDrawerItems);
    }

    [Fact]
    public void SetDrawerOpen_MarksUnreadAsRead_AndHidesFloatingBalloons()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero));
        using var svc = new NotificationService(NullLogger<NotificationService>.Instance, clock);

        svc.Post("Error happened", severity: NotificationSeverity.Error);
        Assert.Equal(NotificationIndicatorKind.Important, svc.Current.Indicator);
        Assert.Single(svc.Current.Floating);

        svc.SetDrawerOpen(true);
        Assert.Empty(svc.Current.Floating);
        Assert.Equal(NotificationIndicatorKind.None, svc.Current.Indicator);
        Assert.Single(svc.Current.Timeline);
        Assert.True(svc.Current.Timeline[0].IsRead);
    }

    [Fact]
    public void Track_FastActivityCompletingWithinDebounce_FinalizesSilently()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero));
        using var svc = new NotificationService(NullLogger<NotificationService>.Instance, clock);

        using (var live = svc.Track("Quick index"))
        {
            Assert.Empty(svc.Current.Active);
            Assert.Empty(svc.Current.Floating);
            live.Complete("Done");
        }

        Assert.Empty(svc.Current.Active);
        Assert.Empty(svc.Current.Timeline);
        Assert.Empty(svc.Current.Floating);
    }

    [Fact]
    public void Track_LongActivity_RevealsAfterDebounce_SupportsProgressAndCancel_AndMovesToTimelineOnComplete()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero));
        using var svc = new NotificationService(NullLogger<NotificationService>.Instance, clock);

        using var live = svc.Track("Syncing", new LiveNotificationOptions { IsCancellable = true });
        clock.Advance(TimeSpan.FromMilliseconds(400));

        Assert.Single(svc.Current.Active, r => r.Id == live.Id);
        Assert.Single(svc.Current.Floating, r => r.Id == live.Id);

        live.Report(1, 2, "Halfway");
        var active = Assert.IsType<ActiveLifecycle>(svc.Current.Active[0].Lifecycle.Value);
        Assert.Equal(0.5, active.Progress);
        Assert.Equal("Halfway", svc.Current.Active[0].Message);

        Assert.True(svc.Cancel(live.Id));
        Assert.True(live.CancellationToken.IsCancellationRequested);

        live.Complete("Finished");
        Assert.Empty(svc.Current.Active);
        Assert.Single(svc.Current.Timeline, r => r.Id == live.Id);
    }

    [Fact]
    public void Track_FastFailure_StillSurfacesInTimelineEvenBeforeDebounce()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero));
        using var svc = new NotificationService(NullLogger<NotificationService>.Instance, clock);

        using var live = svc.Track("Connect");
        live.Fail("Connection refused");

        Assert.Empty(svc.Current.Active);
        Assert.Single(svc.Current.Timeline, r => r.Id == live.Id && r.Message == "Connection refused");
        Assert.Equal(NotificationIndicatorKind.Important, svc.Current.Indicator);
    }

    [Fact]
    public async Task AskAsync_ReturnsChosenActionId_AndDismissedWhenDismissed()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero));
        using var svc = new NotificationService(NullLogger<NotificationService>.Instance, clock);

        var promptTask = svc.AskAsync(
            "Reload?",
            [new NotificationChoice("yes", "Yes", isPrimary: true), new NotificationChoice("no", "No")],
            ct: ct);

        var id = Assert.Single(svc.Current.Suggestions).Id;
        Assert.True(await svc.InvokeActionAsync(id, "yes", ct));
        var chosen = Assert.IsType<NotificationChosen>((await promptTask).Value);
        Assert.Equal("yes", chosen.ChoiceId);
        Assert.Empty(svc.Current.Suggestions);

        var dismissedTask = svc.AskAsync("Delete?", [new NotificationChoice("ok", "OK")], ct: ct);
        var id2 = Assert.Single(svc.Current.Suggestions).Id;
        svc.Dismiss(id2);
        Assert.IsType<NotificationDismissed>((await dismissedTask).Value);
    }

    [Fact]
    public void Timeline_EvictsOldestBeyondRetentionCap()
    {
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero));
        using var svc = new NotificationService(NullLogger<NotificationService>.Instance, clock, maxRetainedTimeline: 3);

        var id1 = svc.Post("1");
        var id2 = svc.Post("2");
        var id3 = svc.Post("3");
        var id4 = svc.Post("4");

        Assert.Equal(3, svc.Current.Timeline.Length);
        Assert.DoesNotContain(svc.Current.Timeline, r => r.Id == id1);
        Assert.Equal([id4, id3, id2], svc.Current.Timeline.Select(r => r.Id).ToArray());
    }

    [Fact]
    public async Task DeactivateOwnerGeneration_CancelsLiveAndPrompts_AndStripsActionCallbacks()
    {
        var ct = TestContext.Current.CancellationToken;
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 4, 1, 10, 0, 0, TimeSpan.Zero));
        using var svc = new NotificationService(NullLogger<NotificationService>.Instance, clock);
        var owner = new ExtensionId("acme.demo");
        var scoped = svc.CreateScoped(owner, generation: 1, ct);

        var actionInvoked = false;
        var postId = scoped.Post("Update", new NotificationOptions
        {
            Actions = [new NotificationAction("run", "Run", _ => { actionInvoked = true; return Task.CompletedTask; })]
        });
        using var live = scoped.Track("Working");
        var promptTask = scoped.AskAsync("Confirm?", [new NotificationChoice("ok", "OK")], cancellationToken: ct);
        _ = ct;

        svc.DeactivateOwnerGeneration(owner, generation: 1);

        Assert.True(live.CancellationToken.IsCancellationRequested);
        Assert.IsType<NotificationCanceled>((await promptTask).Value);
        Assert.False(await svc.InvokeActionAsync(postId, "run", ct));
        Assert.False(actionInvoked);
    }

    [Fact]
    public void TimeRules_ClassifyDurationAndRelativeTimestamp()
    {
        var baseTime = new DateTimeOffset(2026, 4, 15, 14, 30, 0, TimeSpan.Zero);
        var enUs = CultureInfo.GetCultureInfo("en-US");
        var zhCn = CultureInfo.GetCultureInfo("zh-CN");

        Assert.Null(NotificationTimeRules.FormatActiveElapsed(baseTime, baseTime.AddSeconds(3)));
        Assert.Equal("00:05", NotificationTimeRules.FormatActiveElapsed(baseTime, baseTime.AddSeconds(5)));

        Assert.Same(DurationHidden.Instance, NotificationTimeRules.ClassifyDuration(TimeSpan.FromSeconds(1)));
        Assert.Equal(new DurationSeconds(12), NotificationTimeRules.ClassifyDuration(TimeSpan.FromSeconds(12)));
        Assert.Equal(new DurationMinutes(2, 5), NotificationTimeRules.ClassifyDuration(TimeSpan.FromSeconds(125)));

        Assert.Same(TimestampJustNow.Instance, NotificationTimeRules.ClassifyTimestamp(baseTime.AddSeconds(-20), baseTime, TimeZoneInfo.Utc, enUs));
        Assert.Equal(new TimestampMinutesAgo(5), NotificationTimeRules.ClassifyTimestamp(baseTime.AddMinutes(-5), baseTime, TimeZoneInfo.Utc, enUs));

        var sameYearOccurred = new DateTimeOffset(2026, 4, 10, 14, 30, 0, TimeSpan.Zero);
        var enSameYear = Assert.IsType<TimestampSameYear>(NotificationTimeRules.ClassifyTimestamp(sameYearOccurred, baseTime, TimeZoneInfo.Utc, enUs));
        var zhSameYear = Assert.IsType<TimestampSameYear>(NotificationTimeRules.ClassifyTimestamp(sameYearOccurred, baseTime, TimeZoneInfo.Utc, zhCn));
        Assert.Equal(string.Create(enUs, $"{sameYearOccurred:m} {sameYearOccurred:t}"), enSameYear.MonthDayHm);
        Assert.Equal(string.Create(zhCn, $"{sameYearOccurred:m} {sameYearOccurred:t}"), zhSameYear.MonthDayHm);

        var olderOccurred = new DateTimeOffset(2025, 12, 24, 14, 30, 0, TimeSpan.Zero);
        var enOlder = Assert.IsType<TimestampOlder>(NotificationTimeRules.ClassifyTimestamp(olderOccurred, baseTime, TimeZoneInfo.Utc, enUs));
        var zhOlder = Assert.IsType<TimestampOlder>(NotificationTimeRules.ClassifyTimestamp(olderOccurred, baseTime, TimeZoneInfo.Utc, zhCn));
        Assert.Equal(olderOccurred.ToString("g", enUs), enOlder.FullDateHm);
        Assert.Equal(olderOccurred.ToString("g", zhCn), zhOlder.FullDateHm);
    }

    [Fact]
    public void TimeRules_RespectDstOffsetForHistoricalTimestamps()
    {
        // Create a deterministic timezone with a +1h DST transition on March 8, 2026 at 02:00.
        var adjustment = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
            new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31),
            TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 8),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 2, 0, 0), 11, 1));
        var dstZone = TimeZoneInfo.CreateCustomTimeZone(
            "TestDstZone",
            TimeSpan.FromHours(-5),
            "Test DST",
            "Test Standard",
            "Test Daylight",
            [adjustment]);

        // Occurred before DST started (UTC-5): 2026-03-07 23:00 local == 2026-03-08 04:00Z.
        var occurredBeforeDst = new DateTimeOffset(2026, 3, 8, 4, 0, 0, TimeSpan.Zero);
        // Now is after DST started (UTC-4): 2026-03-08 10:00 local == 2026-03-08 14:00Z.
        var nowAfterDst = new DateTimeOffset(2026, 3, 8, 14, 0, 0, TimeSpan.Zero);
        var zhCn = CultureInfo.GetCultureInfo("zh-CN");

        var result = Assert.IsType<TimestampYesterday>(
            NotificationTimeRules.ClassifyTimestamp(occurredBeforeDst, nowAfterDst, dstZone, zhCn));
        Assert.Equal(new DateTimeOffset(2026, 3, 7, 23, 0, 0, TimeSpan.FromHours(-5)).ToString("t", zhCn), result.ClockHm);

        var tooltip = NotificationTimeRules.FormatLocalClockHms(occurredBeforeDst, nowAfterDst, dstZone, zhCn);
        Assert.Equal(new DateTimeOffset(2026, 3, 7, 23, 0, 0, TimeSpan.FromHours(-5)).ToString("G", zhCn), tooltip);
    }

    private sealed class ManualTimeProvider(DateTimeOffset start) : TimeProvider
    {
        private readonly Lock _lock = new();
        private DateTimeOffset _now = start;
        private readonly List<ManualTimer> _timers = [];

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock) return _now;
        }

        public void Advance(TimeSpan delta)
        {
            List<ManualTimer> due = [];
            lock (_lock)
            {
                _now += delta;
                foreach (var t in _timers)
                {
                    if (!t.Disposed && t.DueAt <= _now)
                        due.Add(t);
                }
            }

            foreach (var t in due)
                t.Fire();
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state, dueTime);
            lock (_lock) _timers.Add(timer);
            return timer;
        }

        private sealed class ManualTimer : ITimer
        {
            private readonly ManualTimeProvider _owner;
            private readonly TimerCallback _callback;
            private readonly object? _state;
            public DateTimeOffset DueAt { get; private set; }
            public bool Disposed { get; private set; }

            public ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state, TimeSpan dueTime)
            {
                _owner = owner;
                _callback = callback;
                _state = state;
                Change(dueTime, Timeout.InfiniteTimeSpan);
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (_owner._lock)
                {
                    if (Disposed) return false;
                    DueAt = dueTime == Timeout.InfiniteTimeSpan ? DateTimeOffset.MaxValue : _owner._now + dueTime;
                    return true;
                }
            }

            public void Fire()
            {
                lock (_owner._lock)
                {
                    if (Disposed || DueAt > _owner._now) return;
                    DueAt = DateTimeOffset.MaxValue;
                }
                _callback(_state);
            }

            public void Dispose()
            {
                lock (_owner._lock) Disposed = true;
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
