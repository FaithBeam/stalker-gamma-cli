using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;
using stalker_gamma_cli.Commands;
using stalker_gamma_cli.Models;

namespace stalker_gamma_cli.Tests;

/// <summary>
/// Builds an anomaly command for a profile whose Anomaly folder is <paramref name="anomaly"/>
/// and GAMMA folder is <paramref name="gamma"/>, or one that doesn't exist, collecting its logs. Only the logger and settings are set, which is all the commands that
/// don't install need.
/// </summary>
internal sealed class AnomalyCmdTestHelper(string anomaly, string? gamma = null)
{
    public List<string> Errors { get; } = [];
    public List<string> Messages { get; } = [];

    public AnomalyInstallCmd Create() =>
        new(
            new LoggerConfiguration().WriteTo.Sink(new Sink(this)).CreateLogger(),
            new CliSettings
            {
                Profiles =
                [
                    new CliProfile
                    {
                        Active = true,
                        Anomaly = anomaly,
                        Gamma = gamma ?? $"{anomaly}-no-gamma",
                    },
                ],
            },
            null!,
            null!,
            null!
        );

    private sealed class Sink(AnomalyCmdTestHelper helper) : ILogEventSink
    {
        private static readonly MessageTemplateTextFormatter Formatter = new("{Message:lj}");

        public void Emit(LogEvent logEvent)
        {
            // like the console, which doesn't quote strings
            var writer = new StringWriter();
            Formatter.Format(logEvent, writer);
            var message = writer.ToString();
            helper.Messages.Add(message);
            if (logEvent.Level >= LogEventLevel.Error)
            {
                helper.Errors.Add(message);
            }
        }
    }
}
