using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace AlwaysBlue.GUI.Tests;

/// <summary>
/// Views under test lay out at the size the test asks for, even past the
/// screen's: Windows caps a window at the screen, a CI runner's desktop is
/// 1024x768, and a view laid out narrower than the test meant failed width
/// checks there only. UiThread.Sized holds the size.
/// </summary>
public class TestWindowSizeTests
{
    [Fact]
    public void A_view_larger_than_the_screen_lays_out_at_the_size_asked()
    {
        UiThread.Run(() =>
        {
            var view = new Border();
            var errors = UiThread.Render(view, "oversize", width: 6000, height: 4000, whileShown: v =>
            {
                Assert.InRange(v.ActualWidth, 5999, 6001);
                Assert.InRange(v.ActualHeight, 3999, 4001);
            });
            Assert.Empty(errors);
        });
    }
}
