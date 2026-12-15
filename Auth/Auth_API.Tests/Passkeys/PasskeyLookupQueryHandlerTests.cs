using System.Text.RegularExpressions;
using Auth.Application.Features.Authentication.StartEmailCodeSignIn;
using Auth.Application.Features.Passkeys.PasskeyLookup;
using Auth.Application.Interfaces;
using Auth.Domain.Interfaces.Repositories;
using Auth_API.Tests.Helpers;
using Auth_API.Tests.Infrastructure;

namespace Auth_API.Tests.Passkeys;

/// <summary>
/// OI-280 (T-A1, D-S20-10): the sign-in page's one question after the address. The handler asks
/// the repository once, for the address and the RP ID in force, and answers what it says; while
/// passkeys do not run it answers false and reads no passkey. Which rows count is the statement's
/// (PasskeyStoreSqlTextTests, and PasskeyDevRun's <c>lookup</c> scenario on a real engine).
/// </summary>
/// <remarks>
/// Deliberate breaks, each verified red: the RP ID in force replaced by a constant; the
/// repository asked while passkeys do not run; the address logged raw by the handler (the log
/// guard below and PasskeyLookupEndpointTests' captured lines).
/// </remarks>
public class PasskeyLookupQueryHandlerTests
{
    private const string Address = "ada@example.com";

    private static readonly Guid Account = Guid.NewGuid();

    private readonly Mock<IUserPasskeyRepository> _passkeys = new(MockBehavior.Strict);
    private readonly AskedAccounts _allowance = new();

