using System.Globalization;
using System.Resources;
using System.Text.Json;
using System.Text.RegularExpressions;
using Auth.Application.Behaviors;
using Auth.Application.Features.Notifications.UpdateNotificationTemplateDraft;
using Auth.Application.Features.Users.CreateUser;
using Auth.Domain.Errors;
using Auth_API.Common.Errors;
using Auth_Localization.Extensions;
using Auth_Localization.Resources.Errors;
using ErrorOr;
using FluentValidation;
using FluentValidation.Validators;
using Xunit;

namespace Auth_API.Tests.ErrorContract;

/// <summary>
/// The catalog and the published list (<c>docs/api/error-codes.json</c>) describe the same codes
/// (ADR 0001): whatever a handler or a validator can return is published, and whatever is
/// published as a catalog code has exactly one member that builds it.
/// </summary>
public class ErrorCatalogContractTests
{
    /// <summary>
    /// Codes that a catalog method builds only on a branch the placeholder arguments of
    /// <see cref="ErrorCatalog"/> do not take (a null date).
    /// </summary>
    private static readonly string[] ConditionallyBuiltCodes =
    [
        "Session.MaxSessionsReached",
    ];

    /// <summary>
    /// Validators whose rules include a child validator (<c>ChildRules</c> / <c>SetValidator</c>).
    /// The descriptor walk cannot see inside a child validator, so each one listed here has a
    /// behavioural test below that runs its child rules.
    /// </summary>
    private static readonly Type[] ValidatorsWithChildRules =
    [
        typeof(UpdateNotificationTemplateDraftCommandValidator),
        // The fields of a new account, shared with the manual entry (NewAccountFieldsValidator).
        typeof(CreateUserCommandValidator),
    ];

    [Fact]
    public void EveryCatalogCode_IsPublishedAsACatalogCode()
    {
        var unpublished = ErrorCatalog.Members()
            .Where(member => !PublishedErrorCodes.All.TryGetValue(member.Error.Code, out var published)
                || published.Source != "catalog")
            .Select(member => $"{member.Member} -> {member.Error.Code}")
            .OrderBy(entry => entry, StringComparer.Ordinal)
            .ToList();

        Assert.Empty(unpublished);
    }

    [Fact]
    public void NoCatalogCode_UsesTheLibraryDefaultNamespace()
    {
        var general = ErrorCatalog.Members()
            .Where(member => member.Error.Code.StartsWith("General.", StringComparison.Ordinal))
            .Select(member => $"{member.Member} -> {member.Error.Code}")
            .ToList();

        Assert.Empty(general);
    }

    [Fact]
    public void EveryCatalogCode_IsPublishedWithTheStatusItsTypeMapsTo()
    {
        var mismatched = ErrorCatalog.Members()
            .Where(member => PublishedErrorCodes.All.TryGetValue(member.Error.Code, out var published)
                && published.Status != ErrorStatusMap.ToStatusCode(member.Error))
            .Select(member =>
                $"{member.Member} -> {member.Error.Code}: {member.Error.Type} maps to {ErrorStatusMap.ToStatusCode(member.Error)}, published {PublishedErrorCodes.All[member.Error.Code].Status}")
            .ToList();

        Assert.Empty(mismatched);
    }

    [Fact]
    public void StatusMap_CoversEveryErrorType()
    {
        Assert.All(Enum.GetValues<ErrorType>(), type => Assert.Contains((int)type, ErrorStatusMap.DeclaredTypes));
    }

    [Fact]
    public void EveryPublishedCatalogCode_IsBuiltByACatalogMember()
    {
        var built = ErrorCatalog.Members()
            .Select(member => member.Error.Code)
            .Concat(ConditionallyBuiltCodes)
            .ToHashSet(StringComparer.Ordinal);

        var undeclared = PublishedErrorCodes.All.Values
            .Where(code => code.Source == "catalog" && !built.Contains(code.Code))
            .Select(code => code.Code)
            .OrderBy(code => code, StringComparer.Ordinal)
            .ToList();

        Assert.Empty(undeclared);
    }

