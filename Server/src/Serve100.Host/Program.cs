using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using Serve100.Game;
using Serve100.Infrastructure.Diagnostics;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Host;

public static partial class Program
{
    public static async Task<int> Main(string[] args)
    {
        var bootstrapClock=System.Diagnostics.Stopwatch.StartNew();
        RuntimeLogging? runtimeLog=null;
        BoundedConsoleTextWriter? boundedOut=null,boundedError=null;
        var originalOut=Console.Out;var originalError=Console.Error;
        UnhandledExceptionEventHandler? fatalHandler=null;
        EventHandler<UnobservedTaskExceptionEventArgs>? unobservedHandler=null;
        try
        {
            if(args.FirstOrDefault()=="--export-client110-routes")return await ExportClient110RoutesAsync(args);
            if(args.Contains("--raid-resources",StringComparer.Ordinal))return RaidResourceCommand.Run(args);
            if(args.Contains("--initialize-cloud-database",StringComparer.Ordinal)||args.Contains("--upgrade-cloud-database",StringComparer.Ordinal)
                ||args.Contains("--upgrade-local-database",StringComparer.Ordinal))
                return await CloudDatabaseCommand.RunAsync(args);
            if(args.Contains("--reconcile-legacy-gm",StringComparer.Ordinal) ||
                args.Contains("--stage-reviewed-legacy-gm",StringComparer.Ordinal))return await LegacyGmReconciliationCommand.RunAsync(args);
            if(args.Contains("--export-gm-catalog",StringComparer.Ordinal))return await GmWebCatalog.ExportCommandAsync(args);
            if(args.Contains("--gm-web",StringComparer.Ordinal))return await GmWebCommand.RunAsync(args);
            if(args.Contains("--prepare-release-database",StringComparer.Ordinal) ||
                args.Contains("--initialize-release-database",StringComparer.Ordinal) ||
                args.Contains("--activate-release-database",StringComparer.Ordinal))return await ReleaseDatabaseCommand.RunAsync(args);
            if(args.Contains("--gm-cera",StringComparer.Ordinal))return await LocalGmOperatorService.RunClientAsync(args);
            if(args.Contains("--gm-wallet",StringComparer.Ordinal))return await LocalGmOperatorService.RunWalletClientAsync(args);
            if(args.Contains("--gm-mail",StringComparer.Ordinal))return await LocalGmOperatorService.RunMailClientAsync(args);
            if(args.Contains("--gm-index",StringComparer.Ordinal))return await GmClientIndexCommand.RunAsync(args);
            string root=Directory.GetCurrentDirectory();bool requestStop=false,prepareClient=false,checkInputs=false,boundedConsole=false;string? evidenceRoot=null,runId=null;
            (Guid DatabaseId, long Generation)? storageProof = null;
            string? activationMarkerSha256 = null;
            for(int i=0;i<args.Length;i++)
            {
                // BAT supplies its own default root; a later explicit root keeps the existing override contract.
                if(args[i]=="--root" && i+1<args.Length)root=Path.GetFullPath(args[++i]);
                else if(args[i]=="--request-stop" && !requestStop)requestStop=true;
                else if(args[i]=="--prepare-client" && !prepareClient)prepareClient=true;
                else if(args[i]=="--check-inputs" && !checkInputs)checkInputs=true;
                else if(args[i]=="--evidence-root" && evidenceRoot==null && i+1<args.Length)evidenceRoot=args[++i];
                else if(args[i]=="--run-id" && runId==null && i+1<args.Length)runId=args[++i];
                else if(args[i]=="--expected-storage" && storageProof is null && i+2<args.Length &&
                    Guid.TryParseExact(args[i+1],"D",out Guid expectedId) && expectedId!=Guid.Empty &&
                    long.TryParse(args[i+2],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out long expectedGeneration))
                {
                    storageProof = (expectedId,expectedGeneration);
                    i+=2;
                }
                else if(args[i]=="--expected-activation" && activationMarkerSha256 is null && i+1<args.Length &&
                    args[i+1].Length==64 && args[i+1].All(Uri.IsHexDigit))
                    activationMarkerSha256=args[++i];
                else if(args[i]=="--bounded-console" && !boundedConsole)boundedConsole=true;
                else throw new ArgumentException("Supported arguments: [--root <directory>] [--request-stop | --prepare-client | --check-inputs [--evidence-root <readonly directory>]]");
            }
            if((requestStop?1:0)+(prepareClient?1:0)+(checkInputs?1:0)>1 || evidenceRoot!=null && !checkInputs)
                throw new ArgumentException("Stop, client preparation and input precheck are separate operations; --evidence-root is for --check-inputs only");
            if(runId!=null && (requestStop || prepareClient || checkInputs))throw new ArgumentException("--run-id is for a server run only");
            if(storageProof is not null && (requestStop || prepareClient || checkInputs))throw new ArgumentException("--expected-storage is for a server run only");
            if(activationMarkerSha256 is not null && storageProof is not { Generation: 1 })
                throw new ArgumentException("--expected-activation requires --expected-storage for writer generation 1");
            if(boundedConsole && (requestStop || prepareClient || checkInputs))throw new ArgumentException("--bounded-console is for a server run only");
            if(boundedConsole)
            {
                // Keep the original stdout-open failure even when the detached launcher discards native stderr.
                boundedError=new(root,"stderr");Console.SetError(boundedError);
                boundedOut=new(root,"stdout");Console.SetOut(boundedOut);
                Console.WriteLine("=== server launch "+DateTimeOffset.UtcNow.ToString("o")+" ===");
            }
            using var effective=EffectiveConfiguration.Load(root);
            if(checkInputs)
            {
                var report=await InputPreflight.CheckAsync(effective,evidenceRoot);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(report));return report.Passed?0:1;
            }
            if(requestStop)
            {
                string stopPath=await effective.RequestStopAsync();
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {Outcome="StopRequested",Path=stopPath}));return 0;
            }
            if(prepareClient){await ClientLaunchPreparation.PrepareAsync(effective);return 0;}
            var builder=Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings {ContentRootPath=root,Args=[]});
            builder.Configuration.Sources.Clear();
            builder.Configuration.AddConfiguration(effective.Settings);
            builder.Logging.ClearProviders();
            builder.Logging.AddJsonConsole(o=> {o.IncludeScopes=true;o.UseUtcTimestamp=true;o.TimestampFormat="yyyy-MM-ddTHH:mm:ss.fffZ";});
            builder.Logging.AddFilter<Microsoft.Extensions.Logging.Console.ConsoleLoggerProvider>("Serve100.Host.TcpServer",LogLevel.Warning);
            var options=builder.Configuration.GetSection("Server").Get<ServerOptions>() ?? new();
            if(options.StandaloneNativeEntry)
            {
                options.ConfigureStandaloneAddress();
                Console.WriteLine($"Standalone endpoints: channel={options.Address}:{options.ChannelPort} game={options.AdvertisedAddress}:{options.GamePort}");
            }
            bool directEnabled=string.Equals(Environment.GetEnvironmentVariable("S9A1_CLOUD_DIRECT_ENABLED"),"true",StringComparison.OrdinalIgnoreCase);
            if(directEnabled!=options.CloudDirectEnabled)throw new InvalidOperationException("Direct TLS requires both Server:CloudDirectEnabled and S9A1_CLOUD_DIRECT_ENABLED=true.");
            if(directEnabled&&Environment.GetEnvironmentVariable("S9A1_CLOUD_DIRECT_ADDRESS") is {Length:>0} directAddress)
                options.AdvertisedAddress=directAddress;
            if(directEnabled)
            {
                // Existing direct-cloud configurations inherit the game listener and its published address.
                var network=builder.Configuration.GetSection("Server");
                if(network["NativeP2pAddress"] is null)options.NativeP2pAddress=options.Address;
                if(network["NativeP2pAdvertisedAddress"] is null)options.NativeP2pAdvertisedAddress=options.AdvertisedAddress;
                if(network["NativeP2pPrimaryPort"] is null)options.NativeP2pPrimaryPort=11001;
                if(network["NativeP2pSecondaryPort"] is null)options.NativeP2pSecondaryPort=11002;
                if(network["NativePartyTcpRelayPort"] is null)options.NativePartyTcpRelayPort=11003;
                if(network["NativePartyUdpRelayFirstPort"] is null)options.NativePartyUdpRelayFirstPort=11100;
                if(network["NativePartyUdpRelayPortCount"] is null)options.NativePartyUdpRelayPortCount=384;
            }
            options.Validate();
            var testModules=builder.Configuration.GetSection("TestModules").Get<TestModuleOptions>() ?? new();testModules.Validate(options);
            var gameplay=builder.Configuration.GetSection("Gameplay").Get<LocalEntryOptions>() ?? new();gameplay.Validate(testModules.CounterEnabled,options);
            LocalFixedExpirationPolicy.DisableFixedExpirations=gameplay.DisableFixedExpirations;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=options.Client110BridgeEnabled&&gameplay.DisableFixedExpirations;
            LocalFixedExpirationPolicy.ExtendFixedExpirationsOnWire=options.Client110BridgeEnabled&&gameplay.DisableFixedExpirations;
            builder.Services.AddSingleton(gameplay);
            bool cloudEnabled=string.Equals(Environment.GetEnvironmentVariable("S9A1_CLOUD_ENABLED"),"true",StringComparison.OrdinalIgnoreCase);
            if(options.Client110BakalTestCardCompletionEnabled&&cloudEnabled)
                throw new InvalidOperationException("Bakal card completion testing is available only with local account admission.");
            if(directEnabled&&!cloudEnabled)throw new InvalidOperationException("Direct TLS requires S9A1_CLOUD_ENABLED=true and the cloud account schema.");
            if((cloudEnabled||directEnabled)&&!gameplay.LocalAccountEnabled)throw new InvalidOperationException("Cloud admission requires the formal game entry mode.");
            bool direct100=directEnabled&&!options.Client110BridgeEnabled;
            bool direct110=directEnabled&&options.Client110BridgeEnabled;
            using var directCertificate=direct100?System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12FromFile(
                Environment.GetEnvironmentVariable("HF100_GATEWAY_CERTIFICATE")??throw new InvalidOperationException("Direct TLS requires HF100_GATEWAY_CERTIFICATE."),
                Environment.GetEnvironmentVariable("HF100_GATEWAY_CERTIFICATE_PASSWORD")):null;
            CloudDirectAdmission? cloudDirectAdmission=direct100?new(directCertificate!,
                CloudTunnelTicket.ReadKey(Environment.GetEnvironmentVariable("S9A1_CLOUD_TUNNEL_KEY")),gameplay.NativeTownProfile140):null;
            byte[]? client110DirectKey=direct110?CloudTunnelTicket.ReadKey(Environment.GetEnvironmentVariable("S9A1_CLOUD_TUNNEL_KEY")):null;
            if(options.StandaloneNativeEntry)
            {
                if(!SqliteRuntimeConfiguration.IsEnabled(builder.Configuration))
                    throw new InvalidOperationException("Standalone native entry requires SQLite storage.");
                client110DirectKey=StandaloneNativeTicket.LoadOrCreate(root);
            }
            CloudTunnelAdmission? cloudAdmission=cloudEnabled&&!directEnabled
                ?new(CloudTunnelTicket.ReadKey(Environment.GetEnvironmentVariable("S9A1_CLOUD_TUNNEL_KEY")),gameplay.NativeTownProfile140):null;
            string? pvfSha256=null;
            if(gameplay.LocalAccountEnabled)
            {
                options.ConfigureLocalGameChannels(includeSpecialLobbies:true,includeRaids:gameplay.RaidLobbiesEnabled);
                string? clientDirectory=string.IsNullOrWhiteSpace(gameplay.ClientDirectory)?null:Path.GetFullPath(gameplay.ClientDirectory,root);
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {Kind="PvfSource",Path=effective.PvfPath,
                    ClientResourceDirectory=effective.ClientResourceDirectory}));
                var pvfIdentity=await PvfStartupIntegrity.CheckAsync(effective.PvfPath,clientDirectory,builder.Configuration["Resources:PvfSha256"]);
                pvfSha256=pvfIdentity.Server.Sha256;
                Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {Kind="PvfStartupIdentity",Identity=pvfIdentity}));
            }
            string diagnostics=effective.OwnedRuntimePath("Diagnostics:Frames"),stop=effective.OwnedRuntimePath("Lifecycle:StopFile");
            if(!requestStop && !prepareClient && !checkInputs)
            {
                runtimeLog=new RuntimeLogging(root,capacity:1024,runId:runId);
                fatalHandler=(_,eventArgs)=>WriteFatal(runtimeLog,eventArgs.ExceptionObject as Exception ?? new Exception(eventArgs.ExceptionObject?.ToString()),"AppDomain.UnhandledException");
                unobservedHandler=(_,eventArgs)=>WriteFatal(runtimeLog,eventArgs.Exception,"TaskScheduler.UnobservedTaskException");
                AppDomain.CurrentDomain.UnhandledException+=fatalHandler;
                TaskScheduler.UnobservedTaskException+=unobservedHandler;
            }
            builder.Logging.AddProvider(runtimeLog!);
            bool sqliteMode = SqliteRuntimeConfiguration.IsEnabled(effective.Settings);
            SqliteRuntimeConfiguration? sqlite = null;
            MySqlRuntimeConfiguration? database = null;
            Guid storageId;
            if (sqliteMode)
            {
                SqliteRuntimeConfiguration.RequireStandalone(cloudEnabled, directEnabled, gameplay, testModules,
                    storageProof is not null, activationMarkerSha256 is not null);
                sqlite = SqliteRuntimeConfiguration.Load(effective.Settings, root);
                storageId = sqlite.DatabaseId;
            }
            else
            {
                database = MySqlRuntimeConfiguration.Load(effective.Settings);
                if (storageProof is { } expectedStorage && database.DatabaseId != expectedStorage.DatabaseId)
                    throw new InvalidOperationException("The configured MySQL logical database differs from the reviewed backup.");
                storageId = database.DatabaseId;
            }
            var testDatabase = !sqliteMode && testModules.CounterEnabled ? MySqlRuntimeConfiguration.Load(effective.Settings, test: true) : null;
            if (testDatabase is not null && database is not null)
                MySqlRuntimeConfiguration.RequireSeparateTestDatabase(database, testDatabase);
            MySqlFirstWriterProof? firstWriter = null;
            if (activationMarkerSha256 is not null)
            {
                using var hostAssembly = File.OpenRead(typeof(Program).Assembly.Location);
                string hostAssemblySha256 = Convert.ToHexString(await SHA256.HashDataAsync(hostAssembly));
                firstWriter = new(activationMarkerSha256, hostAssemblySha256, pvfSha256);
            }
            MySqlWriteLease? databaseLease = null;
            MySqlWriteLease? testDatabaseLease = null;
            try
            {
            if (database is not null)
                databaseLease = await database.AcquireAsync(
                    cloudEnabled ? CloudAccountSchema.Manifest : gameplay.LocalAccountEnabled ? "foundation,local-entry" : "foundation",
                    default, storageProof?.Generation, firstWriter);
            if (testDatabase is not null)
                testDatabaseLease = await testDatabase.AcquireAsync(
                    testModules.SharedBoundaryEnabled ? "foundation,counter,adjustment" : "foundation,counter", default);
            string pvf=effective.PvfPath,probe=effective.PvfProbe;
            if(File.Exists(stop)) File.Delete(stop); // Owned stop request only; never touches the original service.
            builder.Services.Configure<HostOptions>(o=>o.ShutdownTimeout=TimeSpan.FromSeconds(15));
            RegisterServices(builder,options,gameplay,testModules,effective,root,pvf,probe,pvfSha256,
                diagnostics,stop,storageId,databaseLease,testDatabaseLease,cloudDirectAdmission,cloudAdmission,runtimeLog!,client110DirectKey,sqlite);
            var host=builder.Build();Exception? primaryFailure=null;
            try
            {
                var log=host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Serve100.Runtime");
                log.LogInformation("ServerRunStarting {RunId} {EventsPath} {HostPath}",runtimeLog!.RunId,runtimeLog.EventsPath,typeof(Program).Assembly.Location);
                log.LogInformation("StartupBootstrap Milliseconds={Milliseconds}",Math.Round(bootstrapClock.Elapsed.TotalMilliseconds,2));
                var servicesClock=System.Diagnostics.Stopwatch.StartNew();
                // 先单次打开 PVF 与准备缓存，再并行预热互不依赖的 DI 单例，避免 20+ 个目录在构造期串行排队。
                _=host.Services.GetRequiredService<PvfResourceProvider>().Probe(probe);
                if (gameplay.LocalAccountEnabled)
                {
                    Action Timed(string label, Action work) => () =>
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        work();
                        if (sw.ElapsedMilliseconds >= 500)
                            log.LogInformation("StartupServicePrewarm Name={Name} Milliseconds={Milliseconds}", label, Math.Round(sw.Elapsed.TotalMilliseconds, 2));
                    };
                    var prewarmActions = new List<Action>
                    {
                        Timed("LegionBakal", () => _ = host.Services.GetService<Client110LegionBakalCatalog>()),
                        Timed("BakalRaidOptions", () => _ = host.Services.GetService<Client110BakalRaidOptions>()),
                        Timed("WeiyangGround", () => _ = host.Services.GetService<LocalWeiyangGroundRules>()),
                        Timed("AradConquest", () => _ = host.Services.GetService<LocalAradConquestService>()),
                        Timed("DamageFont", () => _ = host.Services.GetService<LocalDamageFontCatalog>()),
                        Timed("EpicDesign", () => _ = host.Services.GetService<LocalEpicDesignCatalog>()),
                        Timed("AdventureDirectory", () => _ = host.Services.GetService<LocalAdventureDirectory>()),
                    };
                    if (gameplay.RaidLobbiesEnabled)
                    {
                        prewarmActions.Add(Timed("LegacyRaids", () =>
                        {
                            _ = host.Services.GetService<LocalRaidStageCatalog>();
                            _ = host.Services.GetService<LocalRaidDungeonCatalog>();
                            _ = host.Services.GetService<ILocalRaidSourceRewardCatalog>();
                            _ = host.Services.GetService<ILocalRaidBiddingSourceCatalog>();
                            _ = host.Services.GetService<ILocalRaidLobbyCatalog>();
                        }));
                    }
                    if (options.Client110BridgeEnabled)
                    {
                        prewarmActions.Add(Timed("110Achievement", () => _ = host.Services.GetService<Client110AchievementSupport>()));
                        prewarmActions.Add(Timed("110AdventureCollection", () => _ = host.Services.GetService<Client110AdventureCollectionSupport>()));
                        prewarmActions.Add(Timed("110MonsterCollection", () => _ = host.Services.GetService<Client110MonsterCollectionSupport>()));
                        prewarmActions.Add(Timed("110AradGabriel", () => _ = host.Services.GetService<LocalAradGabrielSupport>()));
                        prewarmActions.Add(Timed("110Return", () => _ = host.Services.GetService<Client110ReturnSupport>()));
                        prewarmActions.Add(Timed("110CardLottery", () => _ = host.Services.GetService<Client110CardLotterySupport>()));
                        prewarmActions.Add(Timed("110Attendance", () => _ = host.Services.GetService<Client110AttendanceEventsSupport>()));
                        prewarmActions.Add(Timed("110GrowthSupport", () => _ = host.Services.GetService<Client110GrowthSupportSupport>()));
                        prewarmActions.Add(Timed("110ExchangePayment", () => _ = host.Services.GetService<Client110ExchangePaymentItemSupport>()));
                        prewarmActions.Add(Timed("110MainMission", () => _ = host.Services.GetService<Client110MainMissionSupport>()));
                    }
                    Parallel.Invoke(new ParallelOptions { MaxDegreeOfParallelism = 4 }, prewarmActions.ToArray());
                }
                _=host.Services.GetServices<IHostedService>().ToArray();
                log.LogInformation("StartupPhase Phase={Phase} Milliseconds={Milliseconds}","ServiceConstruction",Math.Round(servicesClock.Elapsed.TotalMilliseconds,2));
                var loading=host.Services.GetRequiredService<PvfResourceProvider>().StartupMilliseconds;
                log.LogInformation("StartupResourceOpen ArchiveMilliseconds={ArchiveMilliseconds} ParsedCacheMilliseconds={ParsedCacheMilliseconds} TextCacheMilliseconds={TextCacheMilliseconds} Parallel=true",
                    Math.Round(loading.Archive,2),Math.Round(loading.ParsedCache,2),Math.Round(loading.TextCache,2));
                var client110InitTemplates = host.Services.GetService<LocalPvfItemTemplates>();
                var achievements = host.Services.GetService<Client110AchievementSupport>()?.Catalog;
                var advCollection = host.Services.GetService<Client110AdventureCollectionSupport>()?.Catalog;
                var monsterCollection = host.Services.GetService<Client110MonsterCollectionSupport>()?.Catalog;
                var aradGabriel = host.Services.GetService<LocalAradGabrielSupport>()?.Catalog is { Enabled: true } gabriel ? gabriel : null;
                if (client110InitTemplates is not null)
                {
                    var bulkIds = new List<uint>();
                    if (achievements is not null)
                        bulkIds.AddRange(achievements.Definitions.SelectMany(row => row.Tiers)
                            .Concat(achievements.Categories.SelectMany(row => row.Tiers))
                            .SelectMany(tier => tier.Rewards).Where(reward => reward.Kind == 9).Select(reward => reward.ItemId));
                    if (advCollection is not null)
                        bulkIds.AddRange(advCollection.Cards.Groups.Values.Concat(advCollection.Equips.Groups.Values)
                            .SelectMany(group => group.ItemRewards).Select(reward => reward.ItemId));
                    if (monsterCollection is not null)
                        bulkIds.AddRange(monsterCollection.Groups.Values
                            .SelectMany(group => group.Rewards).Select(step => step.ItemId));
                    if (aradGabriel is not null)
                        bulkIds.AddRange(aradGabriel.Offers.Select(offer => offer.ItemId));
                    if (bulkIds.Count > 0)
                        client110InitTemplates.Prepare(bulkIds);
                }
                var mysqlStore = host.Services.GetService<MySqlStateStore>();
                if (mysqlStore is not null)
                {
                    if (achievements is not null)
                        mysqlStore.InitializeClient110Achievements(achievements, client110InitTemplates!.Get);
                    if (advCollection is not null)
                        mysqlStore.InitializeClient110AdventureCollection(advCollection, client110InitTemplates!.Get);
                    if (monsterCollection is not null)
                        mysqlStore.InitializeClient110MonsterCollection(monsterCollection, client110InitTemplates!.Get);
                    if (host.Services.GetService<Client110SkinStorageCatalog>() is { } skinStorageCatalog)
                    {
                        skinStorageCatalog.Prepare();
                        mysqlStore.InitializeClient110SkinStorage(
                            skinStorageCatalog, host.Services.GetService<ILocalTownRoutes>());
                        LocalActorProjection.Client110RosterWeaponSkinsResolver = mysqlStore.ReadRosterWeaponSkinsAsync;
                    }
                    if (aradGabriel is not null)
                        mysqlStore.InitializeAradGabriel(aradGabriel, client110InitTemplates!.Get);
                    if (host.Services.GetService<Client110ReturnSupport>()?.Catalog is { } returnCatalog)
                        await mysqlStore.InitializeClient110ReturnAsync(returnCatalog, cloudEnabled, default);
                    if (host.Services.GetService<Client110CardLotterySupport>()?.Catalog is { } cardLotteryCatalog)
                    {
                        var templates = host.Services.GetRequiredService<LocalPvfItemTemplates>();
                        var commerce = host.Services.GetService<LocalCommerceCatalog>();
                        uint[] lotteryBoxes =
                        [
                            490713543u, 490713544u, 490713545u, 490713546u,
                            490713782u, 490713783u, 490713784u, 490713785u,
                            490713646u, 490713702u
                        ];
                        commerce?.PrepareGiftBoxes(lotteryBoxes, templates);
                        mysqlStore.SetClient110CardLotteryCatalog(cardLotteryCatalog);
                    }
                    if (host.Services.GetService<Client110ExchangePaymentItemSupport>()?.Catalog is { } exchangePaymentItemCatalog)
                        mysqlStore.SetClient110ExchangePaymentItemCatalog(exchangePaymentItemCatalog);
                    if (host.Services.GetService<Client110MainMissionSupport>()?.Catalog is { } mainMission)
                    {
                        var monsterCatalog = host.Services.GetService<LocalDungeonDropCatalog>();
                        mysqlStore.InitializeClient110MainMission(mainMission,
                            monsterCatalog is null ? null : monsterCatalog.IsNamedMonster);
                    }
                }
                else if (host.Services.GetService<SqliteLocalStorage>() is { } sqliteStorage)
                {
                    // 单机只绑定真正实现了的目录：冒险图鉴和装备图鉴走同一份 PVF 目录。
                    if (advCollection is not null)
                        sqliteStorage.InitializeClient110AdventureCollection(advCollection, client110InitTemplates!.Get);
                    if (host.Services.GetService<Client110SkinStorageCatalog>() is { } sqliteSkinCatalog)
                    {
                        sqliteSkinCatalog.Prepare();
                        if (host.Services.GetService<IClient110SkinStorageStore>() is { } sqliteSkinStore)
                            LocalActorProjection.Client110RosterWeaponSkinsResolver = sqliteSkinStore.ReadRosterWeaponSkinsAsync;
                    }
                }
                await host.StartAsync();
                if(gameplay.LocalAccountEnabled)
                    log.LogInformation("LocalExperienceEventConfigured Multiplier={Multiplier} QuestCompletion=true MonsterDeath={MonsterDeath} Policy=LocalExperienceEvent/v1",gameplay.ExperienceMultiplier,gameplay.ClientDelegatedCombatEnabled);
                if(gameplay.LocalAccountEnabled)
                    log.LogInformation("LocalRaidChallengePolicyConfigured Unlimited={Unlimited} EachCompletionRewards={UnlimitedRewards} TicketsAndFatigue=Source",gameplay.UnlimitedRaidChallenges,gameplay.UnlimitedRaidChallenges);
                await ObserveDiagnosticsAsync(host,runtimeLog);
                log.LogInformation("ServerRunStopped {RunId}",runtimeLog.RunId);
            }
            catch(Exception error){primaryFailure=error;throw;}
            finally{await DisposeHostAsync(host,runtimeLog!,primaryFailure);}
            }
            finally
            {
                if (testDatabaseLease is not null) await testDatabaseLease.DisposeAsync();
                if (databaseLease is not null) await databaseLease.DisposeAsync();
            }
            await runtimeLog!.DisposeAsync();return 0;
        }
        catch(Exception ex) { if(runtimeLog!=null)WriteFatal(runtimeLog,ex,"Main.StartupOrShutdownFailed");Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new {Outcome="StartupOrShutdownFailed",RunId=runtimeLog?.RunId,Error=ex.ToString()}));return 1; }
        finally
        {
            if(fatalHandler!=null)AppDomain.CurrentDomain.UnhandledException-=fatalHandler;
            if(unobservedHandler!=null)TaskScheduler.UnobservedTaskException-=unobservedHandler;
            if(runtimeLog!=null){try{await runtimeLog.DisposeAsync();}catch(Exception error){Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{Outcome="RuntimeLogDrainFailed",RunId=runtimeLog.RunId,Error=error.ToString()}));}}
            Console.SetOut(originalOut);Console.SetError(originalError);
            Exception? consoleFailure=null;
            foreach(var writer in new[]{boundedOut,boundedError})
                try{writer?.Dispose();}catch(Exception error){consoleFailure??=error;originalError.WriteLine("Bounded console drain failed: "+error);}
            if(consoleFailure!=null)System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(consoleFailure).Throw();
        }
    }
    private static async Task RecoverRaidStartupAsync(IServiceProvider services,CancellationToken token)
    {
        if (services.GetRequiredService<ILocalRaidRewardStore>() is MySqlStateStore store)
        {
            var result=await store.RecoverSharedRaidAttemptsAsync(token);
            await services.GetRequiredService<LocalRaidBiddingCoordinator>().RecoverStartupAsync(token);
            var biddingPolicy=services.GetRequiredService<LocalEntryOptions>().RaidBiddingPolicy();
            services.GetRequiredService<ILogger<FoundationService>>().LogInformation(
                "RaidBiddingPolicyConfigured NewAuctionsEnabled={Enabled} DividendPolicy={Policy} ExistingEntitlements=DurableFrozenPolicy NativeUI=NOT_OBSERVED",
                biddingPolicy is not null,biddingPolicy?.ToString()??"UNCONFIGURED");
            services.GetRequiredService<ILogger<FoundationService>>().LogInformation(
                "RaidRuntimeRecovered Policy={Policy} Lease={Lease} Raids={Raids} Members={Members}",result.Policy,result.LeaseId,result.Raids,result.Members);
        }
        else
        {
            await services.GetRequiredService<LocalRaidBiddingCoordinator>().RecoverStartupAsync(token);
            services.GetRequiredService<ILogger<FoundationService>>().LogInformation(
                "SqliteStandaloneRaidRecoverySkipped DurableRaidLedgers=unavailable ClientUI=NOT_OBSERVED");
        }
        services.GetRequiredService<ILogger<FoundationService>>().LogInformation(
            "RaidResourcesPrepared Types={Types} Layouts={Layouts} PvfReadonly=true ClientUI=NOT_OBSERVED",
            services.GetRequiredService<LocalRaidResourceCatalog>().Definitions.Length,
            services.GetRequiredService<LocalRaidDungeonCatalog>().Layouts.Length);
    }
    private static void WriteFatal(RuntimeLogging logger,Exception error,string origin)
    {try{logger.Fatal(error,origin);}catch(Exception failure){Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{Outcome="FatalLogWriteFailed",RunId=logger.RunId,Origin=origin,OriginalError=error.ToString(),LoggingError=failure.ToString()}));}}
    internal static async Task DisposeHostAsync(IHost host,RuntimeLogging runtimeLog,Exception? primaryFailure)
    {
        try
        {
            if(host is IAsyncDisposable asyncHost)await asyncHost.DisposeAsync();
            else host.Dispose();
        }
        catch(Exception cleanup) when(primaryFailure!=null)
        {
            WriteFatal(runtimeLog,cleanup,"HostDisposeSecondaryFailure");
            Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{Outcome="HostDisposeSecondaryFailure",RunId=runtimeLog.RunId,
                OriginalError=primaryFailure.ToString(),CleanupError=cleanup.ToString()}));
        }
    }
    internal static async Task ObserveDiagnosticsAsync(IHost host,RuntimeLogging runtimeLog)
    {
        Task shutdown=host.WaitForShutdownAsync();
        Task completed=await Task.WhenAny(shutdown,runtimeLog.Completion,host.Services.GetRequiredService<JsonLinesDiagnosticSink>().Completion);
        if(completed!=shutdown)
        {
            Exception failure;
            try{await completed;failure=new InvalidOperationException("A diagnostic writer stopped while the server was still running");}
            catch(Exception error){failure=error;}
            WriteFatal(runtimeLog,failure,"DiagnosticsWriterFailure");
            // Logging itself may be broken: stop network ownership directly, then preserve the first disk failure.
            try{await host.Services.GetRequiredService<TcpServer>().StopAsync();}
            catch(Exception cleanup){Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{Outcome="DiagnosticFailureNetworkCleanup",RunId=runtimeLog.RunId,Error=cleanup.ToString()}));}
            try{host.Services.GetRequiredService<IHostApplicationLifetime>().StopApplication();await shutdown;}
            catch(Exception cleanup){Console.Error.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{Outcome="DiagnosticFailureHostCleanup",RunId=runtimeLog.RunId,Error=cleanup.ToString()}));}
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
        await shutdown;
    }
}
