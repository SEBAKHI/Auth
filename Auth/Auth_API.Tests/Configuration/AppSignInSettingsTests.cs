using System.Text.Json;
using Auth.Application.Configuration;
using Auth.Application.Features.SystemSettings.Common;
using Auth.Application.SystemSettings;
using ErrorOr;

namespace Auth_API.Tests.Configuration;

/// <summary>ADR 0010: the two settings of a phone app's sign-in, read and saved.</summary>
public class AppSignInSettingsTests
{
    private const string AppUri = "https://shop.example.com/bff/app/callback";

    [Theory]
    [InlineData(AppUri, true, true)]
    [InlineData(AppUri, false, false)] // Not a server-side address: ignored.
    [InlineData(AppUri + "/", true, false)]
    [InlineData("https://shop.example.com/bff/App/callback", true, false)]
    [InlineData("https://shop.example.com/bff/callback", true, false)]
    [InlineData(null, true, false)]
    public void IsAppSignIn_NeedsTheExactAddress_OnTheServerSide(string? redirectUri, bool serverSide, bool expected) =>
        new IdentityProviderSettings { AppRedirectUris = [AppUri] }.IsAppSignIn(redirectUri, serverSide).Should().Be(expected);

    [Theory]
    [InlineData(AppUri)]
    [InlineData("")]
    [InlineData(null)]
    public void IsAppSignIn_WithTheShippedEmptyList_IsNever(string? redirectUri) =>
        new IdentityProviderSettings().IsAppSignIn(redirectUri, serverSide: true).Should().BeFalse();

    [Theory]
    [InlineData(168, 168)]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(100000, 720)]
    public void TheLifetime_IsHeldToItsRange_WhateverAFileSays(int configured, int hours) =>
        new IdentityProviderSettings { AppSignInLifetimeHours = configured }.AppSignInLifetime.Should().Be(TimeSpan.FromHours(hours));

    [Theory]
    [InlineData(AppUri, true)]
    [InlineData("shop.example.com/bff/app/callback", false)]
    [InlineData("/bff/app/callback", false)]
    public void SavingAnAddress_NeedsAnAbsoluteUrl(string address, bool accepted)
    {
        var errors = new List<Error>();
        SystemSettingsValueValidator.ValidateSectionRules(
            SystemSettingsRegistry.TryGet(IdentityProviderSettings.SectionName)!,
            [new KeyValuePair<string, JsonElement>(
                nameof(IdentityProviderSettings.AppRedirectUris), JsonSerializer.SerializeToElement(new[] { address }))],
            errors,
            _ => null);

        errors.Should().HaveCount(accepted ? 0 : 1);
    }
}
