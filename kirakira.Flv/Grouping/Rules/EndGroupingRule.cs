using System.Collections.Generic;
using kirakira.Flv.Pipeline.Actions;

namespace kirakira.Flv.Grouping.Rules
{
    public class EndGroupingRule : IGroupingRule
    {
        public bool CanStartWith(Tag tag) => tag.IsEnd();

        public bool CanAppendWith(Tag tag, List<Tag> tags) => false;

        public PipelineAction CreatePipelineAction(List<Tag> tags) => new PipelineEndAction(tags[0]);
    }
}
