using System.Xml.Linq;
using Task.Desktop.Notifications;

namespace Task.Desktop.Tests.Work;

public sealed class ReminderBannerTests
{
    [Theory]
    [InlineData(0, ReminderUrgency.Urgent, "urgent.png")]
    [InlineData(-1, ReminderUrgency.Urgent, "urgent.png")]
    [InlineData(1, ReminderUrgency.Soon, "soon.png")]
    [InlineData(2880, ReminderUrgency.Soon, "soon.png")]
    [InlineData(4320, ReminderUrgency.Normal, "normal.png")]
    public void BannerUsesTargetDeadlineAndShipsTheMatchingColor(int minutes, ReminderUrgency expected, string image)
    {
        var now = new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero);
        var urgency = ReminderTiming.Evaluate(now.AddMinutes(minutes), null, TimeZoneInfo.Utc, now);
        Assert.Equal(expected, urgency);
        var notice = new WindowsNotification(Guid.NewGuid(), "Задача", "Напоминание", now, false, IsReminder: true, Urgency: urgency);
        var toast = XElement.Parse(WindowsToastPresenter.BuildContent(notice, "test").Content.GetContent());
        var stripe = Assert.Single(toast.Descendants("image"));
        Assert.Null(stripe.Attribute("placement"));
        var uri = new Uri((string)stripe.Attribute("src")!);
        Assert.Equal(image, System.IO.Path.GetFileName(uri.LocalPath));
        Assert.True(System.IO.File.Exists(uri.LocalPath));
    }

    [Fact]
    public void DateOnlyDeadlineUsesCalendarDayInTargetZoneAndMissingDeadlineIsNeutral()
    {
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test+3", TimeSpan.FromHours(3), "Test+3", "Test+3");
        var day = new DateOnly(2026, 11, 28);
        var midnight = new DateTimeOffset(2026, 11, 28, 21, 0, 0, TimeSpan.Zero);
        Assert.Equal(ReminderUrgency.Soon, ReminderTiming.Evaluate(null, day, zone, midnight.AddTicks(-1)));
        Assert.Equal(ReminderUrgency.Urgent, ReminderTiming.Evaluate(null, day, zone, midnight));
        Assert.Equal(ReminderUrgency.Normal, ReminderTiming.Evaluate(null, null, zone, midnight));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void WindowsPayloadUsesPersistentScenarioOnlyForReminders(bool isReminder, bool canSnooze)
    {
        var notification = new WindowsNotification(Guid.NewGuid(), "Задача", "Срок", DateTimeOffset.UtcNow,
            Sound: false, CanSnooze: canSnooze, IsReminder: isReminder);
        var toast = XElement.Parse(WindowsToastPresenter.BuildContent(notification, "test").Content.GetContent());
        Assert.Equal(isReminder ? "reminder" : null, (string?)toast.Attribute("scenario"));
        var actions = toast.Descendants("action").ToArray();
        var dismiss = actions.SingleOrDefault(action => (string?)action.Attribute("arguments") == "dismiss");
        if (isReminder)
        {
            Assert.Equal("system", (string?)dismiss?.Attribute("activationType"));
            Assert.Equal("Закрыть", (string?)dismiss?.Attribute("content"));
        }
        else Assert.Null(dismiss);
        var snooze = actions.SingleOrDefault(action => (string?)action.Attribute("content") == "Отложить");
        Assert.Equal(canSnooze, snooze is not null);
        if (canSnooze) Assert.Contains("action=snooze", (string?)snooze!.Attribute("arguments"));
    }
}
