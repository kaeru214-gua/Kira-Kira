using kirakira.Flv.Pipeline;

namespace kirakira.ToolBox.Tool.Analyze
{
    public class AnalyzeRequest : ICommandRequest<AnalyzeResponse>
    {
        public string Input { get; set; } = string.Empty;

        public ProcessingPipelineSettings? PipelineSettings { get; set; }
    }
}
