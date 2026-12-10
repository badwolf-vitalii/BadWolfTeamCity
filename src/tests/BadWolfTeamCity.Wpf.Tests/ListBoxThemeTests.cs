using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace BadWolfTeamCity.Wpf.Tests;

public sealed class ListBoxThemeTests
{
    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public Task DisabledArtifactListKeepsRenderedSurfaceColor(string theme)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var window = new Window
                {
                    Width = 480, Height = 300, ShowActivated = false, ShowInTaskbar = false
                };
                window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/BadWolfTeamCity;component/Themes/" + theme + ".xaml", UriKind.Relative)
                });
                window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/BadWolfTeamCity;component/Themes/Modern.xaml", UriKind.Relative)
                });
                var list = new ListBox
                {
                    ItemsSource = new[] { "Software.zip" }, SelectedIndex = 0, FontSize = 16
                };
                // Match KitWizardWindow's disabled ContentControl during download.
                var itemStyle = new Style(typeof(ListBoxItem), (Style)window.FindResource(typeof(ListBoxItem)));
                itemStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 38.0));
                list.ItemContainerStyle = itemStyle;
                var page = new ContentControl
                {
                    Content = list, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalContentAlignment = VerticalAlignment.Stretch
                };
                window.Content = page;
                try
                {
                    window.Show();
                    var expected = ((SolidColorBrush)window.FindResource("SurfaceBrush")).Color;
                    AssertRenderedBackground(list, expected);

                    page.IsEnabled = false;
                    Assert.False(list.IsEnabled);
                    Assert.Equal(0, list.SelectedIndex);
                    AssertRenderedBackground(list, expected);

                    page.IsEnabled = true;
                    Assert.True(list.IsEnabled);
                    AssertRenderedBackground(list, expected);
                }
                finally { window.Close(); }
                completed.TrySetResult();
            }
            catch (Exception ex) { completed.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static void AssertRenderedBackground(ListBox list, Color expected)
    {
        list.ApplyTemplate();
        list.UpdateLayout();
        var width = (int)Math.Ceiling(list.ActualWidth);
        var height = (int)Math.Ceiling(list.ActualHeight);
        Assert.True(width > 80 && height > 100);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(list);
        // Sample an empty part of the list, below its selected row and away
        // from the border and scrollbar. Checking list.Background alone would
        // miss a disabled-state override inside the WPF control template.
        var pixel = new byte[4];
        bitmap.CopyPixels(new Int32Rect(24, height - 24, 1, 1), pixel, 4, 0);
        Assert.Equal(expected, Color.FromArgb(pixel[3], pixel[2], pixel[1], pixel[0]));
    }
}