    [Fact]
    public void EveryCode_IsBuiltByOneCatalogMember()
    {
        var shared = ErrorCatalog.Members()
            .GroupBy(member => member.Error.Code, StringComparer.Ordinal)
            .Where(group => group.Select(member => member.Member).Distinct().Count() > 1)
            .Select(group => $"{group.Key}: {string.Join(", ", group.Select(member => member.Member))}")
            .ToList();

        Assert.Empty(shared);
    }

    [Fact]
    public void EveryValidationRule_HasAPublishedValidationCode()
    {
        var catalog = CatalogByCode();
        var components = ValidatorRuleComponents().ToList();

        var offending = components
            .Where(component => component.Validator is not IChildValidatorAdaptor)
            .Where(component => !IsPublishedValidationCode(component.ErrorCode, catalog))
            .Select(component =>
                $"{component.ValidatorType.Name}.{component.PropertyName} ({component.Validator.Name}) -> '{component.ErrorCode}'")
            .ToList();

        Assert.True(components.Count > 300, $"The walk found only {components.Count} rule components.");
        Assert.Empty(offending);
    }

    /// <summary>
    /// A length is written by hand in its rule and in seven sentences: a sentence that names a number names the rule's.
    /// </summary>
    /// <remarks>Deliberate break, seen red here: another number in one sentence of one language.</remarks>
    [Fact]
    public void ALengthInASentence_IsItsRulesLength_InEveryLanguage()
    {
        var sentences = new ResourceManager(typeof(DomainErrors));
        var rules = ValidatorRuleComponents()
            .Where(component => component.Validator is ILengthValidator { Max: > 0 })
            .Select(component => (Code: component.ErrorCode!, ((ILengthValidator)component.Validator).Max))
            .Distinct()
            .ToList();

        var wrong = rules
            .SelectMany(rule => LocalizationServiceExtensions.SupportedCultures, (rule, language) =>
                (rule.Code, rule.Max, language, Sentence: sentences.GetString(rule.Code, CultureInfo.GetCultureInfo(language))!))
            .Where(entry => NumbersOf(entry.Sentence) is { Count: > 0 } numbers && !numbers.Contains(entry.Max))
            .Select(entry => $"{entry.Code} ({entry.language}): the rule is {entry.Max}: {entry.Sentence}")
            .ToList();

        Assert.True(rules.Count > 50, $"The walk found only {rules.Count} lengths.");
        Assert.Empty(wrong);
    }

    /// <summary>
    /// The published member of a code is the member of every rule that carries it: a client places a single failure by
    /// it. A code that serves members of two names publishes none (ADR 0001, section 4).
    /// </summary>
    /// <remarks>Deliberate break, seen red here: a member published for a code of two members.</remarks>
    [Fact]
    public void APublishedMember_IsTheMemberOfEveryRuleWithItsCode()
    {
        var ofSeveralMembers = ValidatorRuleComponents()
            .Where(component => component.ErrorCode is { } code
                && PublishedErrorCodes.All.TryGetValue(code, out var published)
                && published.Pointer is { } pointer
                && pointer != $"#/{JsonNamingPolicy.CamelCase.ConvertName(component.PropertyName)}")
            .Select(component => component.ErrorCode!)
            .Distinct()
            .Order(StringComparer.Ordinal);

        Assert.Equal(PublishedWithOneOfTheirMembers, ofSeveralMembers);
    }

