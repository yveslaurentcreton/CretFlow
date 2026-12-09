using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace CretFlow.Api.Access;

internal sealed partial class SetUpOwner(
    OwnerUserManager userManager,
    SignInManager<OwnerUser> signInManager,
    SetupCode setupCode,
    ILogger<SetUpOwner> logger)
{
    private const string DuplicateUserNameCode = nameof(IdentityErrorDescriber.DuplicateUserName);

    private readonly OwnerUserManager _userManager = userManager;
    private readonly SignInManager<OwnerUser> _signInManager = signInManager;
    private readonly SetupCode _setupCode = setupCode;
    private readonly ILogger<SetUpOwner> _logger = logger;

    public async Task<SetUpOwnerOutcome> ExecuteAsync(SetUpOwnerRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (await _userManager.FindOwnerAsync() is not null)
        {
            return new SetUpOwnerOutcome.OwnerExists();
        }

        var owner = new OwnerUser
        {
            Id = OwnerUser.TheOwnerId,
            UserName = request.UserName.Trim(),
            DisplayName = request.DisplayName.Trim(),
        };
        IdentityResult created;
        try
        {
            created = await _userManager.CreateAsync(owner, request.Password);
        }
        catch (DbUpdateException)
        {
            // Another setup request stored the owner between the check above and this insert.
            return new SetUpOwnerOutcome.SetUpConcurrently();
        }

        if (created.Errors.Any(error => error.Code == DuplicateUserNameCode))
        {
            return new SetUpOwnerOutcome.SetUpConcurrently();
        }

        if (!created.Succeeded)
        {
            return new SetUpOwnerOutcome.Rejected(IdentityErrors.ByField(created));
        }

        _setupCode.Retire();
        await _signInManager.SignInAsync(owner, isPersistent: true);
        LogOwnerCreated(_logger);
        return new SetUpOwnerOutcome.Created();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The owner account was created")]
    private static partial void LogOwnerCreated(ILogger logger);
}

internal sealed record SetUpOwnerRequest(string DisplayName, string UserName, string Password, string? SetupCode)
{
    // The password and the setup code never reach a log, an exception or a debugger's view.
    public override string ToString() => nameof(SetUpOwnerRequest);
}

internal abstract record SetUpOwnerOutcome
{
    private SetUpOwnerOutcome()
    {
    }

    public sealed record Created : SetUpOwnerOutcome;

    public sealed record OwnerExists : SetUpOwnerOutcome;

    public sealed record SetUpConcurrently : SetUpOwnerOutcome;

    public sealed record Rejected(IReadOnlyDictionary<string, string[]> Errors) : SetUpOwnerOutcome;
}
