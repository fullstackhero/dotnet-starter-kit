using System.Net;
using System.Security.Claims;
using Finbuckle.MultiTenant;
using Finbuckle.MultiTenant.Abstractions;
using FSH.Framework.Core.Exceptions;
using FSH.Framework.Eventing.Outbox;
using FSH.Framework.Jobs.Services;
using FSH.Framework.Mailing.Services;
using FSH.Framework.Shared.Constants;
using FSH.Framework.Shared.Multitenancy;
using FSH.Modules.Identity.Domain;
using FSH.Modules.Identity.Localization;
using FSH.Modules.Identity.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Localization;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Identity.Tests.Services;

/// <summary>
/// Registration saves the user first and grants the Basic role second. When the grant fails,
/// either as a failed <see cref="IdentityResult"/> or as a store exception (no Basic role in the
/// tenant), registration must fail and must not leave the saved user behind: a role-less account
/// can sign in with no permissions, and a retry with the same e-mail is refused as a duplicate
/// (or, for an external sign-in, finds and returns that role-less account).
/// </summary>
public sealed class DefaultRoleAssignmentTests
{
    private static readonly IdentityError ConcurrencyFailure = new()
    {
        Code = nameof(IdentityErrorDescriber.ConcurrencyFailure),
        Description = "Optimistic concurrency failure, object has been modified.",
    };

    private readonly UserManager<FshUser> _userManager = Substitute.For<UserManager<FshUser>>(
        Substitute.For<IUserStore<FshUser>>(), null, null, null, null, null, null, null, null);

    public DefaultRoleAssignmentTests()
    {
        _userManager.CreateAsync(Arg.Any<FshUser>()).Returns(IdentityResult.Success);
        _userManager.CreateAsync(Arg.Any<FshUser>(), Arg.Any<string>()).Returns(IdentityResult.Success);
        _userManager.DeleteAsync(Arg.Any<FshUser>()).Returns(IdentityResult.Success);
    }

    private UserRegistrationService CreateSut()
    {
        var tenant = Substitute.For<IMultiTenantContextAccessor<AppTenantInfo>>();
        tenant.MultiTenantContext.Returns(new MultiTenantContext<AppTenantInfo>(new AppTenantInfo("root", "root")));

        // No DbContext: once the role grant has failed, nothing else may run.
        return new UserRegistrationService(
            _userManager,
            db: null!,
            Substitute.For<IJobService>(),
            Substitute.For<IMailService>(),
            tenant,
            Substitute.For<IOutboxStore>(),
            Substitute.For<IStringLocalizer<IdentityResources>>());
    }

    private Task<string> RegisterAsync() => CreateSut().RegisterAsync(
        "New", "Person", "new.person@example.com", "new.person", "Pa$$w0rd!", "Pa$$w0rd!", "+15550100", "https://localhost", CancellationToken.None);

    private Task<string> ExternalSignInAsync() => CreateSut().GetOrCreateFromPrincipalAsync(
        new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Email, "new.person@example.com")], authenticationType: "external")));

    [Fact]
    public async Task RegisterAsync_Should_FailAndRemoveUser_When_DefaultRoleGrantFails()
    {
        _userManager.AddToRoleAsync(Arg.Any<FshUser>(), RoleConstants.Basic).Returns(IdentityResult.Failed(ConcurrencyFailure));

        var ex = await Should.ThrowAsync<CustomException>(RegisterAsync);

        ex.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        ex.ErrorMessages.ShouldContain(ConcurrencyFailure.Description);
        await _userManager.Received(1).DeleteAsync(Arg.Is<FshUser>(u => u.Email == "new.person@example.com"));
    }

    [Fact]
    public async Task RegisterAsync_Should_RemoveUser_When_DefaultRoleDoesNotExist()
    {
        _userManager.AddToRoleAsync(Arg.Any<FshUser>(), RoleConstants.Basic)
            .ThrowsAsync(new InvalidOperationException("Role BASIC does not exist."));

        await Should.ThrowAsync<InvalidOperationException>(RegisterAsync);

        await _userManager.Received(1).DeleteAsync(Arg.Is<FshUser>(u => u.Email == "new.person@example.com"));
    }

    [Fact]
    public async Task GetOrCreateFromPrincipalAsync_Should_FailAndRemoveUser_When_DefaultRoleGrantFails()
    {
        _userManager.AddToRoleAsync(Arg.Any<FshUser>(), RoleConstants.Basic).Returns(IdentityResult.Failed(ConcurrencyFailure));

        var ex = await Should.ThrowAsync<CustomException>(ExternalSignInAsync);

        ex.ErrorMessages.ShouldContain(ConcurrencyFailure.Description);
        await _userManager.Received(1).DeleteAsync(Arg.Is<FshUser>(u => u.Email == "new.person@example.com"));
    }

    [Fact]
    public async Task GetOrCreateFromPrincipalAsync_Should_RemoveUser_When_DefaultRoleDoesNotExist()
    {
        _userManager.AddToRoleAsync(Arg.Any<FshUser>(), RoleConstants.Basic)
            .ThrowsAsync(new InvalidOperationException("Role BASIC does not exist."));

        await Should.ThrowAsync<InvalidOperationException>(ExternalSignInAsync);

        await _userManager.Received(1).DeleteAsync(Arg.Is<FshUser>(u => u.Email == "new.person@example.com"));
    }
}
