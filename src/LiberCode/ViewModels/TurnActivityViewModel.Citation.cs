using LiberCode.Core.Orchestration;

namespace LiberCode.ViewModels;

public sealed partial class TurnActivityViewModel
{
    public bool CanQuoteThisStep => ToolStepCitation.CanCite(Item.Kind) &&
        ToolStepCitation.IsSafeActivityId(Item.Id);
}
