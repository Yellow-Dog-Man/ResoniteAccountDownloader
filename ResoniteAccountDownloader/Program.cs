using Avalonia;
using System;
using System.Threading.Tasks;
using Avalonia.ReactiveUI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ResoniteAccountDownloader.Services;

namespace ResoniteAccountDownloader
{
    class Program
    {
        // Initialization code. Don't use any Avalonia, third-party APIs or any
        // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
        // yet and stuff might break.
        [STAThread]
        public static void Main(string[] args) {
            // Disposing the provider on exit flushes the logs.
            using var services = Boostrapper.BuildServiceProvider();

            var logger = services.GetRequiredService<ILogger<Program>>();
            var config = services.GetRequiredService<Config>();
            var info = services.GetRequiredService<IAssemblyInfoService>();

            logger.LogInformation("Starting up {AppName} v{Version}", info.Name, info.Version);
            logger.LogInformation("Log Level: {LogLevel}", config.LogLevel);

            RegisterCrashLogging(logger);

            try
            {
                BuildAvaloniaApp(() => new App(services)).StartWithClassicDesktopLifetime(args);
            }
            catch (Exception ex)
            {
                // Exceptions from the UI thread, including ReactiveUI's default handler, end up here.
                logger.LogCritical(ex, "Unhandled exception, the app will close");
                throw;
            }
        }

        // Without these, a crash closes the app without writing anything to the log.
        // The file sink is unbuffered, so each entry is on disk as soon as it is logged.
        private static void RegisterCrashLogging(ILogger logger)
        {
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
                logger.LogCritical(e.ExceptionObject as Exception, "Unhandled exception on a background thread (terminating: {terminating})", e.IsTerminating);

            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                logger.LogError(e.Exception, "Unobserved task exception");
                e.SetObserved();
            };
        }

        // Avalonia configuration, don't remove; also used by visual designer.
        public static AppBuilder BuildAvaloniaApp() => BuildAvaloniaApp(() => new App());

        private static AppBuilder BuildAvaloniaApp(Func<App> appFactory)
            => AppBuilder.Configure(appFactory)
                .UsePlatformDetect()
                .LogToTrace()
                .UseReactiveUI();
    }
}
