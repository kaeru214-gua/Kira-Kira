using System;

namespace kirakira.Flv.Pipeline
{
    public interface ISimpleProcessingRule : IProcessingRule
    {
        void Run(FlvProcessingContext context, Action next);
    }
}
