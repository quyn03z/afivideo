using System.Windows;
using System.Windows.Controls;
using AFIVIDEO.Core.Models;
using AFIVIDEO.Wpf.ViewModels;

namespace AFIVIDEO.Wpf.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private async void OnSaveKey(object sender, RoutedEventArgs e)
    {
        if (KeyBox.Password.Length > 0 && DataContext is SettingsViewModel vm)
            await vm.SaveKeyAsync(AiProvider.Claude, KeyBox.Password);
        KeyBox.Clear();
    }

    private async void OnSaveGeminiKey(object sender, RoutedEventArgs e)
    {
        if (GeminiKeyBox.Password.Length > 0 && DataContext is SettingsViewModel vm)
            await vm.SaveKeyAsync(AiProvider.Gemini, GeminiKeyBox.Password);
        GeminiKeyBox.Clear();
    }

    private async void OnClearGeminiKey(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await vm.SaveKeyAsync(AiProvider.Gemini, "");
    }

    private void OnSaveTikTok(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            vm.SaveTikTok(TikTokSecretBox.Password.Length > 0 ? TikTokSecretBox.Password : null);
        TikTokSecretBox.Clear();
    }

    private void OnSaveFacebook(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            vm.SaveFacebook(FacebookSecretBox.Password.Length > 0 ? FacebookSecretBox.Password : null);
        FacebookSecretBox.Clear();
    }

    private void OnClearFacebookSecret(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            vm.SaveFacebook("");
    }

    private void OnClearTikTokSecret(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            vm.SaveTikTok("");
    }

    private async void OnSaveElevenLabsKey(object sender, RoutedEventArgs e)
    {
        if (ElevenLabsKeyBox.Password.Length > 0 && DataContext is SettingsViewModel vm)
        {
            var key = ElevenLabsKeyBox.Password;
            ElevenLabsKeyBox.Clear();
            await vm.SaveElevenLabsKeyAsync(key);
        }
    }

    private async void OnClearElevenLabsKey(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await vm.SaveElevenLabsKeyAsync("");
    }

    private async void OnClearKey(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm)
            await vm.SaveKeyAsync(AiProvider.Claude, "");
    }
}
