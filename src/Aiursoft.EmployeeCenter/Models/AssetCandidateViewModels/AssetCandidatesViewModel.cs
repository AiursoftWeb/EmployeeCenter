using System.ComponentModel.DataAnnotations;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.UiStack.Layout;

namespace Aiursoft.EmployeeCenter.Models.AssetCandidateViewModels;

public class AssetCandidatesViewModel : UiStackLayoutViewModel
{
    public AssetCandidatesViewModel() => PageTitle = "Asset Candidates";
    public List<AssetCandidate> Candidates { get; set; } = new();
    public int PendingCount { get; set; }
    public Dictionary<Guid, Guid> RegisteredAssetIds { get; set; } = new();
    public int AwaitingRegistrationCount => Candidates.Count(candidate =>
        candidate.Status == AssetCandidateStatus.ConfirmedForRegistration && !RegisteredAssetIds.ContainsKey(candidate.Id));
}

public class ResolveAssetCandidateViewModel
{
    public Guid Id { get; set; }
    [Required, MaxLength(2000)] public string Reason { get; set; } = string.Empty;
    public AssetCandidateStatus Resolution { get; set; }
}
