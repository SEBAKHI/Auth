using Auth.Domain.Entities;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using ErrorOr;
using Moq;

namespace Auth_API.Tests.Helpers;

/// <summary>
/// The three transactions that replace or remove a password (OI-114), answered as the repository answers when
/// each succeeds: the sessions it ended, none unless the test names them.
/// </summary>
internal static class PasswordWriteDoubles
{
    public static ErrorOr<IReadOnlyList<UserSession>> Ended(params UserSession[] sessions) =>
        ErrorOrFactory.From<IReadOnlyList<UserSession>>(sessions);

    public static Mock<IUserRepository> WritesPasswords(this Mock<IUserRepository> users, params UserSession[] ended)
    {
        users
            .Setup(r => r.ChangePasswordAsync(
                It.IsAny<User>(), It.IsAny<string>(), It.IsAny<SessionEnding?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ended(ended));
        users
            .Setup(r => r.ResetPasswordAsync(
                It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<SessionEnding?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ended(ended));
        users
            .Setup(r => r.RemovePasswordAsync(
                It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<SessionEnding>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Ended(ended));
        return users;
    }
}
