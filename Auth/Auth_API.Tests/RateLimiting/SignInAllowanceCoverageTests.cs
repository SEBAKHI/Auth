using System.Reflection;
using Asp.Versioning;
using Auth.Application.Features.AccountDeletion.Common;
using Auth.Application.Features.AccountDeletion.ConfirmPublicDeletion;
using Auth.Application.Features.AccountDeletion.PublicRequestDeletion;
using Auth.Application.Features.AccountDeletion.RecoverAccount;
using Auth.Application.Features.AccountDeletion.RecoverAccountExternal;
using Auth.Application.Features.AccountDeletion.RecoverAccountWithEmailCode;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Features.Authentication.DelegationConsents;
using Auth.Application.Features.Authentication.EndSession;
using Auth.Application.Features.Authentication.ExternalLogin;
using Auth.Application.Features.Authentication.ForgotPassword;
using Auth.Application.Features.Authentication.Login;
using Auth.Application.Features.Authentication.ResendEmailVerification;
using Auth.Application.Features.Authentication.SendSignInEmailCode;
using Auth.Application.Features.Authentication.SignInWithEmailCode;
using Auth.Application.Features.Authentication.SignInWithNewPassword;
using Auth.Application.Features.Authentication.VerifyEmail;
using Auth.Application.Features.Authentication.VerifyTwoFactorLogin;
using Auth.Application.Features.Organizations.GetInvitationByToken;
using Auth.Application.Features.Organizations.OrganizationSetup;
using Auth.Application.Features.Organizations.RegisterWithInvitation;
using Auth.Application.Features.Passkeys.Common;
using Auth.Application.Interfaces;
using Auth_API.Common;
using Auth_API.Common.HealthChecks;
using Auth_API.Common.Middleware;
using Auth_API.Common.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ApplicationParts;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Auth_API.Tests.RateLimiting;

/// <summary>
/// OI-326 B1: the table of the anonymous endpoints of the "login" policy, against the endpoints
/// the API really builds. A new anonymous endpoint on the policy fails here until someone decides
/// when it gives its place back; an endpoint that mails, or answers the same for everyone, has a
/// handler that cannot mark a success; and only the two bot-checked surfaces let a passed check
/// carry an attempt above the allowance.
/// </summary>
public sealed class SignInAllowanceCoverageTests : IAsyncLifetime
{
    /// <summary>
    /// The endpoints that give their place back, each with the types that receive the marker: the
    /// handler, or the shared door it goes through. Each handler's own tests show where it marks.
    /// </summary>
    private static readonly Dictionary<string, Type[]> GiveTheirPlaceBack = new()
    {
        ["AuthController.Login"] = [typeof(LoginCommandHandler), typeof(PasswordDoor)],
        ["TwoFactorController.Verify"] = [typeof(VerifyTwoFactorLoginCommandHandler)],
        ["PasskeysController.VerifyAssertion"] = [typeof(PasskeyAssertionCeremony)],
        ["PasskeysController.RecoverWithAssertion"] = [typeof(PasskeyAssertionCeremony)],
        ["AuthController.SignInWithEmailCode"] = [typeof(SignInWithEmailCodeCommandHandler)],
        ["AuthController.RecoverAccountWithEmailCode"] = [typeof(AccountDeletionRecoverer)],
        ["AuthController.ExternalLogin"] = [typeof(ExternalLoginCommandHandler)],
        ["AuthController.RecoverAccountExternal"] = [typeof(AccountDeletionRecoverer)],
        ["AuthController.VerifyEmail"] = [typeof(VerifyEmailCommandHandler)],
        ["AuthController.ConfirmPublicDeletion"] = [typeof(ConfirmPublicDeletionCommandHandler)],
        // Its recovery only; the request for an emailed code on the same endpoint mails, and never does.
        ["AuthController.RecoverAccount"] = [typeof(AccountDeletionRecoverer)],
        ["InvitationsController.GetInvitationByToken"] = [typeof(GetInvitationByTokenQueryHandler)],
        ["InvitationsController.RegisterWithInvitation"] = [typeof(RegisterWithInvitationCommandHandler)],
        ["AuthController.GrantDelegationConsent"] = [typeof(GrantDelegationConsentCommandHandler)],
        ["AuthController.SetUpOrganization"] = [typeof(SetUpOrganizationCommandHandler)],
        ["AuthController.SignInWithNewPassword"] = [typeof(SignInWithNewPasswordCommandHandler)],
    };

    /// <summary>The endpoints that never give their place back: each mails, or answers the same for everyone.</summary>
    private static readonly Dictionary<string, Type> NeverGiveItBack = new()
    {
        ["TwoFactorController.SendSignInEmailCode"] = typeof(SendSignInEmailCodeCommandHandler),
        ["AuthController.ResendVerificationEmail"] = typeof(ResendEmailVerificationCommandHandler),
        ["AuthController.ForgotPassword"] = typeof(ForgotPasswordCommandHandler),
        ["AuthController.RequestPublicDeletion"] = typeof(PublicRequestDeletionCommandHandler),
        // POST end-session left this table in OI-326 PR D: on the token policy, a sign-out spends no
        // sign-in failure (TheSignOutConfirmation_IsOnTheTokenPolicy_NeverOnTheAllowance).
    };

    private IHost _host = null!;

