using kirakira.Flv.Pipeline;
using Microsoft.Extensions.DependencyInjection;

namespace kirakira.DependencyInjection
{
    public static class DependencyInjectionExtensions
    {
        public static IServiceCollection AddFlv(this IServiceCollection services) => services
            .AddTransient<IProcessingPipelineBuilder, ProcessingPipelineBuilder>()
            ;
    }
}
