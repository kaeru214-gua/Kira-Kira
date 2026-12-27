using System;

namespace kirakira.ToolBox.Tool.DanmakuMerger
{
    public class DanmakuMergerRequest : ICommandRequest<DanmakuMergerResponse>
    {
        public string[] Inputs { get; set; } = Array.Empty<string>();

        public int[]? Offsets { get; set; } = null;

        public double[]? VideoOffsets { get; set; }

        public bool TimestampOnly { get; set; }
        public int Removed { get; internal set; }
        public bool AlignOverlaps { get; set; }

        public string Output { get; set; } = string.Empty;
    }
}
