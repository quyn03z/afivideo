using System.Windows;
using System.Windows.Threading;
using AFIVIDEO.Core.Interfaces;
using AFIVIDEO.Infrastructure.Ai;
using AFIVIDEO.Infrastructure.Bootstrap;
using AFIVIDEO.Infrastructure.Media;
using AFIVIDEO.Infrastructure.Publishing;
using AFIVIDEO.Infrastructure.Storage;
using AFIVIDEO.Infrastructure.Voice;
using AFIVIDEO.Wpf.Services;
using AFIVIDEO.Wpf.ViewModels;
using AFIVIDEO.Wpf.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AFIVIDEO.Wpf;

public partial class App : Application
{
    private readonly AppPaths _paths = new();
    private IHost? _host;
    private readonly CancellationTokenSource _stop = new();

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Đặt sau khi App.xaml nạp xong, vì Application.Resources trong XAML sẽ ghi đè theme.
        ThemeMode = ThemeMode.Dark;
        DispatcherUnhandledException += OnUnhandledException;

        try
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Services
                .AddSingleton(_paths)
                .AddSingleton<IProjectRepository, JsonProjectRepository>()
                .AddSingleton<IBootstrapService, BootstrapService>()
                .AddSingleton<IMediaService, FfmpegMediaService>()
                .AddSingleton<VieNeuTtsService>()
                .AddSingleton<RenderLibrary>()
                .AddSingleton(sp => new StatisticsViewModel(sp.GetRequiredService<RenderLibrary>(), sp.GetRequiredService<IPublishQueue>(),
                    sp.GetRequiredKeyedService<IPublishQueue>("facebook"), sp.GetRequiredService<IDialogService>(), sp.GetRequiredService<Workspace>()))
                .AddSingleton(_ => new ElevenLabsClient(_paths, new DpapiSecretStore(_paths, "elevenlabs.key")))
                .AddSingleton<IElevenLabs>(sp => sp.GetRequiredService<ElevenLabsClient>())
                .AddSingleton<ITtsService, TtsRouter>()
                .AddSingleton<IScriptAi>(_ => new ScriptAi(_paths, new DpapiSecretStore(_paths), new DpapiSecretStore(_paths, "gemini.key")))
                .AddSingleton<ISoundLibrary, SoundLibrary>()
                .AddSingleton<IStickerLibrary, StickerLibrary>()
                .AddSingleton<IVideoComposer, FfmpegVideoComposer>()
                .AddSingleton<ITikTokShop, TikTokShopClient>()
                .AddSingleton<IPublishQueue, PublishQueueStore>()
                .AddSingleton<IVideoScanner, VideoScanner>()
                .AddSingleton(sp => new PublishScheduler(sp.GetRequiredService<IPublishQueue>(), sp.GetRequiredService<ITikTokShop>(),
                    ex => sp.GetRequiredService<Workspace>().Log(ex)))
                .AddSingleton<CoverMaker>()
                .AddSingleton<PublishViewModel>()
                .AddSingleton<IFacebookPages, FacebookClient>()
                .AddKeyedSingleton<IPublishQueue>("facebook", (_, _) => new PublishQueueStore(_paths, "facebook-queue.json"))
                .AddKeyedSingleton("facebook", (sp, _) => new PublishScheduler(sp.GetRequiredKeyedService<IPublishQueue>("facebook"),
                    sp.GetRequiredService<IFacebookPages>(), ex => sp.GetRequiredService<Workspace>().Log(ex)))
                .AddSingleton(sp => new FacebookPublishViewModel(sp.GetRequiredService<IFacebookPages>(),
                    sp.GetRequiredKeyedService<IPublishQueue>("facebook"), sp.GetRequiredService<IVideoScanner>(), sp.GetRequiredService<IMediaService>(),
                    sp.GetRequiredKeyedService<PublishScheduler>("facebook"), sp.GetRequiredService<IDialogService>(), sp.GetRequiredService<Workspace>()))
                .AddSingleton<Workspace>()
                .AddSingleton<IDialogService, DialogService>()
                .AddSingleton<Step1ProjectViewModel>()
                .AddSingleton<Step2SourceViewModel>()
                .AddSingleton<Step3ScriptViewModel>()
                .AddSingleton<Step4RenderViewModel>()
                .AddSingleton<SettingsViewModel>()
                .AddSingleton<MainViewModel>()
                .AddSingleton<MainWindow>();
            _host = builder.Build();

            MainWindow = _host.Services.GetRequiredService<MainWindow>();
            MainWindow.Show();
            await _host.Services.GetRequiredService<MainViewModel>().InitializeAsync();
            StartScheduler(_host.Services);
        }
        catch (Exception ex)
        {
            Report(ex);
            Shutdown(1);
        }
    }

    /// <summary>Chạy lịch đăng TikTok và Facebook ở nền suốt thời gian app mở.</summary>
    private void StartScheduler(IServiceProvider services)
    {
        var workspace = services.GetRequiredService<Workspace>();
        foreach (var scheduler in new[] { services.GetRequiredService<PublishScheduler>(), services.GetRequiredKeyedService<PublishScheduler>("facebook") })
        {
            scheduler.Activity += message => Dispatcher.InvokeAsync(() => workspace.SetStatus(message));
            _ = Task.Run(() => scheduler.RunAsync(_stop.Token));
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _stop.Cancel();
        _host?.Dispose();
        base.OnExit(e);
    }

    private void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Report(e.Exception);
        e.Handled = true;
    }

    private void Report(Exception ex)
    {
        new Workspace(_paths).Log(ex);
        var text = $"{ex.Message}\n\nChi tiết trong: {_paths.Logs}";
        try { AppDialog.Show(text, DialogKind.Error); }
        catch (Exception dialogError) when (dialogError is InvalidOperationException or System.Windows.Markup.XamlParseException)
        {
            // Lỗi xảy ra khi giao diện chưa sẵn sàng: dùng hộp thoại của Windows.
            MessageBox.Show("Đã xảy ra lỗi:\n" + text, "AFIVIDEO", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
