using System;
using kirakira.Flv;
using kirakira.Flv.Writer;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace kirakira.Core.Recording
{
    internal class FlvProcessingContextWriterWithFileWriterFactory : IFlvProcessingContextWriterFactory
    {
        private readonly IServiceProvider serviceProvider;

        public FlvProcessingContextWriterWithFileWriterFactory(IServiceProvider serviceProvider)
        {
            this.serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        }

        public IFlvProcessingContextWriter CreateWriter(IFlvWriterTargetProvider targetProvider)
        {
            var logger = this.serviceProvider.GetService<ILogger>();
            return new FlvProcessingContextWriter(
                            tagWriter: new FlvTagFileWriter(targetProvider: targetProvider,
                                                            memoryStreamProvider: this.serviceProvider.GetRequiredService<IMemoryStreamProvider>(),
                                                            logger: logger),
                            allowMissingHeader: false,
                            disableKeyframes: false,
                            logger: logger);
        }
    }
}
