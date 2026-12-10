using System.Windows;

namespace BadWolfTeamCity.Wpf;

internal static class ThemeManager
{
    internal static void Apply(bool dark)
    {
        var dictionaries = Application.Current.Resources.MergedDictionaries;
        var name = dark ? "Dark" : "Light";
        dictionaries[0] = new ResourceDictionary
        {
            Source = new Uri($"/BadWolfTeamCity;component/Themes/{name}.xaml", UriKind.Relative)
        };
    }
}
