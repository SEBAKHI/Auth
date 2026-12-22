using Auth.Domain.Constants;
using ErrorOr;
using FluentValidation.Results;

namespace Auth.Application.Validators;

/// <summary>
/// A validation failure as an error: the rule's catalog code (never the property name, so one code means
/// one rule on every endpoint, ADR 0001), the property in metadata for the API's pointer, and the
/// message for logs. The pipeline reads a request this way; a batch reads each of its people this way.
/// </summary>
public static class ValidationFailures
{
    public static Error ToError(ValidationFailure failure) =>
        Error.Validation(
            code: failure.ErrorCode,
            description: failure.ErrorMessage,
            metadata: string.IsNullOrEmpty(failure.PropertyName)
                ? null
                : new Dictionary<string, object> { [ErrorMetadataKeys.Property] = failure.PropertyName });
}