    private PasskeyLookupQueryHandler Handler(bool enabled = true, string rpId = PasskeyTestDoubles.RpId) =>
        new(PasskeyTestDoubles.Feature(enabled: enabled, rpId: rpId), _passkeys.Object, _allowance);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handle_WhilePasskeysRun_AnswersWhatTheRepositorySaysForTheAddressAndTheRpIdInForce(bool holds)
    {
        _passkeys.Setup(r => r.LookUpForEmailAsync(Address, PasskeyTestDoubles.RpId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PasskeyAddressLookup(Account, holds));

        var result = await Handler().Handle(new PasskeyLookupQuery(Address), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.Should().Be(holds);
        _passkeys.Verify(r => r.LookUpForEmailAsync(Address, PasskeyTestDoubles.RpId, It.IsAny<CancellationToken>()), Times.Once,
            "one read for every address");
    }

    /// <summary>
    /// OI-326 B2: the read that answers also names the account, which the lookup tells its
    /// network's allowance as the account's sign-in proof, so that the account's sign-in from the
    /// same network gives the lookup's place back. Never the address.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handle_AnAddressWithAnAccount_NamesTheAccountToTheAllowance_WhateverItsPasskeys(bool holds)
    {
        _passkeys.Setup(r => r.LookUpForEmailAsync(Address, PasskeyTestDoubles.RpId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PasskeyAddressLookup(Account, holds));

        await Handler().Handle(new PasskeyLookupQuery(Address), CancellationToken.None);

        _allowance.Asked.Should().Equal(SignInProof.Account(Account));
        _allowance.Asked.Single().Key.Should().NotContainEquivalentOf(Address);
    }

    /// <summary>OI-326 B2: an address no account has names nothing, so its lookup never gets its place back.</summary>
    [Fact]
    public async Task Handle_AnUnknownAddress_NamesNothing_AndAnswersFalse()
    {
        _passkeys.Setup(r => r.LookUpForEmailAsync(Address, PasskeyTestDoubles.RpId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(PasskeyAddressLookup.Unknown);

        (await Handler().Handle(new PasskeyLookupQuery(Address), CancellationToken.None)).Value.Should().BeFalse();

        _allowance.Asked.Should().BeEmpty();
    }

    /// <summary>What the handler told the lookup's allowance.</summary>
    private sealed class AskedAccounts : IPasskeyLookupAllowance
    {
        public List<SignInProof> Asked { get; } = [];

        public void AccountAsked(SignInProof account) => Asked.Add(account);
    }

    [Theory]
    [InlineData(false, PasskeyTestDoubles.RpId)]
    [InlineData(true, "")]
    public async Task Handle_WhilePasskeysDoNotRun_AnswersFalse_AndReadsNoPasskey(bool enabled, string rpId)
    {
        // Switched off between the gate and this read, or no RP ID: an address without a
        // passkey's answer. The strict mock refuses any read of the passkeys.
        var result = await Handler(enabled, rpId).Handle(new PasskeyLookupQuery(Address), CancellationToken.None);

        result.IsError.Should().BeFalse();
        result.Value.Should().BeFalse();
    }

    /// <summary>
    /// OI-326 B2, review round: a caller who has gone (the sign-in page gives up waiting after a few
    /// seconds) still has the address read and the account named, so that account's sign-in can give
    /// the lookup's place back. Neither read takes the caller's cancellation: the strict mock answers
    /// only <see cref="CancellationToken.None"/>.
    /// </summary>
    [Fact]
    public async Task Handle_ACallerWhoHasGone_StillHasTheAddressRead_AndTheAccountNamed()
    {
        using var source = new CancellationTokenSource();
        await source.CancelAsync();
        _passkeys.Setup(r => r.LookUpForEmailAsync(Address, PasskeyTestDoubles.RpId, CancellationToken.None))
            .ReturnsAsync(new PasskeyAddressLookup(Account, HasLivePasskey: true));

        (await Handler().Handle(new PasskeyLookupQuery(Address), source.Token)).Value.Should().BeTrue();

        _allowance.Asked.Should().Equal(SignInProof.Account(Account));
    }

    // ── The address, as the code sign-in's start checks it ──

    [Theory]
    [InlineData("")]
    [InlineData("not-an-address")]
    [InlineData("a@b@c")]
    public void Validator_RefusesAMalformedAddress_WithTheCodeSignInStartsCodes(string email)
    {
        var lookup = new PasskeyLookupQueryValidator().Validate(new PasskeyLookupQuery(email));
        var codeStart = new StartEmailCodeSignInCommandValidator()
            .Validate(new StartEmailCodeSignInCommand(email, null, "203.0.113.7", "Agent"));

        lookup.IsValid.Should().BeFalse();
        lookup.Errors.Select(error => error.ErrorCode)
            .Should().Equal(codeStart.Errors.Where(error => error.PropertyName == "Email").Select(error => error.ErrorCode),
                "a malformed address gets the same 400 at both doors");
    }

    [Fact]
    public void Validator_RefusesAnAddressLongerThanAnyAccountCanHold()
    {
        var tooLong = new string('a', 250) + "@example.com";

        new PasskeyLookupQueryValidator().Validate(new PasskeyLookupQuery(tooLong)).IsValid.Should().BeFalse();
        new PasskeyLookupQueryValidator().Validate(new PasskeyLookupQuery(Address)).IsValid.Should().BeTrue();
    }

    // ── The address in logs (PK16 and its address rule, V4) ──

    [Fact]
    public void TheQuery_NeverPrintsTheAddress()
    {
        new PasskeyLookupQuery(Address).ToString().Should().NotContain("ada").And.NotContain("example");
        new Auth_API.Modules.Authentication.Controllers.PasskeyLookupRequest(Address).ToString()
            .Should().NotContain("ada").And.NotContain("example");
    }

    /// <summary>
    /// No line of the lookup's code names the address unless masked, and none at Information or
    /// above: one line per answer would be a record of who holds a passkey. Read from the source,
    /// so a line that only some answers write is seen too.
    /// </summary>
    [Fact]
    public void TheLookupsCode_LogsNoAddress_AndNoLinePerAnswer()
    {
        var root = ApiSourceScan.SolutionDirectory();
        var sources = Directory.EnumerateFiles(
                Path.Combine(root, "Auth.Application", "Features", "Passkeys", "PasskeyLookup"), "*.cs")
            .Select(File.ReadAllText)
            .Append(ActionSource(File.ReadAllText(
                Path.Combine(root, "Auth_API", "Modules", "Authentication", "Controllers", "PasskeysController.cs"))))
            .ToList();

        sources.Should().HaveCount(4, "the query, its handler, its validator and the controller's action are read");

        var calls = sources.SelectMany(source => LogCall.Matches(source)).Select(call => call.Value).ToList();

        calls.Where(call => PerAnswerLevel.IsMatch(call))
            .Should().BeEmpty("a line per lookup at Information or above would be a record of who holds a passkey");
        calls.Where(call => NamesTheAddress(call))
            .Should().BeEmpty("the address is personal data: masked, or not logged");
    }

    [Fact]
    public void TheLogGuard_SeesARawAddress_AndAPerAnswerLine()
    {
        // The positive controls of the guard above.
        const string raw = "_logger.LogDebug(\"Lookup for {Email}\", request.Email);";
        const string masked = "_logger.LogDebug(\"Lookup for {Email}\", EmailMasking.Mask(request.Email));";
        const string perAnswer = "_logger.LogInformation(\"Lookup answered\");";

        LogCall.IsMatch(raw).Should().BeTrue();
        NamesTheAddress(LogCall.Match(raw).Value).Should().BeTrue();
        NamesTheAddress(LogCall.Match(masked).Value).Should().BeFalse();
        PerAnswerLevel.IsMatch(LogCall.Match(perAnswer).Value).Should().BeTrue();
    }

    private static readonly Regex LogCall = new(
        @"(?<![A-Za-z0-9])_?logger\.Log(?:Trace|Debug|Information|Warning|Error|Critical)?\((?:""(?:[^""\\]|\\.)*""|[^;""])*?\);",
        RegexOptions.Singleline);

    private static readonly Regex PerAnswerLevel = new(@"\.Log(?:Information|Warning|Error|Critical)?\(");

    /// <summary>Whether a log call's arguments name the address outside <c>EmailMasking.Mask(…)</c>.</summary>
    private static bool NamesTheAddress(string call)
    {
        var arguments = Regex.Replace(call, @"""(?:[^""\\]|\\.)*""", "\"\"");
        arguments = Regex.Replace(arguments, @"EmailMasking\.Mask\([^()]*(?:\([^()]*\)[^()]*)*\)", "masked");
        return Regex.IsMatch(arguments, @"(?i)email|address");
    }

    /// <summary>The controller's lookup action, from its route attribute to the next action's.</summary>
    private static string ActionSource(string controller)
    {
        var start = controller.IndexOf("[HttpPost(\"lookup\")]", StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the lookup action must exist");
        var end = controller.IndexOf("[HttpPost(\"assertion/options\")]", start, StringComparison.Ordinal);
        end.Should().BeGreaterThan(start);
        return controller[start..end];
    }
}
