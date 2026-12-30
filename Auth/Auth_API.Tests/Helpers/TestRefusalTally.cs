using Auth.Shared.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Auth_API.Tests.Helpers;

/// <summary>A refusal counter for a test that builds one middleware by hand and does not read the counts.</summary>
internal static class TestRefusalTally
{
    public static RefusalTally New() => new(TimeProvider.System, NullLogger<RefusalTally>.Instance);
}