    public async Task InitializeAsync()
    {
        _host = await new HostBuilder()
            .ConfigureWebHost(web => web
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddControllers().ConfigureApplicationPartManager(parts =>
                    {
                        parts.ApplicationParts.Clear();
                        parts.ApplicationParts.Add(new AssemblyPart(typeof(ClientAddressResolver).Assembly));
                    });
                    services.AddApiVersioning(options =>
                    {
                        options.DefaultApiVersion = new ApiVersion(1, 0);
                        options.AssumeDefaultVersionWhenUnspecified = true;
                        options.ApiVersionReader = new UrlSegmentApiVersionReader();
                    }).AddMvc();
                    services.AddHealthChecks();
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints =>
                    {
                        endpoints.MapHealthProbes((_, _) => Task.CompletedTask);
                        endpoints.MapControllers();
                    });
                }))
            .StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _host.StopAsync();
        _host.Dispose();
    }

    private IReadOnlyList<Endpoint> Endpoints() =>
        _host.Services.GetRequiredService<EndpointDataSource>().Endpoints;

    private static string NameOf(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<ControllerActionDescriptor>() is { } action
            ? $"{action.ControllerTypeInfo.Name}.{action.MethodInfo.Name}"
            : endpoint.DisplayName ?? "?";

    private static bool OnTheLoginPolicy(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == "login";

    private static bool TakesTheMarker(Type type) =>
        type.GetConstructors().Any(constructor => constructor.GetParameters().Any(parameter => parameter.ParameterType == typeof(ISignInAllowance)));

    /// <summary>
    /// Whether <paramref name="type"/> takes the marker, or a component of the application layer
    /// that does, a few levels down (the password door, the passkey ceremony, the recovery).
    /// </summary>
    private static bool ReachesTheMarker(Type type, int depth = 4) =>
        TakesTheMarker(type)
        || (depth > 0 && type.GetConstructors()
            .SelectMany(constructor => constructor.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .Where(parameter => parameter.IsClass && parameter.Assembly == typeof(ISignInAllowance).Assembly)
            .Any(parameter => ReachesTheMarker(parameter, depth - 1)));

    [Fact]
    public void TheAnonymousEndpointsOfTheLoginPolicy_AreTheTwentyOfTheTable()
    {
        var anonymous = Endpoints().Where(SignInAllowanceMiddleware.IsAnonymousSignIn).Select(NameOf).ToList();

        anonymous.Should().HaveCount(20, "nineteen until a sign-in held for a new password was completed by one (OI-318)");
        anonymous.Should().BeEquivalentTo(GiveTheirPlaceBack.Keys.Concat(NeverGiveItBack.Keys),
            "each decides when it gives its place back, or that it never does");
    }

    /// <summary>T-B8: the policy's endpoints that require a person stay on their person's window.</summary>
    [Fact]
    public void TheOtherEndpointsOfThePolicy_RequireAPerson_SoTheAllowanceNeverCountsThem()
    {
        var signedIn = Endpoints().Where(OnTheLoginPolicy).Where(endpoint => !SignInAllowanceMiddleware.IsAnonymousSignIn(endpoint)).ToList();

        signedIn.Should().HaveCount(22, "eighteen until the welcome message could be sent again, and the two batches and their address check came");
        signedIn.Should().OnlyContain(endpoint => endpoint.Metadata.GetMetadata<IAllowAnonymous>() == null
            && endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Count > 0);
    }

    [Fact]
    public void EachEndpointThatGivesItsPlaceBack_HasAHandlerThatReceivesTheMarker()
    {
        GiveTheirPlaceBack.Values.SelectMany(types => types).Distinct()
            .Should().OnlyContain(type => TakesTheMarker(type));
    }

    [Fact]
    public void NoEndpointThatNeverGivesItBack_HasAHandlerThatCould()
    {
        ReachesTheMarker(typeof(LoginCommandHandler)).Should().BeTrue("the walk finds a marker the handler holds");
        ReachesTheMarker(typeof(Auth.Application.Features.Passkeys.VerifyPasskeyAssertion.VerifyPasskeyAssertionCommandHandler))
            .Should().BeTrue("and one a component it takes holds, so a miss below means none");
        NeverGiveItBack.Values.Should().HaveCount(4).And.OnlyContain(type => !ReachesTheMarker(type, 4),
            "a handler that cannot reach the marker can never give a place back, whatever it answers");
    }

    /// <summary>
    /// OI-326 PR D: the sign-out confirmation ends a session by the sign-on cookie and creates nothing,
    /// so it is on the token policy, and the sign-in failure allowance never sees it: before, every
    /// sign-out spent one of its network's twenty failures a minute and never gave it back.
    /// </summary>
    [Fact]
    public void TheSignOutConfirmation_IsOnTheTokenPolicy_NeverOnTheAllowance()
    {
        var confirm = Endpoints().Should().ContainSingle(endpoint => NameOf(endpoint) == "AuthController.ConfirmEndSession").Subject;

        confirm.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("token");
        SignInAllowanceMiddleware.IsAnonymousSignIn(confirm).Should().BeFalse();
        typeof(ConfirmEndSessionCommandHandler).Should().Match<Type>(type => !ReachesTheMarker(type, 4),
            "and its handler could not give a place back if it were");
    }

    /// <summary>Q3 (b): only the two bot-checked surfaces of the policy let a passed check carry an attempt above it.</summary>
    [Fact]
    public void APassedBotCheck_ExtendsTheAllowance_OnTheTwoBotCheckedSurfacesOnly()
    {
        Endpoints()
            .Where(endpoint => endpoint.Metadata.GetMetadata<PassedBotCheckExtendsAllowanceAttribute>() is not null)
            .Select(NameOf)
            .Should().BeEquivalentTo(["AuthController.Login", "AuthController.ForgotPassword"]);

        typeof(LoginCommand).Should().Implement<Auth.Application.Common.BotDefense.IBotProtectedRequest>();
        typeof(ForgotPasswordCommand).Should().Implement<Auth.Application.Common.BotDefense.IBotProtectedRequest>();
    }
}
