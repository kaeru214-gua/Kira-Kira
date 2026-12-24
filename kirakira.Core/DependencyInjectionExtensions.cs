using kirakira.Core;
using kirakira.Core.Api;
using kirakira.Core.Api.Danmaku;
using kirakira.Core.Api.Http;
using kirakira.Core.Config.V3;
using kirakira.Core.Danmaku;
using kirakira.Core.Recording;
using kirakira.Core.Scripting;
using kirakira.Flv;
using Microsoft.Extensions.DependencyInjection;
using Polly.Registry;

namespace kirakira.DependencyInjection
{
    public static class DependencyInjectionExtensions
    {
        public static IServiceCollection AddRecorderConfig(this IServiceCollection services, ConfigV3 config) => services
            .AddSingleton(config)
            .AddSingleton(sp => sp.GetRequiredService<ConfigV3>().Global)
            ;

        public static IServiceCollection AddRecorder(this IServiceCollection services) => services
            .AddSingleton<IMemoryStreamProvider, RecyclableMemoryStreamProvider>()
            .AddRecorderPollyPolicy()
            .AddRecorderApiClients()
            .AddRecorderRecording()
            .AddSingleton<IRecorder, Recorder>()
            .AddSingleton<IRoomFactory, RoomFactory>()
            .AddScoped<IBasicDanmakuWriter, BasicDanmakuWriter>()
            .AddSingleton<UserScriptRunner>()
            ;

        private static IServiceCollection AddRecorderPollyPolicy(this IServiceCollection services) => services
            .AddSingleton<PollyPolicy>()
            .AddSingleton<IReadOnlyPolicyRegistry<string>>(sp => sp.GetRequiredService<PollyPolicy>())
            ;

        public static IServiceCollection AddRecorderApiClients(this IServiceCollection services) => services
            .AddSingleton<HttpApiClient>()
            .AddSingleton<ICookieTester>(sp => sp.GetRequiredService<HttpApiClient>())
            .AddSingleton<PolicyWrappedApiClient<HttpApiClient>>()
            .AddSingleton<IApiClient>(sp => sp.GetRequiredService<PolicyWrappedApiClient<HttpApiClient>>())
            .AddSingleton<IDanmakuServerApiClient>(sp => sp.GetRequiredService<PolicyWrappedApiClient<HttpApiClient>>())
            .AddScoped<IDanmakuClient, DanmakuClient>()
            ;

        public static IServiceCollection AddRecorderRecording(this IServiceCollection services) => services
            .AddScoped<IRecordTaskFactory, RecordTaskFactory>()
            .AddScoped<IFlvProcessingContextWriterFactory, FlvProcessingContextWriterWithFileWriterFactory>()
            .AddScoped<IFlvTagReaderFactory, FlvTagReaderFactory>()
            .AddScoped<ITagGroupReaderFactory, TagGroupReaderFactory>()
            ;
    }
}
