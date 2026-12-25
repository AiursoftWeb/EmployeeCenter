namespace Aiursoft.EmployeeCenter.Models.AssetsViewModels;

public sealed record AssetReceiptPhotoViewModel(Guid AcceptanceId, string AcceptanceNo, Guid AttachmentId, string FileName, bool FileAvailable);
