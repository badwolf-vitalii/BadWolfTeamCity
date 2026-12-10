using System.ComponentModel;
using System.Windows;
using Microsoft.Win32;

namespace BadWolfTeamCity.Wpf;

public partial class DatabaseSettingsWindow : Window
{
    private bool _validating;
    public string? ConfiguredPath { get; private set; }
    public bool ConfiguredReadOnly { get; private set; }

    public DatabaseSettingsWindow(string? configuredPath, bool readOnly)
    {
        InitializeComponent();
        DefaultPath.Text = SettingsStore.DefaultReleaseDatabasePath;
        PathInput.Text = configuredPath ?? DefaultPath.Text;
        UseCustomPath.IsChecked = configuredPath is not null;
        ReadOnlyMode.IsChecked = readOnly;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select existing release database",
            Filter = "SQLite databases (*.sqlite3;*.sqlite;*.db)|*.sqlite3;*.sqlite;*.db|All files (*.*)|*.*",
            CheckFileExists = true,
            Multiselect = false
        };
        if (dialog.ShowDialog(this) == true) PathInput.Text = dialog.FileName;
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_validating) return;
        _validating = true;
        DatabaseEditor.IsEnabled = false;
        DatabaseActions.IsEnabled = false;
        ErrorText.Visibility = Visibility.Collapsed;
        ValidationProgress.Visibility = Visibility.Visible;
        var success = false;
        try
        {
            var configured = UseCustomPath.IsChecked == true ? PathInput.Text.Trim() : null;
            var readOnly = ReadOnlyMode.IsChecked == true;
            var store = SettingsStore.CreateReleaseStore(configured, readOnly);
            await Task.Run(store.Initialize);
            ConfiguredPath = configured is null ? null : store.DatabasePath;
            ConfiguredReadOnly = readOnly;
            success = true;
        }
        catch (Exception ex)
        {
            ErrorText.Text = "Could not open release database: " + ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            _validating = false;
            DatabaseEditor.IsEnabled = true;
            DatabaseActions.IsEnabled = true;
            ValidationProgress.Visibility = Visibility.Collapsed;
        }
        if (success) DialogResult = true;
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_validating) e.Cancel = true;
    }
}
