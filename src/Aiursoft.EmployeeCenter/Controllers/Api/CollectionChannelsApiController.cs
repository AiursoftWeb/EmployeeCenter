using Aiursoft.AiurProtocol.Models;
using Aiursoft.AiurProtocol.Server;
using Aiursoft.AiurProtocol.Server.Attributes;
using Aiursoft.EmployeeCenter.Authorization;
using Aiursoft.EmployeeCenter.Entities;
using Aiursoft.EmployeeCenter.SDK.Models;
using Aiursoft.EmployeeCenter.Services.Authentication;
using Aiursoft.EmployeeCenter.Services.FileStorage;
using Aiursoft.WebTools.Attributes;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Aiursoft.EmployeeCenter.Controllers.Api;

[Route("api/v1/collection-channels")]
[Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanViewCollectionChannels)]
[ApiExceptionHandler(PassthroughRemoteErrors = true, PassthroughAiurServerException = true)]
[ApiModelStateChecker]
[LimitPerMin]
[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class CollectionChannelsApiController(
    EmployeeCenterDbContext context,
    StorageService storageService) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] string? status = null,
        [FromQuery] int? payerId = null,
        [FromQuery] int? payeeId = null,
        [FromQuery] int? contractId = null)
    {
        var query = context.CollectionChannels
            .AsNoTracking()
            .Include(c => c.Payer)
            .Include(c => c.Payee)
            .Include(c => c.Contract)
            .Include(c => c.Records)
            .AsQueryable();

        if (!string.IsNullOrWhiteSpace(status))
        {
            if (!Enum.TryParse<CollectionChannelStatus>(status.Trim(), ignoreCase: true, out var parsedStatus))
            {
                return this.InvalidInput($"Invalid status '{status}'. Valid values: {string.Join(", ", Enum.GetNames<CollectionChannelStatus>())}.");
            }
            query = query.Where(c => c.Status == parsedStatus);
        }

        if (payerId.HasValue)
        {
            query = query.Where(c => c.PayerId == payerId.Value);
        }

        if (payeeId.HasValue)
        {
            query = query.Where(c => c.PayeeId == payeeId.Value);
        }

        if (contractId.HasValue)
        {
            query = query.Where(c => c.ContractId == contractId.Value);
        }

        var channels = await query
            .OrderByDescending(c => c.CreateTime)
            .ToListAsync();

        return this.Protocol(new CollectionChannelListResponse
        {
            Code = Code.ResultShown,
            Message = "Collection channels retrieved.",
            Channels = channels.Select(MapChannel).ToList()
        });
    }

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var channel = await context.CollectionChannels
            .AsNoTracking()
            .Include(c => c.Payer)
            .Include(c => c.Payee)
            .Include(c => c.Contract)
            .Include(c => c.Records)
            .FirstOrDefaultAsync(c => c.Id == id);
        if (channel == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Collection channel #{id} not found." });
        }

        return this.Protocol(new CollectionChannelDetailResponse
        {
            Code = Code.ResultShown,
            Message = "Collection channel retrieved.",
            Channel = MapChannel(channel),
            Records = channel.Records
                .OrderByDescending(r => r.DueDate)
                .ThenByDescending(r => r.Id)
                .Select(MapRecord)
                .ToList()
        });
    }

    [HttpPost]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageCollectionChannels)]
    public async Task<IActionResult> Create([FromBody] CreateCollectionChannelRequest request)
    {
        if (!await context.CompanyEntities.AnyAsync(c => c.Id == request.PayerId))
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Payer company entity #{request.PayerId} not found." });
        }

        if (!await context.CompanyEntities.AnyAsync(c => c.Id == request.PayeeId))
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Payee company entity #{request.PayeeId} not found." });
        }

        if (request.ContractId.HasValue && !await context.Contracts.AnyAsync(c => c.Id == request.ContractId.Value))
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Contract #{request.ContractId.Value} not found." });
        }

        if (!Enum.TryParse<RecurringPeriod>(request.RecurringPeriod.Trim(), ignoreCase: true, out var period))
        {
            return this.InvalidInput($"Invalid recurring period '{request.RecurringPeriod}'. Valid values: {string.Join(", ", Enum.GetNames<RecurringPeriod>())}.");
        }

        var channel = new CollectionChannel
        {
            PayerId = request.PayerId,
            PayeeId = request.PayeeId,
            ContractId = request.ContractId,
            ReferenceAmount = ToCents(request.ReferenceAmount),
            Currency = request.Currency.Trim(),
            PaymentMethod = request.PaymentMethod.Trim(),
            StartBillingDate = request.StartBillingDate,
            FirstPaymentDate = request.FirstPaymentDate,
            IsRecurring = request.IsRecurring,
            RecurringPeriod = period,
            Status = CollectionChannelStatus.Active,
            CreateTime = DateTime.UtcNow
        };

        context.CollectionChannels.Add(channel);
        await context.SaveChangesAsync();

        var loaded = await LoadChannelAsync(channel.Id);
        return this.Protocol(new CollectionChannelDetailResponse
        {
            Code = Code.JobDone,
            Message = "Collection channel created.",
            Channel = MapChannel(loaded!),
            Records = []
        });
    }

    [HttpPut("{id:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageCollectionChannels)]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateCollectionChannelRequest request)
    {
        var channel = await context.CollectionChannels.FindAsync(id);
        if (channel == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Collection channel #{id} not found." });
        }

        if (request.PayerId.HasValue)
        {
            if (!await context.CompanyEntities.AnyAsync(c => c.Id == request.PayerId.Value))
            {
                return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Payer company entity #{request.PayerId.Value} not found." });
            }
            channel.PayerId = request.PayerId.Value;
        }

        if (request.PayeeId.HasValue)
        {
            if (!await context.CompanyEntities.AnyAsync(c => c.Id == request.PayeeId.Value))
            {
                return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Payee company entity #{request.PayeeId.Value} not found." });
            }
            channel.PayeeId = request.PayeeId.Value;
        }

        if (request.ClearContract)
        {
            channel.ContractId = null;
        }
        else if (request.ContractId.HasValue)
        {
            if (!await context.Contracts.AnyAsync(c => c.Id == request.ContractId.Value))
            {
                return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Contract #{request.ContractId.Value} not found." });
            }
            channel.ContractId = request.ContractId.Value;
        }

        if (request.ReferenceAmount.HasValue)
        {
            channel.ReferenceAmount = ToCents(request.ReferenceAmount.Value);
        }

        if (!string.IsNullOrWhiteSpace(request.Currency))
        {
            channel.Currency = request.Currency.Trim();
        }

        if (!string.IsNullOrWhiteSpace(request.PaymentMethod))
        {
            channel.PaymentMethod = request.PaymentMethod.Trim();
        }

        if (request.StartBillingDate.HasValue)
        {
            channel.StartBillingDate = request.StartBillingDate.Value;
        }

        if (request.FirstPaymentDate.HasValue)
        {
            channel.FirstPaymentDate = request.FirstPaymentDate.Value;
        }

        if (request.IsRecurring.HasValue)
        {
            channel.IsRecurring = request.IsRecurring.Value;
        }

        if (!string.IsNullOrWhiteSpace(request.RecurringPeriod))
        {
            if (!Enum.TryParse<RecurringPeriod>(request.RecurringPeriod.Trim(), ignoreCase: true, out var period))
            {
                return this.InvalidInput($"Invalid recurring period '{request.RecurringPeriod}'. Valid values: {string.Join(", ", Enum.GetNames<RecurringPeriod>())}.");
            }
            channel.RecurringPeriod = period;
        }

        if (!string.IsNullOrWhiteSpace(request.Status))
        {
            if (!Enum.TryParse<CollectionChannelStatus>(request.Status.Trim(), ignoreCase: true, out var parsedStatus))
            {
                return this.InvalidInput($"Invalid status '{request.Status}'. Valid values: {string.Join(", ", Enum.GetNames<CollectionChannelStatus>())}.");
            }
            channel.Status = parsedStatus;
        }

        await context.SaveChangesAsync();

        var loaded = await LoadChannelAsync(channel.Id);
        return this.Protocol(new CollectionChannelDetailResponse
        {
            Code = Code.JobDone,
            Message = "Collection channel updated.",
            Channel = MapChannel(loaded!),
            Records = loaded!.Records
                .OrderByDescending(r => r.DueDate)
                .ThenByDescending(r => r.Id)
                .Select(MapRecord)
                .ToList()
        });
    }

    [HttpPost("{id:int}/terminate")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageCollectionChannels)]
    public async Task<IActionResult> Terminate(int id)
    {
        var channel = await context.CollectionChannels.FindAsync(id);
        if (channel == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Collection channel #{id} not found." });
        }

        channel.Status = CollectionChannelStatus.Terminated;
        await context.SaveChangesAsync();

        var loaded = await LoadChannelAsync(channel.Id);
        return this.Protocol(new CollectionChannelDetailResponse
        {
            Code = Code.JobDone,
            Message = "Collection channel terminated.",
            Channel = MapChannel(loaded!),
            Records = loaded!.Records
                .OrderByDescending(r => r.DueDate)
                .ThenByDescending(r => r.Id)
                .Select(MapRecord)
                .ToList()
        });
    }

    [HttpPost("{channelId:int}/records")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageCollectionChannels)]
    public async Task<IActionResult> CreateRecord(int channelId, [FromBody] CreateCollectionRecordRequest request)
    {
        var channel = await context.CollectionChannels
            .Include(c => c.Records)
            .FirstOrDefaultAsync(c => c.Id == channelId);
        if (channel == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Collection channel #{channelId} not found." });
        }

        if (!channel.IsRecurring && channel.Records.Count > 0)
        {
            return this.InvalidInput("Non-recurring channel can only have one record.");
        }

        if (!Enum.TryParse<CollectionRecordStatus>(request.Status.Trim(), ignoreCase: true, out var status))
        {
            return this.InvalidInput($"Invalid status '{request.Status}'. Valid values: {string.Join(", ", Enum.GetNames<CollectionRecordStatus>())}.");
        }

        var fileError = ValidateVaultFile(request.ReceiptPath, "receiptPath")
            ?? ValidateVaultFile(request.InvoicePath, "invoicePath")
            ?? ValidateVaultFile(request.SwiftReceiptPath, "swiftReceiptPath");
        if (fileError != null)
        {
            return this.InvalidInput(fileError);
        }

        var record = new CollectionRecord
        {
            ChannelId = channelId,
            ExpectedAmount = ToCents(request.ExpectedAmount),
            ActualAmount = ToCents(request.ActualAmount),
            DueDate = request.DueDate,
            PaidDate = request.PaidDate,
            ReceiptPath = NormalizeOptional(request.ReceiptPath),
            InvoicePath = NormalizeOptional(request.InvoicePath),
            SwiftReceiptPath = NormalizeOptional(request.SwiftReceiptPath),
            TransactionId = NormalizeOptional(request.TransactionId),
            Remark = NormalizeOptional(request.Remark),
            Status = status,
            CreateTime = DateTime.UtcNow
        };

        context.CollectionRecords.Add(record);
        await context.SaveChangesAsync();

        return this.Protocol(new CollectionRecordDetailResponse
        {
            Code = Code.JobDone,
            Message = "Collection record created.",
            Record = MapRecord(record)
        });
    }

    [HttpPut("records/{recordId:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageCollectionChannels)]
    public async Task<IActionResult> UpdateRecord(int recordId, [FromBody] UpdateCollectionRecordRequest request)
    {
        var record = await context.CollectionRecords.FindAsync(recordId);
        if (record == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Collection record #{recordId} not found." });
        }

        if (!request.ClearReceipt && request.ReceiptPath != null)
        {
            var err = ValidateVaultFile(request.ReceiptPath, "receiptPath");
            if (err != null) return this.InvalidInput(err);
            record.ReceiptPath = NormalizeOptional(request.ReceiptPath);
        }
        else if (request.ClearReceipt)
        {
            record.ReceiptPath = null;
        }

        if (!request.ClearInvoice && request.InvoicePath != null)
        {
            var err = ValidateVaultFile(request.InvoicePath, "invoicePath");
            if (err != null) return this.InvalidInput(err);
            record.InvoicePath = NormalizeOptional(request.InvoicePath);
        }
        else if (request.ClearInvoice)
        {
            record.InvoicePath = null;
        }

        if (!request.ClearSwiftReceipt && request.SwiftReceiptPath != null)
        {
            var err = ValidateVaultFile(request.SwiftReceiptPath, "swiftReceiptPath");
            if (err != null) return this.InvalidInput(err);
            record.SwiftReceiptPath = NormalizeOptional(request.SwiftReceiptPath);
        }
        else if (request.ClearSwiftReceipt)
        {
            record.SwiftReceiptPath = null;
        }

        if (request.ExpectedAmount.HasValue)
        {
            record.ExpectedAmount = ToCents(request.ExpectedAmount.Value);
        }

        if (request.ActualAmount.HasValue)
        {
            record.ActualAmount = ToCents(request.ActualAmount.Value);
        }

        if (request.DueDate.HasValue)
        {
            record.DueDate = request.DueDate.Value;
        }

        if (request.ClearPaidDate)
        {
            record.PaidDate = null;
        }
        else if (request.PaidDate.HasValue)
        {
            record.PaidDate = request.PaidDate.Value;
        }

        if (request.TransactionId != null)
        {
            record.TransactionId = NormalizeOptional(request.TransactionId);
        }

        if (request.Remark != null)
        {
            record.Remark = NormalizeOptional(request.Remark);
        }

        if (!string.IsNullOrWhiteSpace(request.Status))
        {
            if (!Enum.TryParse<CollectionRecordStatus>(request.Status.Trim(), ignoreCase: true, out var status))
            {
                return this.InvalidInput($"Invalid status '{request.Status}'. Valid values: {string.Join(", ", Enum.GetNames<CollectionRecordStatus>())}.");
            }
            record.Status = status;
        }

        await context.SaveChangesAsync();

        return this.Protocol(new CollectionRecordDetailResponse
        {
            Code = Code.JobDone,
            Message = "Collection record updated.",
            Record = MapRecord(record)
        });
    }

    [HttpDelete("records/{recordId:int}")]
    [Authorize(AuthenticationSchemes = ApiKeyAuthenticationHandler.SchemeName, Policy = AppPermissionNames.CanManageCollectionChannels)]
    public async Task<IActionResult> DeleteRecord(int recordId)
    {
        var record = await context.CollectionRecords.FindAsync(recordId);
        if (record == null)
        {
            return this.Protocol(new AiurResponse { Code = Code.NotFound, Message = $"Collection record #{recordId} not found." });
        }

        context.CollectionRecords.Remove(record);
        await context.SaveChangesAsync();

        return this.Protocol(new AiurResponse { Code = Code.JobDone, Message = "Collection record deleted." });
    }

    private Task<CollectionChannel?> LoadChannelAsync(int id) =>
        context.CollectionChannels
            .AsNoTracking()
            .Include(c => c.Payer)
            .Include(c => c.Payee)
            .Include(c => c.Contract)
            .Include(c => c.Records)
            .FirstOrDefaultAsync(c => c.Id == id);

    private string? ValidateVaultFile(string? path, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var trimmed = path.Trim();
        if (!trimmed.StartsWith("collection-record/", StringComparison.OrdinalIgnoreCase))
        {
            return $"Invalid {fieldName}: path must start with 'collection-record/'. Upload using purpose 'collection'.";
        }

        try
        {
            var physicalPath = storageService.GetFilePhysicalPath(trimmed, isVault: true);
            if (!System.IO.File.Exists(physicalPath))
            {
                return $"Uploaded file for {fieldName} does not exist.";
            }
            return null;
        }
        catch (ArgumentException)
        {
            return $"Invalid file path for {fieldName}.";
        }
    }

    private static long ToCents(decimal amount) =>
        (long)Math.Round(amount * 100m, MidpointRounding.AwayFromZero);

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static CollectionChannelDto MapChannel(CollectionChannel channel) => new()
    {
        Id = channel.Id,
        PayerId = channel.PayerId,
        PayerName = channel.Payer?.CompanyName,
        PayeeId = channel.PayeeId,
        PayeeName = channel.Payee?.CompanyName,
        ContractId = channel.ContractId,
        ContractName = channel.Contract?.Name,
        ReferenceAmount = channel.ReferenceAmount / 100.0m,
        Currency = channel.Currency,
        PaymentMethod = channel.PaymentMethod,
        StartBillingDate = channel.StartBillingDate,
        FirstPaymentDate = channel.FirstPaymentDate,
        IsRecurring = channel.IsRecurring,
        RecurringPeriod = channel.RecurringPeriod.ToString(),
        Status = channel.Status.ToString(),
        CreateTime = channel.CreateTime,
        RecordCount = channel.Records.Count
    };

    private CollectionRecordDto MapRecord(CollectionRecord record) => new()
    {
        Id = record.Id,
        ChannelId = record.ChannelId,
        ExpectedAmount = record.ExpectedAmount / 100.0m,
        ActualAmount = record.ActualAmount / 100.0m,
        DueDate = record.DueDate,
        PaidDate = record.PaidDate,
        ReceiptPath = record.ReceiptPath,
        ReceiptDownloadUrl = string.IsNullOrWhiteSpace(record.ReceiptPath)
            ? null
            : storageService.RelativePathToInternetUrl(record.ReceiptPath, HttpContext, isVault: true),
        InvoicePath = record.InvoicePath,
        InvoiceDownloadUrl = string.IsNullOrWhiteSpace(record.InvoicePath)
            ? null
            : storageService.RelativePathToInternetUrl(record.InvoicePath, HttpContext, isVault: true),
        SwiftReceiptPath = record.SwiftReceiptPath,
        SwiftReceiptDownloadUrl = string.IsNullOrWhiteSpace(record.SwiftReceiptPath)
            ? null
            : storageService.RelativePathToInternetUrl(record.SwiftReceiptPath, HttpContext, isVault: true),
        TransactionId = record.TransactionId,
        Remark = record.Remark,
        Status = record.Status.ToString(),
        CreateTime = record.CreateTime
    };
}
