using LogExpert.Dialogs;

using NUnit.Framework;

namespace LogExpert.UI.Tests.Controls;

[TestFixture]
[Apartment(ApartmentState.STA)]
internal sealed class DateTimeDragControlTests
{
    [Test]
    public void DateTime_ValueWithMicroseconds_IsWholeSeconds ()
    {
        var second = new DateTime(2026, 1, 1, 10, 0, 1);
        using var control = new DateTimeDragControl { DateTime = second.AddMicroseconds(400_900) };

        Assert.That(control.DateTime, Is.EqualTo(second));
    }
}