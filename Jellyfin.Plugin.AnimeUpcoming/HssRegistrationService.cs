using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.AnimeUpcoming;

/// <summary>Registers the section with Home Screen Sections once the server has started.</summary>
public sealed class HssRegistrationService : IHostedService
{
    /// <summary>
    /// Starts with "Upcoming" on purpose: HSS's frontend draws any section whose id starts with that
    /// using its own upcoming-card layout (poster, badge, episode line, date line), so this row looks
    /// the same as Anime Calendar's "Upcoming Anime" row. The badge is relabelled SUB/DUB/RAW by the
    /// home script (/AnimeUpcoming/HomeScript).
    /// </summary>
    public const string SectionId = "UpcomingRecentAnime";

    private readonly ILogger<HssRegistrationService> _log;
    private CancellationTokenSource? _cts;

    public HssRegistrationService(ILogger<HssRegistrationService> log)
    {
        _log = log;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        AnimeScheduleClient.Logger = _log;
        AniListClient.Logger = _log;
        _cts = new CancellationTokenSource();
        _ = Task.Run(() => RegisterLoopAsync(_cts.Token));
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _cts?.Cancel();
        return Task.CompletedTask;
    }

    private async Task RegisterLoopAsync(CancellationToken ct)
    {
        for (int i = 0; i < 12 && !ct.IsCancellationRequested; i++)
        {
            try
            {
                if (TryRegister())
                {
                    _log.LogInformation("Anime Upcoming: section registered with Home Screen Sections.");
                    return;
                }
            }
            catch (Exception ex)
            {
                _log.LogError(ex, "Anime Upcoming: registration with Home Screen Sections failed.");
                return;
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }

        _log.LogWarning("Anime Upcoming: Home Screen Sections not found; is it installed and enabled?");
    }

    private bool TryRegister()
    {
        Assembly? hss = AssemblyLoadContext.All
            .SelectMany(c => c.Assemblies)
            .FirstOrDefault(a => a.FullName?.Contains(".HomeScreenSections") ?? false);

        MethodInfo? register = hss?
            .GetType("Jellyfin.Plugin.HomeScreenSections.PluginInterface")?
            .GetMethod("RegisterSection");

        if (register == null)
        {
            return false;
        }

        Type resultsType = typeof(AnimeSectionResults);
        string json = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = SectionId,
            ["displayText"] = Plugin.Instance.Configuration.SectionTitle,
            ["limit"] = 1,
            // "route" is deliberately omitted. An empty string makes the HSS frontend call
            // appRouter.getRouteUrl(""), which throws "item cannot be null" and aborts the whole home page.
            ["additionalData"] = string.Empty,
            ["resultsAssembly"] = resultsType.Assembly.FullName,
            ["resultsClass"] = resultsType.FullName,
            ["resultsMethod"] = nameof(AnimeSectionResults.GetResults)
        });

        // RegisterSection takes HSS's own Newtonsoft JObject. Build it through that exact type
        // so we never depend on our own copy of Newtonsoft (different load context = type mismatch).
        Type payloadType = register.GetParameters()[0].ParameterType;
        object? payload = payloadType.GetMethod("Parse", new[] { typeof(string) })?.Invoke(null, new object[] { json });
        if (payload == null)
        {
            _log.LogError("Anime Upcoming: could not construct the registration payload.");
            return true; // don't retry forever
        }

        register.Invoke(null, new[] { payload });
        return true;
    }
}
