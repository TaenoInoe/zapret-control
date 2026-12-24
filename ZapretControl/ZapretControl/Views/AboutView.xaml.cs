using System.Windows;
using System.Windows.Controls;
using ZapretControl.Services;

namespace ZapretControl.Views;

public partial class AboutView : UserControl
{
    private readonly AppHost _host;

    public AboutView(AppHost host)
    {
        InitializeComponent();
        _host = host;
        VersionBadge.Text = $"Версия {AppHost.AppVersion}";
    }

    public Task OnShownAsync() => Task.CompletedTask;

    private void BtnWiki_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _host.Log.Info("СПРАВКА", "Открыта встроенная Wiki по функциям.");
            var wiki = new WikiWindow { Owner = Window.GetWindow(this) };
            wiki.ShowDialog();
        }
        catch (Exception ex)
        {
            _host.Log.Error("СПРАВКА", "Не удалось открыть Wiki: " + ex.Message);
            UiTranslator.MsgBox("Не удалось открыть Wiki: " + ex.Message, "Zapret Control Panel", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
