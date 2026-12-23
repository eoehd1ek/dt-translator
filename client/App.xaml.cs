using System.Windows;
using DeadlyTrickTranslator.Core;

namespace DeadlyTrickTranslator;

public partial class App : Application
{
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _pipeline;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var settings = ClientSettings.Load();
            if (settings.EnableConsoleLogging)
                ClientLog.EnableConsole();

            var pipeline = new ClientPipeline(settings, ClientLog.Write);
            _pipeline = Task.Run(async () =>
            {
                try
                {
                    await pipeline.RunAsync(_shutdown.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (_shutdown.IsCancellationRequested)
                {
                }
                catch (Exception ex)
                {
                    ClientLog.Write($"Client core stopped: {ex.Message}");
                    _ = Dispatcher.InvokeAsync(() => ShowStartupError(ex.Message));
                }
            });
        }
        catch (Exception ex)
        {
            ShowStartupError(ex.Message);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shutdown.Cancel();
        _pipeline?.GetAwaiter().GetResult();
        _shutdown.Dispose();
        base.OnExit(e);
    }

    private void ShowStartupError(string message)
    {
        MessageBox.Show(message, "Deadly Trick Translator", MessageBoxButton.OK, MessageBoxImage.Error);
        Shutdown(1);
    }
}