    [Fact]
    public void ChildValidators_AppearOnlyWhereABehaviouralTestCoversThem()
    {
        var withChildRules = ValidatorRuleComponents()
            .Where(component => component.Validator is IChildValidatorAdaptor)
            .Select(component => component.ValidatorType)
            .Distinct()
            .OrderBy(type => type.Name, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(ValidatorsWithChildRules.OrderBy(type => type.Name, StringComparer.Ordinal), withChildRules);
    }

    [Fact]
    public void UpdateNotificationTemplateDraft_ChildRules_ReturnPublishedValidationCodes()
    {
        var catalog = CatalogByCode();
        var tooLongBody = new string('x', 512_001);
        var command = new UpdateNotificationTemplateDraftCommand(
            Guid.NewGuid(),
            [
                new DraftTranslationInput(string.Empty, string.Empty, string.Empty, tooLongBody),
                new DraftTranslationInput("xx", new string('s', 501), tooLongBody),
            ]);

        var failures = new UpdateNotificationTemplateDraftCommandValidator().Validate(command).Errors;

        Assert.All(failures, failure => Assert.True(
            IsPublishedValidationCode(failure.ErrorCode, catalog),
            $"{failure.PropertyName} -> '{failure.ErrorCode}'"));
        Assert.Equal(
            new[]
            {
                NotificationErrors.BodyHtmlRequired.Code,
                NotificationErrors.BodyHtmlTooLong.Code,
                NotificationErrors.BodyTextTooLong.Code,
                NotificationErrors.SubjectRequired.Code,
                NotificationErrors.SubjectTooLong.Code,
                NotificationErrors.TranslationLanguageNotSupported.Code,
                NotificationErrors.TranslationLanguageRequired.Code,
            },
            failures.Select(failure => failure.ErrorCode).Distinct().Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The form for one person reads its fields through the rules it shares with the manual entry: each code is a
    /// published one, and each failure names the member it came in, so the pointer is that member's.
    /// </summary>
    [Fact]
    public void CreateUser_SharedRules_ReturnPublishedCodes_UnderTheirOwnMembers()
    {
        var catalog = CatalogByCode();
        var command = new CreateUserCommand("not an address", string.Empty, string.Empty, new string('l', 101));

        var failures = new CreateUserCommandValidator().Validate(command).Errors;

        Assert.All(failures, failure => Assert.True(
            IsPublishedValidationCode(failure.ErrorCode, catalog),
            $"{failure.PropertyName} -> '{failure.ErrorCode}'"));
        Assert.Equal(
            new[]
            {
                ("Email", EmailErrors.InvalidFormat.Code),
                ("FirstName", UserErrors.FirstNameRequired.Code),
                ("LastName", UserErrors.LastNameTooLong.Code),
                ("Password", PasswordErrors.Required.Code),
            },
            failures.Select(failure => (failure.PropertyName, failure.ErrorCode)).Order());
    }

    /// <summary>The older codes that publish one of the members they serve. No code joins them.</summary>
    private static readonly string[] PublishedWithOneOfTheirMembers =
    [
        "Password.Required",
        "Secret.OperationInvalid",
        "TwoFactor.CodeInvalidFormat",
        "TwoFactor.CodeRequired",
        "User.BulkCreationOutOfRange",
    ];

    private static Dictionary<string, Error> CatalogByCode() =>
        ErrorCatalog.Members()
            .GroupBy(member => member.Error.Code, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Error, StringComparer.Ordinal);

    private static bool IsPublishedValidationCode(string? code, IReadOnlyDictionary<string, Error> catalog) =>
        !string.IsNullOrEmpty(code)
        && PublishedErrorCodes.Contains(code)
        && catalog.TryGetValue(code, out var error)
        && error.Type == ErrorType.Validation;

    /// <summary>The numbers of a sentence, in the digits of its language, a separator of thousands left out.</summary>
    private static List<int> NumbersOf(string sentence) =>
        Regex.Matches(sentence, @"\d{1,3}(?:[ \u00A0\u202F,.\u066C]\d{3})+(?!\d)|\d+")
            .Select(match => match.Value.Where(char.IsDigit).Aggregate(0, (number, digit) => (number * 10) + (int)char.GetNumericValue(digit)))
            .ToList();

    private static IEnumerable<RuleComponent> ValidatorRuleComponents()
    {
        var validatorTypes = typeof(ValidationBehavior<,>).Assembly
            .GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false }
                && typeof(IValidator).IsAssignableFrom(type));

        foreach (var type in validatorTypes)
        {
            var validator = (IValidator)Activator.CreateInstance(type)!;
            foreach (var rule in validator.CreateDescriptor().Rules)
            {
                foreach (var component in rule.Components)
                {
                    yield return new RuleComponent(type, rule.PropertyName, component.Validator, component.ErrorCode);
                }
            }
        }
    }

    private sealed record RuleComponent(
        Type ValidatorType,
        string PropertyName,
        IPropertyValidator Validator,
        string? ErrorCode);
}
