using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xunit;

namespace BadWolfTeamCity.Wpf.Tests;

public sealed class ComboBoxThemeTests
{
    [Theory]
    [InlineData("Dark")]
    [InlineData("Light")]
    public Task EditableComboBoxDisplaysAndEditsText(string theme)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var window = new Window { Width = 480, Height = 180, ShowInTaskbar = false, ShowActivated = false };
                window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/BadWolfTeamCity;component/Themes/" + theme + ".xaml", UriKind.Relative)
                });
                window.Resources.MergedDictionaries.Add(new ResourceDictionary
                {
                    Source = new Uri("/BadWolfTeamCity;component/Themes/Modern.xaml", UriKind.Relative)
                });
                var combo = new ComboBox { IsEditable = true, IsTextSearchEnabled = false, ItemsSource = new[] { "dialog159", "menuHome" } };
                window.Content = combo;
                try
                {
                    window.Show();
                    combo.ApplyTemplate();
                    var editor = Assert.IsType<TextBox>(combo.Template.FindName("PART_EditableTextBox", combo));
                    var presenter = Assert.IsType<ContentPresenter>(combo.Template.FindName("SelectionPresenter", combo));
                    Assert.Equal(Visibility.Visible, editor.Visibility);
                    Assert.Equal(Visibility.Collapsed, presenter.Visibility);
                    Assert.True(editor.IsHitTestVisible);
                    Assert.Equal(((SolidColorBrush)window.FindResource("InkBrush")).Color, ((SolidColorBrush)editor.Foreground).Color);
                    combo.SelectedIndex = 0;
                    Assert.Equal("dialog159", editor.Text);
                    editor.Text = "menu";
                    Assert.Equal("menu", combo.Text);
                    combo.IsEditable = false;
                    Assert.Equal(Visibility.Collapsed, editor.Visibility);
                    Assert.Equal(Visibility.Visible, presenter.Visibility);
                    completed.TrySetResult();
                }
                finally { window.Close(); }
            }
            catch (Exception ex) { completed.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completed.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
