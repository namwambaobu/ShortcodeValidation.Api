using Microsoft.EntityFrameworkCore;
using ShortcodeValidation.Api.Features.FundTransfer;
using ShortcodeValidation.Api.Infrastructure.Database;

public class HandleMpesaCallback
{
    public static async Task<IResult> Handle(
    MpesaCallbackRequest request,
    AppDbContext db,
    FundTransferClient transferClient,
    ILogger<HandleMpesaCallback> logger)
{
    logger.LogInformation("Received M-Pesa callback: {@Request}", request);

    var existing = await db.Transactions
        .FirstOrDefaultAsync(x => x.ExternalReference == request.Reference);

    if (existing != null)
    {
        logger.LogWarning("Duplicate transaction: {Reference}", request.Reference);
        return Results.BadRequest("Duplicate transaction");
    }

    var shortcode = await db.Shortcodes
        .FirstOrDefaultAsync(x => x.Code == request.Shortcode);

    if (shortcode == null)
    {
        logger.LogError("Shortcode not found: {Shortcode}", request.Shortcode);
        return Results.BadRequest("Shortcode does not exist");
    }

    if (!shortcode.IsActive || !shortcode.IsApproved)
    {
        logger.LogWarning("Invalid shortcode status: {Shortcode}", request.Shortcode);
        return Results.BadRequest("Shortcode is not active or approved");
    }

    var transaction = new Transaction
    {
        Id = Guid.NewGuid(),
        Amount = request.Amount,
        PhoneNumber = request.PhoneNumber,
        Shortcode = request.Shortcode,
        AccountNumber = shortcode.AccountNumber,
        ExternalReference = request.Reference,
        Status = "Pending",
        CreatedOn = DateTime.UtcNow
    };

    db.Transactions.Add(transaction);
    await db.SaveChangesAsync();

    // 🔥 CALL FUND TRANSFER API
    var transferResponse = await transferClient.TransferAsync(new FundTransferRequest
    {
        AccountNumber = transaction.AccountNumber,
        Amount = transaction.Amount,
        Reference = transaction.ExternalReference
    });

    if (transferResponse == null || transferResponse.Status != "SUCCESS")
    {
        transaction.Status = "Failed";
        transaction.FailureReason = transferResponse?.Message ?? "Unknown error";

        await db.SaveChangesAsync();

        logger.LogError("Transfer failed: {Reason}", transaction.FailureReason);

        return Results.BadRequest("Transfer failed");
    }

    // ✅ SUCCESS
    transaction.Status = "Success";
    await db.SaveChangesAsync();

    logger.LogInformation("Transaction successful: {TransactionId}", transaction.Id);

    return Results.Ok("Transaction completed successfully");
}
}