using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Stalker.Gamma.AnomalyEngines;
using Stalker.Gamma.Factories;
using Stalker.Gamma.GammaInstallerServices;
using Stalker.Gamma.GammaInstallerServices.GammaInstaller;
using Stalker.Gamma.GammaInstallerServices.SpecialRepos;
using Stalker.Gamma.Models;
using Stalker.Gamma.ModOrganizer.DownloadModOrganizer;
using Stalker.Gamma.Proxies;
using Stalker.Gamma.Services;
using ModDbGetAddonMetadataService = Stalker.Gamma.ModDb.Services.ModDbGetAddonMetadataService;
using ModDbGetCdnLinkService = Stalker.Gamma.ModDb.Services.ModDbGetCdnLinkService;
using ModDbMirrorService = Stalker.Gamma.ModDb.Services.ModDbMirrorService;
using ModDbService = Stalker.Gamma.ModDb.Services.ModDbService;

namespace Stalker.Gamma.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection RegisterCoreGammaServices(this IServiceCollection s)
    {
        s.AddHttpClient()
            .AddHttpClient(
                "dlAddon",
                client =>
                {
                    client.DefaultRequestHeaders.Add("User-Agent", "stalker-gamma-clone/1.0");
                }
            )
            .ConfigurePrimaryHttpMessageHandler(() =>
                new SocketsHttpHandler
                {
                    EnableMultipleHttp2Connections = true,
                    AutomaticDecompression = DecompressionMethods.None,
                }
            )
            .AddStandardResilienceHandler();
        s.AddSingleton<StalkerGammaSettings>().AddSingleton<GammaProgress, GammaProgress>();
        return s.AddScoped<IDownloadModOrganizerService, DownloadModOrganizerService>()
            .AddScoped<ArchiveService>()
            .AddScoped<StalkerGammaServerClientFactory>()
            .AddScoped<GitService>()
            .AddScoped<SpecialRepoDownloader>()
            .AddScoped<ModDbService>()
            .AddScoped<ModDbMirrorService>()
            .AddScoped<NetworkServiceFactory>()
            .AddScoped<ModDbGetCdnLinkService>()
            .AddScoped<PreserveMcmSettings>()
            .AddScoped<StalkerGammaServerProxy>()
            .AddScoped<PreserveUserLtxSettingsService>()
            .AddScoped<GetCanonicalLinkFromModDbStartLink>()
            .AddScoped<ModDbGetAddonMetadataService>()
            .AddScoped<IGetStalkerModsFromLocal, GetStalkerModsFromLocal>()
            .AddScoped<ISeparatorsFactory, SeparatorsFactory>()
            .AddScoped<IGetStalkerModsFromApi, GetStalkerModsFromApi>()
            .AddScoped<IModListRecordFactory, ModPackMakerRecordFactory>()
            .AddScoped<IDownloadableRecordFactory, DownloadableRecordFactory>()
            .AddScoped<IGammaLargeFilesRepo, GammaLargeFilesRepo>()
            .AddScoped<IGammaSetupRepo, GammaSetupRepo>()
            .AddScoped<IStalkerGammaRepo, StalkerGammaRepo>()
            .AddScoped<ITeivazAnomalyGunslingerRepo, TeivazAnomalyGunslingerRepo>()
            .AddScoped<IGammaInstaller, GammaInstaller>()
            .AddScoped<OfflineGammaInstaller>()
            .AddScoped<IAnomalyInstaller, AnomalyInstaller>()
            .AddScoped<AnomalyEngineInstaller>()
            .AddScoped<AnomalyEngineIdentifier>()
            .AddScoped<EngineShaderCheck>()
            .AddScoped<PowerShellCmdBuilder>();
    }
}
